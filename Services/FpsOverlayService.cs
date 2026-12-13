using System.Diagnostics;
using System.Globalization;
using System.IO.MemoryMappedFiles;
using System.Runtime.InteropServices;
using System.Security.Cryptography;
using System.Text;
using LumeConsole.Overlay;
using Microsoft.Win32;

namespace LumeConsole.Services;

/// <summary>
/// Manages the FPS &amp; Hardware Telemetry HUD overlay, combining:
///  1. Intel PresentMon 2.6.0 (MIT, ETW-based, zero DLL injection) + RTSSSharedMemoryV2 (if RTSS is running)
///  2. NVIDIA NVML (nvml.dll, zero admin) + MSI Afterburner Shared Memory (MAHMSharedMemory, if running)
///  3. Native Win32 CPU usage, live CPU clock (CallNtPowerInformation), and RAM telemetry.
/// Computes real Avg FPS, 1% Low, 0.1% Low, and rolling Frametime graph for the "Benchmarks" RTSS-style layout.
/// </summary>
public sealed class FpsOverlayService : IDisposable
{
    private const string PresentMonVersion = "2.6.0";
    private const string PresentMonFileName = $"PresentMon-{PresentMonVersion}-x64.exe";
    private const string PresentMonUrl = $"https://github.com/GameTechDev/PresentMon/releases/download/v{PresentMonVersion}/{PresentMonFileName}";
    private const string PresentMonSha256 = "b2a706bc6ad475749e3b7e3409263aa1e6906d45bdcf993f6dbc0f660188f1af";

    [StructLayout(LayoutKind.Sequential)]
    private struct FILETIME { public uint dwLowDateTime; public uint dwHighDateTime; }

    [StructLayout(LayoutKind.Sequential)]
    private struct MEMORYSTATUSEX
    {
        public uint dwLength;
        public uint dwMemoryLoad;
        public ulong ullTotalPhys;
        public ulong ullAvailPhys;
        public ulong ullTotalPageFile;
        public ulong ullAvailPageFile;
        public ulong ullTotalVirtual;
        public ulong ullAvailVirtual;
        public ulong ullAvailExtendedVirtual;
    }

    [StructLayout(LayoutKind.Sequential)]
    private struct PROCESSOR_POWER_INFORMATION
    {
        public uint Number;
        public uint MaxMhz;
        public uint CurrentMhz;
        public uint MhzLimit;
        public uint MaxIdleState;
        public uint CurrentIdleState;
    }

    [DllImport("kernel32.dll")]
    private static extern bool GetSystemTimes(out FILETIME idle, out FILETIME kernel, out FILETIME user);

    [DllImport("kernel32.dll")]
    private static extern bool GlobalMemoryStatusEx(ref MEMORYSTATUSEX lpBuffer);

    [DllImport("powrprof.dll")]
    private static extern uint CallNtPowerInformation(
        int InformationLevel, IntPtr InputBuffer, uint InputBufferLength,
        IntPtr OutputBuffer, uint OutputBufferLength);

    private static readonly HttpClient Http = new() { Timeout = TimeSpan.FromSeconds(45) };

    private readonly SettingsStore _store;
    private readonly FpsOverlayForm _form = new();
    private readonly System.Windows.Forms.Timer _pollTimer = new() { Interval = 750 };
    private readonly NvmlProbe _nvml = new();

    private readonly object _frameLock = new();
    private readonly Queue<double> _frameSamples = new(260);
    private readonly Queue<double> _graphSamples = new(60);

    private Process? _pmProc;
    private ulong _prevIdle, _prevKernel, _prevUser;
    private double _latestFps;
    private double _latestMs;
    private long _lastFpsAt;
    private int _msColIdx = -1;
    private readonly string _cpuShortName;
    private readonly string _gpuShortNameFallback;

