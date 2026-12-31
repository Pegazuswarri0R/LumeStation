using System.Diagnostics;
using System.Globalization;
using System.IO.MemoryMappedFiles;
using System.Runtime.InteropServices;
using System.Security.Cryptography;
using System.Security.Principal;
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

    [DllImport("user32.dll")]
    private static extern IntPtr GetForegroundWindow();

    [DllImport("user32.dll")]
    private static extern uint GetWindowThreadProcessId(IntPtr hWnd, out uint lpdwProcessId);

    private static readonly HttpClient Http = new() { Timeout = TimeSpan.FromSeconds(45) };

    private readonly SettingsStore _store;
    private readonly FpsOverlayForm _form = new();
    private readonly System.Windows.Forms.Timer _pollTimer = new() { Interval = 500 };
    private readonly NvmlProbe _nvml = new();
    private readonly CpuSensorService _cpuSensors = new();

    // Benchmark-grade frame telemetry (CapFrameX / PresentMon / RTSS methodology):
    // - MEDIA FPS = Total session frames / Total session frame time
    // - 1% Low & 0.1% Low = Time-weighted average FPS of the slowest 1% / 0.1% frametime slice
    //   over a rolling window of up to 6,000 frames (~50-100s at 60-120 FPS).
    private const int MaxPercentileWindowFrames = 6000;
    private readonly object _frameLock = new();
    private readonly Queue<double> _frameSamples = new(MaxPercentileWindowFrames + 16);
    private readonly Queue<double> _graphSamples = new(60);
    private long _sessionFrames;
    private double _sessionTotalMs;
    private double _windowTotalMs;
    private int _tickFrames;
    private double _tickTotalMs;
    private double _tickWorstMs;

    private Process? _pmProc;
    private ulong _prevIdle, _prevKernel, _prevUser;
    private double _latestFps;
    private double _latestMs;
    private long _lastFpsAt;
    private long _lastFgMatchAt;
    private long _lastPmStartAttemptAt;
    private uint _foregroundPid;
    private int _msColIdx = -1;
    private int _pidColIdx = -1;
    private int _appColIdx = -1;
    private volatile bool _etwAccessDenied;
    private readonly string _cpuShortName;
    private readonly string _gpuShortNameFallback;

    public bool IsEnabled { get; private set; }
    public string CurrentStyle => _form.CurrentStyle;
    public string PresentMonPath => Path.Combine(_store.ToolsDir, PresentMonFileName);
    public bool IsPresentMonInstalled => File.Exists(PresentMonPath);
    public bool EtwAccessDenied => _etwAccessDenied;

    /// <summary>
    /// Returns true if the current process can start Windows ETW GPU trace sessions without UAC
    /// (either elevated Administrator or member of built-in "Performance Log Users" SID S-1-5-32-559).
    /// </summary>
    public static bool HasEtwPermission()
    {
        try
        {
            using var id = WindowsIdentity.GetCurrent();
            var p = new WindowsPrincipal(id);
            if (p.IsInRole(WindowsBuiltInRole.Administrator)) return true;
            var perfLogSid = new SecurityIdentifier("S-1-5-32-559");
            return p.IsInRole(perfLogSid);
        }
        catch { return false; }
    }

    /// <summary>
    /// One-time UAC helper that adds the current Windows user to built-in group S-1-5-32-559
    /// ("Performance Log Users" / "Usuários de log de desempenho") so Intel PresentMon ETW
    /// measures FPS in every game forever WITHOUT running as Admin and WITHOUT RivaTuner/Afterburner!
    /// </summary>
    public static (bool Ok, string Message) GrantEtwPermissionElevated()
    {
        var exePath = Environment.ProcessPath ?? Process.GetCurrentProcess().MainModule?.FileName ?? "";
        var userSpec = $"{Environment.UserDomainName}\\{Environment.UserName}";
        bool alreadyEtw = HasEtwPermission();
        bool hasPawnIo = CpuSensorService.IsPawnIoInstalled;

        var psBody = $@"
$ErrorActionPreference = 'Continue'
$sid = New-Object System.Security.Principal.SecurityIdentifier('S-1-5-32-559')
$grp = $sid.Translate([System.Security.Principal.NTAccount]).Value.Split('\')[-1]
try {{
    Add-LocalGroupMember -Group $grp -Member '{userSpec.Replace("'", "''")}' -ErrorAction Stop
}} catch {{
    if ($_.Exception.Message -notmatch 'already a member|já é membro|1378') {{
        & net localgroup ""$grp"" ""{Environment.UserName}"" /add | Out-Null
    }}
}}
if (Test-Path 'C:\Program Files\PawnIO\PawnIOLib.dll') {{
    $exe = '{exePath.Replace("'", "''")}'
    if ($exe -and (Test-Path $exe)) {{
        $act = New-ScheduledTaskAction -Execute $exe -Argument '--cpu-sensor-daemon'
        $trg = New-ScheduledTaskTrigger -AtStartup
        $prn = New-ScheduledTaskPrincipal -UserId 'NT AUTHORITY\SYSTEM' -LogonType ServiceAccount -RunLevel Highest
        $set = New-ScheduledTaskSettingsSet -AllowStartIfOnBatteries -DontStopIfGoingOnBatteries -ExecutionTimeLimit (New-TimeSpan -Days 0) -RestartCount 3 -RestartInterval (New-TimeSpan -Minutes 1)
        Register-ScheduledTask -TaskName '{CpuSensorService.DaemonTaskName}' -Action $act -Trigger $trg -Principal $prn -Settings $set -Force | Out-Null
        Start-ScheduledTask -TaskName '{CpuSensorService.DaemonTaskName}' -ErrorAction SilentlyContinue
    }}
}}
exit 0
";
        var tmp = Path.Combine(Path.GetTempPath(), $"lumestation_etw_{Guid.NewGuid():N}.ps1");
        try
        {
            File.WriteAllText(tmp, psBody, new UTF8Encoding(false));
            var psi = new ProcessStartInfo
            {
                FileName = "powershell.exe",
                Arguments = $"-NoProfile -ExecutionPolicy Bypass -File \"{tmp}\"",
                UseShellExecute = true,
                Verb = "runas",
                WindowStyle = ProcessWindowStyle.Hidden
            };
            using var proc = Process.Start(psi);
            if (proc == null) return (false, "Não foi possível abrir a solicitação de permissão.");
            proc.WaitForExit(15000);
            if (proc.ExitCode != 0)
                return (false, $"Windows retornou código {proc.ExitCode} ao configurar ETW e sensores CPU.");

            if (alreadyEtw && hasPawnIo)
                return (true, "✅ Sensores nativos de CPU (Temperatura °C e Watts via PawnIO WHQL) ativados agora mesmo! O FPS ETW já estava liberado.");
            if (hasPawnIo)
                return (true, "✅ ETW + Sensores nativos de CPU (PawnIO WHQL) ativados! Faça Logoff ou reinicie 1 vez para ativar o FPS sem Admin.");
            return (true, "✅ Permissão ETW liberada para sua conta! Faça Logoff ou reinicie o PC uma única vez para o Windows ativar o FPS sem Admin.");
        }
        catch (System.ComponentModel.Win32Exception ex) when (ex.NativeErrorCode == 1223)
        {
            return (false, "Permissão cancelada no aviso de Administrador (UAC).");
        }
        catch (Exception ex)
        {
            return (false, $"Erro ao liberar permissão ETW: {ex.Message}");
        }
        finally
        {
            try { if (File.Exists(tmp)) File.Delete(tmp); } catch { }
        }
    }

    public FpsOverlayService(SettingsStore store)
    {
        _store = store;
        _cpuShortName = DetectShortCpuName();
        _gpuShortNameFallback = !string.IsNullOrWhiteSpace(_nvml.GpuShortName) && _nvml.GpuShortName != "GPU"
            ? _nvml.GpuShortName
            : DetectShortGpuNameFromRegistry();
        ReadCpuPercent(); // prime baseline
        _pollTimer.Tick += (_, _) => OnPollTick();
    }

    public void ApplySettings(bool enabled, string style, string corner, double scale = 1.0, double opacity = 0.94)
    {
        _form.Configure(style, corner, scale, opacity);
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

        _lastPmStartAttemptAt = Environment.TickCount64;
        try
        {
            _msColIdx = -1;
            _pidColIdx = -1;
            _appColIdx = -1;
            _etwAccessDenied = !HasEtwPermission();
            var psi = new ProcessStartInfo
            {
                FileName = PresentMonPath,
                Arguments = "--output_stdout --session_name LumeFps --stop_existing_session --no_console_stats",
                RedirectStandardOutput = true,
                RedirectStandardError = true,
                UseShellExecute = false,
                CreateNoWindow = true
            };
            _pmProc = Process.Start(psi);
            if (_pmProc != null)
            {
                _pmProc.OutputDataReceived += (_, e) => ParsePresentMonLine(e.Data);
                _pmProc.ErrorDataReceived += (_, e) =>
                {
                    if (string.IsNullOrWhiteSpace(e.Data)) return;
                    var err = e.Data.Trim();
                    // PresentMon prints a benign "warning: PresentMon requires elevated privilege..." even when
                    // ETW succeeds via Performance Log Users (S-1-5-32-559); only flag true ETW failures.
                    if (err.StartsWith("warning:", StringComparison.OrdinalIgnoreCase)) return;
                    if (err.Contains("access denied", StringComparison.OrdinalIgnoreCase) ||
                        err.Contains("failed to start trace session", StringComparison.OrdinalIgnoreCase) ||
                        err.Contains("Performance Log Users", StringComparison.OrdinalIgnoreCase))
                    {
                        _etwAccessDenied = true;
                    }
                };
                _pmProc.BeginOutputReadLine();
                _pmProc.BeginErrorReadLine();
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
        ResetBenchmarkSession();
    }

    private void ResetBenchmarkSession()
    {
        _latestFps = 0;
        _latestMs = 0;
        lock (_frameLock)
        {
            _sessionFrames = 0;
            _sessionTotalMs = 0;
            _windowTotalMs = 0;
            _tickFrames = 0;
            _tickTotalMs = 0;
            _tickWorstMs = 0;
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
                    _msColIdx = i;
                else if (h.Equals("ProcessID", StringComparison.OrdinalIgnoreCase))
                    _pidColIdx = i;
                else if (h.Equals("Application", StringComparison.OrdinalIgnoreCase))
                    _appColIdx = i;
            }
            return;
        }

        // Prioritize the foreground window's ProcessID so FPS always reflects the active game
        // instead of mixing Desktop/DWM/LumeStation frames!
        uint fgPid = _foregroundPid;
        uint rowPid = 0;
        if (_pidColIdx >= 0 && _pidColIdx < cols.Length)
            uint.TryParse(cols[_pidColIdx].Trim(), out rowPid);

        if (fgPid != 0 && rowPid != 0)
        {
            if (rowPid == fgPid)
            {
                _lastFgMatchAt = Environment.TickCount64;
            }
            else
            {
                // Ignore background system processes when foreground is actively presenting
                if ((Environment.TickCount64 - _lastFgMatchAt) < 2000) return;
                if (_appColIdx >= 0 && _appColIdx < cols.Length)
                {
                    var app = cols[_appColIdx].Trim();
                    if (app.Equals("dwm.exe", StringComparison.OrdinalIgnoreCase) ||
                        app.Equals("explorer.exe", StringComparison.OrdinalIgnoreCase) ||
                        app.Equals("LumeStation.exe", StringComparison.OrdinalIgnoreCase) ||
                        app.Equals("obs64.exe", StringComparison.OrdinalIgnoreCase) ||
                        app.Equals("SearchHost.exe", StringComparison.OrdinalIgnoreCase) ||
                        app.Equals("ShellExperienceHost.exe", StringComparison.OrdinalIgnoreCase) ||
                        app.Equals("StartMenuExperienceHost.exe", StringComparison.OrdinalIgnoreCase) ||
                        app.Equals("TextInputHost.exe", StringComparison.OrdinalIgnoreCase) ||
                        app.Equals("ApplicationFrameHost.exe", StringComparison.OrdinalIgnoreCase))
                        return;
                }
            }
        }

        if (_msColIdx < cols.Length &&
            double.TryParse(cols[_msColIdx].Trim(), NumberStyles.Any, CultureInfo.InvariantCulture, out var ms) &&
            ms > 0.5 && ms < 1000)
        {
            _etwAccessDenied = false;
            RecordFrameTimeMs(ms);
        }
    }

    private void RecordFrameTimeMs(double ms)
    {
        _lastFpsAt = Environment.TickCount64;

        lock (_frameLock)
        {
            _sessionFrames++;
            _sessionTotalMs += ms;
            _tickFrames++;
            _tickTotalMs += ms;
            if (ms > _tickWorstMs) _tickWorstMs = ms;

            if (_frameSamples.Count >= MaxPercentileWindowFrames)
            {
                _windowTotalMs -= _frameSamples.Dequeue();
                if (_windowTotalMs < 0) _windowTotalMs = 0;
            }
            _frameSamples.Enqueue(ms);
            _windowTotalMs += ms;
        }
    }

    /// <summary>
    /// Computes benchmark-grade 1% Low or 0.1% Low FPS from ascending-sorted frametimes (ms):
    /// walks from the slowest frametimes downward until accumulating `fraction` (0.01 or 0.001)
    /// of the total captured time, then converts the weighted slice to FPS.
    /// Avoids single-frame "Min FPS" exaggeration while faithfully capturing real stutters.
    /// </summary>
    private static double ComputeTimeWeightedLowFps(double[] sortedAscMs, double totalWindowMs, double fraction)
    {
        if (sortedAscMs.Length == 0 || totalWindowMs <= 0.1 || fraction <= 0) return 0;
        double targetMs = totalWindowMs * fraction;
        if (targetMs <= 0.01) targetMs = sortedAscMs[^1];

        double accumMs = 0;
        double weightedFrames = 0;

        for (int i = sortedAscMs.Length - 1; i >= 0; i--)
        {
            double ft = sortedAscMs[i];
            if (ft <= 0.1) continue;

            if (accumMs + ft >= targetMs)
            {
                double remaining = targetMs - accumMs;
                weightedFrames += remaining / ft;
                accumMs = targetMs;
                break;
            }

            accumMs += ft;
            weightedFrames += 1.0;
        }

        return accumMs > 0.1 ? (weightedFrames * 1000.0) / accumMs : 0;
    }

    private void OnPollTick()
    {
        if (!IsEnabled) return;

        // Auto-recover PresentMon if ETW session was interrupted (e.g., sleep / Quick Resume / GPU reset)
        if (IsPresentMonInstalled && (_pmProc == null || _pmProc.HasExited) &&
            !_etwAccessDenied && (Environment.TickCount64 - _lastPmStartAttemptAt) > 5000)
        {
            TryStartPresentMon();
        }

        try
        {
            var fgHwnd = GetForegroundWindow();
            if (fgHwnd != IntPtr.Zero)
            {
                GetWindowThreadProcessId(fgHwnd, out uint fgPid);
                if (fgPid != 0 && fgPid != (uint)Environment.ProcessId)
                {
                    if (_foregroundPid != 0 && _foregroundPid != fgPid)
                    {
                        // Switched to a different game/app: reset Avg FPS, 1% Low, 0.1% Low & Frametime graph
                        _lastFgMatchAt = 0;
                        ResetBenchmarkSession();
                    }
                    _foregroundPid = fgPid;
                }
                else if (fgPid != 0 && _foregroundPid == 0)
                {
                    _foregroundPid = fgPid;
                }
            }
        }
        catch { }

        var snap = new FpsTelemetrySnapshot
        {
            CpuName = _cpuShortName,
            GpuName = _gpuShortNameFallback,
            CpuPercent = ReadCpuPercent(),
            CpuClockMhz = ReadCpuClockMhz(),
            PresentMonActive = _pmProc != null && !_pmProc.HasExited,
            EtwAccessDenied = _etwAccessDenied && (_pmProc == null || _pmProc.HasExited)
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

        // 2b. Native CPU Temp (°C) & CPU Package Power (W) via Microsoft-WHQL PawnIO Daemon / Direct / HWiNFO64
        if ((snap.CpuTempC <= 1 || snap.CpuPowerW <= 0.5) && _cpuSensors.TryRead(out var cpuT, out var cpuW, out var cpuClk))
        {
            if (snap.CpuTempC <= 1 && cpuT > 1) snap.CpuTempC = cpuT;
            if (snap.CpuPowerW <= 0.5 && cpuW > 0.5) snap.CpuPowerW = cpuW;
            if (snap.CpuClockMhz <= 100 && cpuClk > 100) snap.CpuClockMhz = cpuClk;
        }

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
            double[]? sortedSamples = null;
            double windowTotalMs = 0;
            long sessionFrames = 0;
            double sessionTotalMs = 0;
            double graphSampleMs = 0;

            lock (_frameLock)
            {
                if (_tickFrames > 0 && _tickTotalMs > 0.1)
                {
                    double tickAvgMs = _tickTotalMs / _tickFrames;
                    _latestMs = tickAvgMs;
                    _latestFps = (_tickFrames * 1000.0) / _tickTotalMs;
                    // Reflect real stutter spikes on the frametime graph when present
                    graphSampleMs = _tickWorstMs > tickAvgMs * 1.65
                        ? (tickAvgMs * 0.45 + _tickWorstMs * 0.55)
                        : tickAvgMs;
                    _tickFrames = 0;
                    _tickTotalMs = 0;
                    _tickWorstMs = 0;
                }
                else
                {
                    graphSampleMs = _latestMs;
                }

                if (graphSampleMs > 0.1)
                {
                    if (_graphSamples.Count >= 52) _graphSamples.Dequeue();
                    _graphSamples.Enqueue(graphSampleMs);
                }
                snap.FrameTimeHistory = _graphSamples.ToArray();

                sessionFrames = _sessionFrames;
                sessionTotalMs = _sessionTotalMs;
                if (_frameSamples.Count >= 4)
                {
                    sortedSamples = _frameSamples.ToArray();
                    windowTotalMs = _windowTotalMs;
                }
            }

            snap.Fps = _latestFps;
            snap.FrameTimeMs = _latestMs;

            // 1. Média de FPS real da sessão = Total de quadros entregues / Tempo total da medição
            snap.AvgFps = sessionFrames > 0 && sessionTotalMs > 0.1
                ? (sessionFrames * 1000.0) / sessionTotalMs
                : snap.Fps;

            // 2. 1% Low e 0.1% Low = ordenação de todos os frametimes + fatia ponderada dos 1% / 0.1% mais lentos
            if (sortedSamples != null && sortedSamples.Length >= 4)
            {
                Array.Sort(sortedSamples);
                if (windowTotalMs <= 0.1)
                {
                    double sum = 0;
                    for (int i = 0; i < sortedSamples.Length; i++) sum += sortedSamples[i];
                    windowTotalMs = sum;
                }

                double low1 = ComputeTimeWeightedLowFps(sortedSamples, windowTotalMs, 0.01);
                double low01 = ComputeTimeWeightedLowFps(sortedSamples, windowTotalMs, 0.001);
                snap.Low1Fps = low1 > 0.1 ? low1 : snap.AvgFps;
                snap.Low01Fps = low01 > 0.1 ? Math.Min(low01, snap.Low1Fps) : snap.Low1Fps;
            }
            else
            {
                snap.Low1Fps = snap.AvgFps;
                snap.Low01Fps = snap.AvgFps;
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

    /// <summary>
    /// Reads the primary GPU name directly from Windows Registry Display Class (works for AMD Radeon,
    /// Intel Arc/Iris and NVIDIA even when NVML or MSI Afterburner are not active).
    /// </summary>
    private static string DetectShortGpuNameFromRegistry()
    {
        const string displayClassPath = @"SYSTEM\CurrentControlSet\Control\Class\{4d36e968-e325-11ce-bfc1-08002be10318}";
        string best = "";
        int bestPrio = -1;
        try
        {
            using var root = Registry.LocalMachine.OpenSubKey(displayClassPath, writable: false);
            if (root != null)
            {
                foreach (var subName in root.GetSubKeyNames())
                {
                    if (subName.Length != 4 || !subName.All(char.IsDigit)) continue;
                    try
                    {
                        using var sub = root.OpenSubKey(subName, writable: false);
                        var raw = (sub?.GetValue("DriverDesc") as string
                                   ?? sub?.GetValue("HardwareInformation.AdapterString") as string
                                   ?? "").Trim();
                        if (string.IsNullOrWhiteSpace(raw)) continue;
                        if (raw.Contains("Microsoft Basic", StringComparison.OrdinalIgnoreCase)
                            || raw.Contains("Virtual Display", StringComparison.OrdinalIgnoreCase)
                            || raw.Contains("Parsec", StringComparison.OrdinalIgnoreCase)
                            || raw.Contains("SudoMaker", StringComparison.OrdinalIgnoreCase)
                            || raw.Contains("Indirect Display", StringComparison.OrdinalIgnoreCase))
                            continue;

                        int prio = 1;
                        if (raw.Contains("NVIDIA", StringComparison.OrdinalIgnoreCase) || raw.Contains("RTX", StringComparison.OrdinalIgnoreCase) || raw.Contains("GTX", StringComparison.OrdinalIgnoreCase))
                            prio = 3;
                        else if (raw.Contains("Radeon", StringComparison.OrdinalIgnoreCase) || raw.Contains("AMD", StringComparison.OrdinalIgnoreCase) || raw.Contains("Arc", StringComparison.OrdinalIgnoreCase))
                            prio = 2;

                        if (prio > bestPrio)
                        {
                            bestPrio = prio;
                            best = raw;
                        }
                    }
                    catch { }
                }
            }
        }
        catch { }

        if (string.IsNullOrWhiteSpace(best)) return "GPU";
        var clean = best
            .Replace("NVIDIA GeForce ", "", StringComparison.OrdinalIgnoreCase)
            .Replace("NVIDIA ", "", StringComparison.OrdinalIgnoreCase)
            .Replace("GeForce ", "", StringComparison.OrdinalIgnoreCase)
            .Replace("AMD Radeon(TM) ", "RX ", StringComparison.OrdinalIgnoreCase)
            .Replace("AMD Radeon ", "", StringComparison.OrdinalIgnoreCase)
            .Replace("AMD ", "", StringComparison.OrdinalIgnoreCase)
            .Replace("Intel(R) ", "", StringComparison.OrdinalIgnoreCase)
            .Replace(" Graphics", "", StringComparison.OrdinalIgnoreCase)
            .Trim().ToUpperInvariant();
        if (string.IsNullOrWhiteSpace(clean)) return "GPU";
        return clean.Length > 18 ? clean[..18] : clean;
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
        _cpuSensors.Dispose();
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