    public bool IsEnabled { get; private set; }
    public string CurrentStyle => _form.CurrentStyle;
    public string PresentMonPath => Path.Combine(_store.ToolsDir, PresentMonFileName);
    public bool IsPresentMonInstalled => File.Exists(PresentMonPath);

    public FpsOverlayService(SettingsStore store)
    {
        _store = store;
        _cpuShortName = DetectShortCpuName();
        _gpuShortNameFallback = _nvml.GpuShortName;
        ReadCpuPercent(); // prime baseline
        _pollTimer.Tick += (_, _) => OnPollTick();
    }

    public void ApplySettings(bool enabled, string style, string corner)
    {
        _form.Configure(style, corner);
        if (enabled && !IsEnabled)
        {
            IsEnabled = true;
            _form.ShowOverlay();
            _pollTimer.Start();
            TryStartPresentMon();
            OnPollTick();
        }
        else if (!enabled && IsEnabled)
        {
            IsEnabled = false;
            _pollTimer.Stop();
            StopPresentMon();
            _form.Hide();
        }
        else if (IsEnabled)
        {
            OnPollTick();
        }
    }

    public async Task<(bool Ok, string Message)> InstallPresentMonAsync()
    {
        try
        {
            if (IsPresentMonInstalled)
            {
                if (IsEnabled) TryStartPresentMon();
                return (true, "Intel PresentMon já está instalado e pronto.");
            }

            Directory.CreateDirectory(_store.ToolsDir);
            var bytes = await Http.GetByteArrayAsync(PresentMonUrl);
            var hash = Convert.ToHexString(SHA256.HashData(bytes)).ToLowerInvariant();
            if (!hash.Equals(PresentMonSha256, StringComparison.OrdinalIgnoreCase))
                return (false, "Verificação SHA-256 falhou para o PresentMon.");

            await File.WriteAllBytesAsync(PresentMonPath, bytes);
            if (IsEnabled) TryStartPresentMon();
            return (true, "Intel PresentMon 2.6.0 (ETW) instalado e verificado!");
        }
        catch (Exception ex)
        {
            return (false, $"Erro ao baixar PresentMon: {ex.Message}");
        }
    }

    private void TryStartPresentMon()
    {
        if (!IsPresentMonInstalled) return;
        if (_pmProc != null && !_pmProc.HasExited) return;

        try
        {
            _msColIdx = -1;
            var psi = new ProcessStartInfo
            {
                FileName = PresentMonPath,
                Arguments = "--output_stdout --session_name LumeFps --stop_existing_session --no_top",
                RedirectStandardOutput = true,
                RedirectStandardError = true,
                UseShellExecute = false,
                CreateNoWindow = true
            };
            _pmProc = Process.Start(psi);
            if (_pmProc != null)
            {
                _pmProc.OutputDataReceived += (_, e) => ParsePresentMonLine(e.Data);
                _pmProc.BeginOutputReadLine();
            }
        }
        catch { }
    }

    private void StopPresentMon()
    {
        try
        {
            if (_pmProc != null && !_pmProc.HasExited)
                _pmProc.Kill(entireProcessTree: true);
        }
        catch { }
        _pmProc = null;
        _latestFps = 0;
        _latestMs = 0;
        lock (_frameLock)
        {
            _frameSamples.Clear();
            _graphSamples.Clear();
        }
    }

    private void ParsePresentMonLine(string? line)
    {
        if (string.IsNullOrWhiteSpace(line)) return;
        var cols = line.Split(',');

        if (_msColIdx < 0)
        {
            for (int i = 0; i < cols.Length; i++)
            {
                var h = cols[i].Trim();
                if (h.Equals("MsBetweenPresents", StringComparison.OrdinalIgnoreCase) ||
                    h.Equals("FrameTime", StringComparison.OrdinalIgnoreCase))
                {
                    _msColIdx = i;
                    break;
                }
            }
            return;
        }

        if (_msColIdx < cols.Length &&
            double.TryParse(cols[_msColIdx].Trim(), NumberStyles.Any, CultureInfo.InvariantCulture, out var ms) &&
            ms > 0.5 && ms < 1000)
        {
            RecordFrameTimeMs(ms);
        }
    }

    private void RecordFrameTimeMs(double ms)
    {
        _latestMs = _latestMs <= 0 ? ms : (_latestMs * 0.78 + ms * 0.22);
        _latestFps = 1000.0 / _latestMs;
        _lastFpsAt = Environment.TickCount64;

        lock (_frameLock)
        {
            if (_frameSamples.Count >= 240) _frameSamples.Dequeue();
            _frameSamples.Enqueue(ms);
        }
    }

    private void OnPollTick()
    {
        if (!IsEnabled) return;

        var snap = new FpsTelemetrySnapshot
        {
            CpuName = _cpuShortName,
            GpuName = _gpuShortNameFallback,
            CpuPercent = ReadCpuPercent(),
            CpuClockMhz = ReadCpuClockMhz(),
            PresentMonActive = _pmProc != null && !_pmProc.HasExited
        };

        var (usedGb, totalGb, usedMb, memPct) = ReadMemoryStats();
        snap.RamUsedGb = usedGb;
        snap.RamTotalGb = totalGb;
        snap.RamUsedMb = usedMb;
        snap.RamPercent = memPct;

        // 1. NVIDIA NVML (works out-of-the-box without Afterburner or Admin!)
        if (_nvml.TryPoll(out var nv))
        {
            snap.NvmlActive = true;
            if (!string.IsNullOrWhiteSpace(nv.Name)) snap.GpuName = nv.Name;
            snap.GpuUsage = nv.GpuUsage;
            snap.GpuCoreClockMhz = nv.CoreClockMhz;
            snap.GpuVramUsedMb = nv.VramUsedMb;
            snap.GpuTempC = nv.TempC;
            snap.GpuPowerW = nv.PowerW;
            snap.GpuFanPercent = nv.FanPercent;
        }

        // 2. MSI Afterburner Shared Memory (enriches CPU temp/power/clock & GPU when running)
        if (TryReadAfterburnerSharedMemory(snap))
            snap.RtssActive = true;

        // 3. RTSS Shared Memory V2 (reads live game FPS/frametime directly if RTSS is running)
        if (TryReadRtssSharedMemory(out var rtssFps, out var rtssMs) && rtssFps > 0.5)
        {
            snap.RtssActive = true;
            if ((Environment.TickCount64 - _lastFpsAt) > 1500)
                RecordFrameTimeMs(rtssMs > 0.5 ? rtssMs : (1000.0 / rtssFps));
        }

        bool freshFps = (Environment.TickCount64 - _lastFpsAt) < 2600;
        if (freshFps)
        {
            snap.Fps = _latestFps;
            snap.FrameTimeMs = _latestMs;

            lock (_frameLock)
            {
                if (_graphSamples.Count >= 52) _graphSamples.Dequeue();
                _graphSamples.Enqueue(_latestMs);
                snap.FrameTimeHistory = _graphSamples.ToArray();

                if (_frameSamples.Count >= 4)
                {
                    var arr = _frameSamples.ToArray();
                    double avgMs = arr.Average();
                    snap.AvgFps = avgMs > 0.1 ? 1000.0 / avgMs : snap.Fps;

                    // 1% Low = 99th percentile slowest frametime; 0.1% Low = 99.9th percentile
                    Array.Sort(arr);
                    int idx1 = Math.Clamp((int)Math.Ceiling(arr.Length * 0.99) - 1, 0, arr.Length - 1);
                    int idx01 = Math.Clamp((int)Math.Ceiling(arr.Length * 0.999) - 1, 0, arr.Length - 1);
                    snap.Low1Fps = arr[idx1] > 0.1 ? 1000.0 / arr[idx1] : snap.AvgFps;
                    snap.Low01Fps = arr[idx01] > 0.1 ? 1000.0 / arr[idx01] : snap.Low1Fps;
                }
                else
                {
                    snap.AvgFps = snap.Fps;
                    snap.Low1Fps = snap.Fps;
                    snap.Low01Fps = snap.Fps;
                }
            }
        }
        else
        {
            lock (_frameLock)
            {
                if (_graphSamples.Count > 0)
                    snap.FrameTimeHistory = _graphSamples.ToArray();
            }
        }

        _form.UpdateTelemetry(snap);
    }

    private static bool TryReadAfterburnerSharedMemory(FpsTelemetrySnapshot snap)
    {
        try
        {
            using var mmf = MemoryMappedFile.OpenExisting("MAHMSharedMemory", MemoryMappedFileRights.Read);
            using var view = mmf.CreateViewAccessor(0, 0, MemoryMappedFileAccess.Read);

            uint sig = view.ReadUInt32(0);
            if (sig != 0x4D41484D) return false; // 'MAHM'

            uint headerSize = view.ReadUInt32(8);
            uint numEntries = view.ReadUInt32(12);
            uint entrySize = view.ReadUInt32(16);
            if (entrySize < 1324 || numEntries == 0 || numEntries > 512) return false;

            var nameBuf = new byte[260];
            bool anyRead = false;

            for (uint i = 0; i < numEntries; i++)
            {
                long off = headerSize + (long)i * entrySize;
                view.ReadArray(off, nameBuf, 0, 260);
                int nul = Array.IndexOf(nameBuf, (byte)0);
                var name = Encoding.ASCII.GetString(nameBuf, 0, nul >= 0 ? nul : 260).Trim();
                float val = view.ReadSingle(off + 1300);
                if (float.IsNaN(val) || float.IsInfinity(val) || val > 1e20f) continue;

                anyRead = true;
                var low = name.ToLowerInvariant();
                if (low == "gpu usage" || low == "gpu1 usage") snap.GpuUsage = val;
                else if (low == "gpu temperature" || low == "gpu1 temperature") snap.GpuTempC = val;
                else if (low == "core clock" || low == "gpu1 clock") snap.GpuCoreClockMhz = val;
                else if (low == "memory usage" || low == "gpu1 memory usage") snap.GpuVramUsedMb = val;
                else if (low == "fan speed" || low == "gpu1 fan speed") snap.GpuFanPercent = val;
                else if (low == "power" || low == "gpu power" || low == "gpu1 power" || low == "gpu chip power")
                {
                    if (val > 0 && val < 900) snap.GpuPowerW = val;
                }
                else if (low == "cpu usage") snap.CpuPercent = val;
                else if (low == "cpu temperature") snap.CpuTempC = val;
                else if (low == "cpu clock") snap.CpuClockMhz = val;
                else if (low == "cpu power") snap.CpuPowerW = val;
                else if (low == "ram usage") snap.RamUsedMb = val;
            }
            return anyRead;
        }
        catch
        {
            return false;
        }
    }

    private static bool TryReadRtssSharedMemory(out double fps, out double frameTimeMs)
    {
        fps = 0;
        frameTimeMs = 0;
        try
        {
            using var mmf = MemoryMappedFile.OpenExisting("RTSSSharedMemoryV2", MemoryMappedFileRights.Read);
            using var view = mmf.CreateViewAccessor(0, 0, MemoryMappedFileAccess.Read);

            uint sig = view.ReadUInt32(0);
            uint ver = view.ReadUInt32(4);
            if (sig != 0x52545353 || ver < 0x00020000) return false; // 'RTSS'

            uint entrySize = view.ReadUInt32(8);
            uint arrOffset = view.ReadUInt32(12);
            uint arrSize = view.ReadUInt32(16);
            if (entrySize < 284 || arrSize == 0 || arrSize > 256) return false;

            uint bestTime = 0;
            for (uint i = 0; i < arrSize; i++)
            {
                long off = arrOffset + (long)i * entrySize;
                uint pid = view.ReadUInt32(off);
                if (pid == 0) continue;

                uint t0 = view.ReadUInt32(off + 268);
                uint t1 = view.ReadUInt32(off + 272);
                uint frames = view.ReadUInt32(off + 276);
                uint ftUs = view.ReadUInt32(off + 280);
                if (frames == 0 || t1 <= t0) continue;

                if (t1 >= bestTime)
                {
                    bestTime = t1;
                    fps = 1000.0 * frames / (t1 - t0);
                    frameTimeMs = ftUs > 100 ? ftUs / 1000.0 : (fps > 0.1 ? 1000.0 / fps : 0);
                }
            }
            return fps > 0.5;
        }
        catch
        {
            return false;
        }
    }

    private double ReadCpuPercent()
    {
        if (!GetSystemTimes(out var idleFt, out var kernelFt, out var userFt)) return 0;
        ulong idle = ToUInt64(idleFt), kernel = ToUInt64(kernelFt), user = ToUInt64(userFt);
        ulong dIdle = idle - _prevIdle, dKernel = kernel - _prevKernel, dUser = user - _prevUser;
        _prevIdle = idle; _prevKernel = kernel; _prevUser = user;
        ulong total = dKernel + dUser;
        if (total == 0) return 0;
        return Math.Clamp((1.0 - (double)dIdle / total) * 100.0, 0, 100);
    }

    private static double ReadCpuClockMhz()
    {
        try
        {
            int count = Math.Max(1, Environment.ProcessorCount);
            int structSize = Marshal.SizeOf<PROCESSOR_POWER_INFORMATION>();
            int totalBytes = count * structSize;
            IntPtr buf = Marshal.AllocHGlobal(totalBytes);
            try
            {
                if (CallNtPowerInformation(11, IntPtr.Zero, 0, buf, (uint)totalBytes) == 0)
                {
                    uint maxCur = 0;
                    for (int i = 0; i < count; i++)
                    {
                        var info = Marshal.PtrToStructure<PROCESSOR_POWER_INFORMATION>(buf + i * structSize);
                        if (info.CurrentMhz > maxCur) maxCur = info.CurrentMhz;
                    }
                    if (maxCur > 100) return maxCur;
                }
            }
            finally
            {
                Marshal.FreeHGlobal(buf);
            }
        }
        catch { }

        try
        {
            using var key = Registry.LocalMachine.OpenSubKey(@"HARDWARE\DESCRIPTION\System\CentralProcessor\0");
            if (key?.GetValue("~MHz") is int mhz && mhz > 100) return mhz;
        }
        catch { }
        return 0;
    }

    private static string DetectShortCpuName()
    {
        try
        {
            using var key = Registry.LocalMachine.OpenSubKey(@"HARDWARE\DESCRIPTION\System\CentralProcessor\0");
            var raw = key?.GetValue("ProcessorNameString")?.ToString() ?? "";
            if (!string.IsNullOrWhiteSpace(raw))
            {
                var clean = raw
                    .Replace("AMD ", "", StringComparison.OrdinalIgnoreCase)
                    .Replace("Intel(R) ", "", StringComparison.OrdinalIgnoreCase)
                    .Replace("Core(TM) ", "", StringComparison.OrdinalIgnoreCase)
                    .Replace("8-Core Processor", "", StringComparison.OrdinalIgnoreCase)
                    .Replace("6-Core Processor", "", StringComparison.OrdinalIgnoreCase)
                    .Replace("12-Core Processor", "", StringComparison.OrdinalIgnoreCase)
                    .Replace("16-Core Processor", "", StringComparison.OrdinalIgnoreCase)
                    .Replace("Processor", "", StringComparison.OrdinalIgnoreCase)
                    .Replace("CPU", "", StringComparison.OrdinalIgnoreCase);
                var idx = clean.IndexOf('@');
                if (idx > 0) clean = clean[..idx];
                clean = string.Join(' ', clean.Split(' ', StringSplitOptions.RemoveEmptyEntries)).Trim().ToUpperInvariant();
                if (!string.IsNullOrWhiteSpace(clean))
                    return clean.Length > 20 ? clean[..20] : clean;
            }
        }
        catch { }
        return "CPU";
    }

    private static (double UsedGb, double TotalGb, double UsedMb, double Pct) ReadMemoryStats()
    {
        var mem = new MEMORYSTATUSEX { dwLength = (uint)Marshal.SizeOf<MEMORYSTATUSEX>() };
        if (!GlobalMemoryStatusEx(ref mem)) return (0, 0, 0, 0);
        double totalGb = mem.ullTotalPhys / 1073741824.0;
        double usedBytes = mem.ullTotalPhys - mem.ullAvailPhys;
        double usedGb = usedBytes / 1073741824.0;
        double usedMb = usedBytes / 1048576.0;
        return (usedGb, totalGb, usedMb, mem.dwMemoryLoad);
    }

    private static ulong ToUInt64(FILETIME ft) => ((ulong)ft.dwHighDateTime << 32) | ft.dwLowDateTime;

    public void Dispose()
    {
        _pollTimer.Stop();
        _pollTimer.Dispose();
        StopPresentMon();
        _nvml.Dispose();
        _form.Dispose();
    }

    /// <summary>
    /// Lightweight zero-dependency NVIDIA NVML loader (reads RTX/GTX GPU usage, clock, VRAM, temp, power &amp; fan directly).
    /// Fails silently on AMD/Intel GPUs without crashing.
    /// </summary>
    private sealed class NvmlProbe : IDisposable
    {
        [StructLayout(LayoutKind.Sequential)]
        private struct NvmlUtilization { public uint Gpu; public uint Memory; }

        [StructLayout(LayoutKind.Sequential)]
        private struct NvmlMemory { public ulong Total; public ulong Free; public ulong Used; }

        public struct Reading
        {
            public string Name;
            public double GpuUsage;
            public double CoreClockMhz;
            public double VramUsedMb;
            public double TempC;
            public double PowerW;
            public double FanPercent;
        }

        [UnmanagedFunctionPointer(CallingConvention.Cdecl)] private delegate int InitDel();
        [UnmanagedFunctionPointer(CallingConvention.Cdecl)] private delegate int ShutdownDel();
        [UnmanagedFunctionPointer(CallingConvention.Cdecl)] private delegate int GetHandleDel(uint index, out IntPtr dev);
        [UnmanagedFunctionPointer(CallingConvention.Cdecl)] private delegate int GetNameDel(IntPtr dev, byte[] name, uint len);
        [UnmanagedFunctionPointer(CallingConvention.Cdecl)] private delegate int GetUtilDel(IntPtr dev, out NvmlUtilization util);
        [UnmanagedFunctionPointer(CallingConvention.Cdecl)] private delegate int GetTempDel(IntPtr dev, uint sensor, out uint temp);
        [UnmanagedFunctionPointer(CallingConvention.Cdecl)] private delegate int GetClockDel(IntPtr dev, uint type, out uint clock);
        [UnmanagedFunctionPointer(CallingConvention.Cdecl)] private delegate int GetMemDel(IntPtr dev, out NvmlMemory mem);
        [UnmanagedFunctionPointer(CallingConvention.Cdecl)] private delegate int GetPwrDel(IntPtr dev, out uint mw);
        [UnmanagedFunctionPointer(CallingConvention.Cdecl)] private delegate int GetFanDel(IntPtr dev, out uint pct);

        private IntPtr _lib;
        private IntPtr _dev;
        private bool _ready;
        private ShutdownDel? _shutdown;
        private GetUtilDel? _getUtil;
        private GetTempDel? _getTemp;
        private GetClockDel? _getClock;
        private GetMemDel? _getMem;
        private GetPwrDel? _getPwr;
        private GetFanDel? _getFan;

        public string GpuShortName { get; } = "GPU";

        public NvmlProbe()
        {
            try
            {
                string[] paths =
                [
                    "nvml.dll",
                    Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.ProgramFiles), "NVIDIA Corporation", "NVSMI", "nvml.dll")
                ];
                foreach (var p in paths)
                {
                    if (NativeLibrary.TryLoad(p, out _lib)) break;
                }
                if (_lib == IntPtr.Zero) return;

                var init = LoadFn<InitDel>("nvmlInit_v2") ?? LoadFn<InitDel>("nvmlInit");
                _shutdown = LoadFn<ShutdownDel>("nvmlShutdown");
                var getHandle = LoadFn<GetHandleDel>("nvmlDeviceGetHandleByIndex_v2") ?? LoadFn<GetHandleDel>("nvmlDeviceGetHandleByIndex");
                var getName = LoadFn<GetNameDel>("nvmlDeviceGetName");
                _getUtil = LoadFn<GetUtilDel>("nvmlDeviceGetUtilizationRates");
                _getTemp = LoadFn<GetTempDel>("nvmlDeviceGetTemperature");
                _getClock = LoadFn<GetClockDel>("nvmlDeviceGetClockInfo");
                _getMem = LoadFn<GetMemDel>("nvmlDeviceGetMemoryInfo");
                _getPwr = LoadFn<GetPwrDel>("nvmlDeviceGetPowerUsage");
                _getFan = LoadFn<GetFanDel>("nvmlDeviceGetFanSpeed");

                if (init == null || getHandle == null || init() != 0 || getHandle(0, out _dev) != 0)
                    return;

                _ready = true;
                if (getName != null)
                {
                    var buf = new byte[96];
                    if (getName(_dev, buf, (uint)buf.Length) == 0)
                    {
                        int nul = Array.IndexOf(buf, (byte)0);
                        var raw = Encoding.ASCII.GetString(buf, 0, nul >= 0 ? nul : buf.Length).Trim();
                        var clean = raw
                            .Replace("NVIDIA GeForce ", "", StringComparison.OrdinalIgnoreCase)
                            .Replace("NVIDIA ", "", StringComparison.OrdinalIgnoreCase)
                            .Replace("GeForce ", "", StringComparison.OrdinalIgnoreCase)
                            .Trim().ToUpperInvariant();
                        if (!string.IsNullOrWhiteSpace(clean))
                            GpuShortName = clean;
                    }
                }
            }
            catch { _ready = false; }
        }

        public bool TryPoll(out Reading r)
        {
            r = new Reading { Name = GpuShortName, FanPercent = -1 };
            if (!_ready || _dev == IntPtr.Zero) return false;
            try
            {
                if (_getUtil != null && _getUtil(_dev, out var u) == 0) r.GpuUsage = u.Gpu;
                if (_getClock != null && _getClock(_dev, 0, out var clk) == 0) r.CoreClockMhz = clk;
                if (_getMem != null && _getMem(_dev, out var mem) == 0) r.VramUsedMb = mem.Used / 1048576.0;
                if (_getTemp != null && _getTemp(_dev, 0, out var tmp) == 0) r.TempC = tmp;
                if (_getPwr != null && _getPwr(_dev, out var mw) == 0) r.PowerW = mw / 1000.0;
                if (_getFan != null && _getFan(_dev, out var fan) == 0) r.FanPercent = fan;
                return true;
            }
            catch { return false; }
        }

        private T? LoadFn<T>(string name) where T : Delegate =>
            NativeLibrary.TryGetExport(_lib, name, out var ptr) ? Marshal.GetDelegateForFunctionPointer<T>(ptr) : null;

        public void Dispose()
        {
            if (_ready)
            {
                try { _shutdown?.Invoke(); } catch { }
                _ready = false;
            }
            if (_lib != IntPtr.Zero)
            {
                try { NativeLibrary.Free(_lib); } catch { }
                _lib = IntPtr.Zero;
            }
        }
    }
}
