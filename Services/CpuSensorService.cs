using System.Diagnostics;
using System.IO.MemoryMappedFiles;
using System.Runtime.InteropServices;
using System.Security.Principal;
using System.Text;
using LibreHardwareMonitor.Hardware;

namespace LumeConsole.Services;

/// <summary>
/// Reads live desktop &amp; handheld CPU Temperature (°C) and CPU Package Power (W) using
/// Microsoft-WHQL-signed PawnIO (via LibreHardwareMonitorLib 0.9.6 — ZERO WinRing0, ZERO antivirus alerts!),
/// plus zero-driver fallbacks for HWiNFO64 Shared Memory (Global\HWiNFO_SENS_SM2).
///
/// Architecture:
/// - In normal non-elevated LumeStation sessions, reads Global\LumeCpuSensorsV1 populated by the
///   ultra-lightweight SYSTEM Scheduled Task (`LumeStation.exe --cpu-sensor-daemon`, ~0.1% CPU, 0 UAC prompts).
/// - If LumeStation itself is running elevated (Admin), reads PawnIO directly in-process if the daemon isn't running.
/// - Also supports HWiNFO64 Shared Memory seamlessly whenever HWiNFO64 is running.
/// </summary>
public sealed class CpuSensorService : IDisposable
{
    public const string SharedMemName = @"Global\LumeCpuSensorsV1";
    public const string DaemonTaskName = "LumeStationCpuSensor";
    private const uint MagicHeader = 0x4C554D45; // 'LUME'
    private const int SharedMemSize = 64;

    private const uint PAGE_READWRITE = 0x04;
    private const uint FILE_MAP_ALL_ACCESS = 0x000F001F;
    private const uint SDDL_REVISION_1 = 1;

    [StructLayout(LayoutKind.Sequential)]
    private struct SECURITY_ATTRIBUTES
    {
        public int nLength;
        public IntPtr lpSecurityDescriptor;
        public int bInheritHandle;
    }

    [DllImport("advapi32.dll", CharSet = CharSet.Unicode, SetLastError = true)]
    private static extern bool ConvertStringSecurityDescriptorToSecurityDescriptorW(
        string stringSecurityDescriptor,
        uint stringSDRevision,
        out IntPtr securityDescriptor,
        out uint securityDescriptorSize);

    [DllImport("kernel32.dll", CharSet = CharSet.Unicode, SetLastError = true)]
    private static extern IntPtr CreateFileMappingW(
        IntPtr hFile,
        ref SECURITY_ATTRIBUTES lpFileMappingAttributes,
        uint flProtect,
        uint dwMaximumSizeHigh,
        uint dwMaximumSizeLow,
        string lpName);

    [DllImport("kernel32.dll", SetLastError = true)]
    private static extern IntPtr MapViewOfFile(
        IntPtr hFileMappingObject,
        uint dwDesiredAccess,
        uint dwFileOffsetHigh,
        uint dwFileOffsetLow,
        UIntPtr dwNumberOfBytesToMap);

    [DllImport("kernel32.dll", SetLastError = true)]
    private static extern bool UnmapViewOfFile(IntPtr lpBaseAddress);

    [DllImport("kernel32.dll", SetLastError = true)]
    private static extern bool CloseHandle(IntPtr hObject);

    [DllImport("kernel32.dll", SetLastError = true)]
    private static extern IntPtr LocalFree(IntPtr hMem);

    [StructLayout(LayoutKind.Sequential, Pack = 1)]
    private struct SharedCpuPacket
    {
        public uint Magic;
        public int SourceFlags;
        public long TimestampUtcMs;
        public float CpuTempC;
        public float CpuPowerW;
        public float CpuClockMhz;
    }

    private Computer? _directComputer;
    private bool _directInitAttempted;
    private readonly bool _isAdmin;

    public bool DaemonActive { get; private set; }
    public bool DirectPawnIoActive => _directComputer != null;
    public static bool IsPawnIoInstalled =>
        File.Exists(@"C:\Program Files\PawnIO\PawnIOLib.dll") ||
        File.Exists(Path.Combine(Environment.SystemDirectory, "drivers", "PawnIO.sys"));

    public CpuSensorService()
    {
        _isAdmin = IsCurrentProcessElevated();
    }

    private static bool IsCurrentProcessElevated()
    {
        try
        {
            using var id = WindowsIdentity.GetCurrent();
            return new WindowsPrincipal(id).IsInRole(WindowsBuiltInRole.Administrator);
        }
        catch { return false; }
    }

    /// <summary>
    /// Attempts to read CPU Temp (°C), CPU Package Power (W), and max CPU Clock (MHz) from:
    /// 1) LumeStation's own SYSTEM PawnIO Daemon shared memory (Global\LumeCpuSensorsV1)
    /// 2) Direct in-process PawnIO (when LumeStation is elevated)
    /// 3) HWiNFO64 Shared Memory (Global\HWiNFO_SENS_SM2)
    /// </summary>
    public bool TryRead(out double tempC, out double powerW, out double clockMhz)
    {
        tempC = 0;
        powerW = 0;
        clockMhz = 0;

        // 1. LumeStation SYSTEM PawnIO Daemon (works non-elevated, 0 UAC!)
        if (TryReadLumeDaemonSharedMemory(out tempC, out powerW, out clockMhz))
        {
            DaemonActive = true;
            return tempC > 1 || powerW > 0.5;
        }
        DaemonActive = false;

        // 2. Direct in-process PawnIO (if LumeStation is running as Administrator)
        if (_isAdmin)
        {
            if (!_directInitAttempted)
            {
                _directInitAttempted = true;
                try
                {
                    var comp = new Computer { IsCpuEnabled = true };
                    comp.Open();
                    _directComputer = comp;
                }
                catch { _directComputer = null; }
            }

            if (_directComputer != null && ReadFromComputer(_directComputer, out tempC, out powerW, out clockMhz))
                return tempC > 1 || powerW > 0.5;
        }

        // 3. HWiNFO64 Shared Memory fallback (if user runs HWiNFO64)
        if (TryReadHwInfoSharedMemory(out tempC, out powerW, out clockMhz))
            return tempC > 1 || powerW > 0.5;

        return false;
    }

    private static bool TryReadLumeDaemonSharedMemory(out double tempC, out double powerW, out double clockMhz)
    {
        tempC = 0;
        powerW = 0;
        clockMhz = 0;
        try
        {
            using var mmf = MemoryMappedFile.OpenExisting(SharedMemName, MemoryMappedFileRights.Read);
            using var view = mmf.CreateViewAccessor(0, SharedMemSize, MemoryMappedFileAccess.Read);
            view.Read(0, out SharedCpuPacket pkt);
            if (pkt.Magic != MagicHeader) return false;
            long ageMs = DateTimeOffset.UtcNow.ToUnixTimeMilliseconds() - pkt.TimestampUtcMs;
            if (ageMs < -5000 || ageMs > 10000) return false;

            if (pkt.CpuTempC > 1 && pkt.CpuTempC < 130) tempC = pkt.CpuTempC;
            if (pkt.CpuPowerW > 0.1 && pkt.CpuPowerW < 600) powerW = pkt.CpuPowerW;
            if (pkt.CpuClockMhz > 100 && pkt.CpuClockMhz < 9000) clockMhz = pkt.CpuClockMhz;
            return true;
        }
        catch
        {
            return false;
        }
    }

    /// <summary>
    /// Reads CPU Temperature (°C) and CPU Package Power (W) from HWiNFO64 Shared Memory (v1/v2)
    /// when HWiNFO64 is running with "Shared Memory Support" enabled.
    /// </summary>
    private static bool TryReadHwInfoSharedMemory(out double tempC, out double powerW, out double clockMhz)
    {
        tempC = 0;
        powerW = 0;
        clockMhz = 0;
        try
        {
            using var mmf = MemoryMappedFile.OpenExisting(@"Global\HWiNFO_SENS_SM2", MemoryMappedFileRights.Read);
            using var view = mmf.CreateViewAccessor(0, 0, MemoryMappedFileAccess.Read);

            uint sig = view.ReadUInt32(0);
            if (sig != 0x53695748) return false; // 'HWiS'

            uint readingOffset = view.ReadUInt32(32);
            uint readingSize = view.ReadUInt32(36);
            uint readingCount = view.ReadUInt32(40);
            if (readingSize < 300 || readingCount == 0 || readingCount > 4096) return false;

            var labelBuf = new byte[128];
            int bestTempPrio = -1;
            int bestPwrPrio = -1;

            for (uint i = 0; i < readingCount; i++)
            {
                long off = readingOffset + (long)i * readingSize;
                uint rType = view.ReadUInt32(off); // 1 = Temp, 5 = Power, 6 = Clock
                if (rType != 1 && rType != 5) continue;

                // HWiNFO_SENSORS_READING_ELEMENT layout:
                // 0: tReading (4), 4: dwSensorIndex (4), 8: dwReadingID (4),
                // 12: szLabelOrig[128], 140: szLabelUser[128], 268: szUnit[16], 284: Value (double)
                view.ReadArray(off + 12, labelBuf, 0, 128);
                int nul = Array.IndexOf(labelBuf, (byte)0);
                var label = Encoding.ASCII.GetString(labelBuf, 0, nul >= 0 ? nul : 128).Trim();
                double val = view.ReadDouble(off + 284);
                if (double.IsNaN(val) || double.IsInfinity(val)) continue;

                if (rType == 1 && val > 5 && val < 125)
                {
                    int prio = label.Contains("Tctl/Tdie", StringComparison.OrdinalIgnoreCase) ? 10
                        : label.Equals("CPU Package", StringComparison.OrdinalIgnoreCase) ? 9
                        : label.Contains("CPU (Tdie)", StringComparison.OrdinalIgnoreCase) ? 8
                        : label.Contains("Core Temperatures", StringComparison.OrdinalIgnoreCase) ? 6
                        : label.StartsWith("CPU", StringComparison.OrdinalIgnoreCase) ? 4
                        : -1;
                    if (prio > bestTempPrio) { bestTempPrio = prio; tempC = val; }
                }
                else if (rType == 5 && val > 0.5 && val < 600)
                {
                    int prio = label.Equals("CPU Package Power", StringComparison.OrdinalIgnoreCase) ? 10
                        : label.Contains("CPU Package", StringComparison.OrdinalIgnoreCase) ? 8
                        : label.Contains("Package Power", StringComparison.OrdinalIgnoreCase) ? 6
                        : -1;
                    if (prio > bestPwrPrio) { bestPwrPrio = prio; powerW = val; }
                }
            }
            return tempC > 1 || powerW > 0.5;
        }
        catch
        {
            return false;
        }
    }

    private static bool ReadFromComputer(Computer computer, out double tempC, out double powerW, out double clockMhz)
    {
        tempC = 0;
        powerW = 0;
        clockMhz = 0;
        try
        {
            int bestTempPrio = -1;
            int bestPwrPrio = -1;

            foreach (var hw in computer.Hardware)
            {
                if (hw.HardwareType != HardwareType.Cpu) continue;
                hw.Update();

                foreach (var s in hw.Sensors)
                {
                    if (s.Value is not float v || float.IsNaN(v) || float.IsInfinity(v)) continue;
                    var name = s.Name ?? "";

                    if (s.SensorType == SensorType.Temperature && v > 5f && v < 130f)
                    {
                        int prio = name.Contains("Tctl/Tdie", StringComparison.OrdinalIgnoreCase) ? 10
                            : name.Equals("CPU Package", StringComparison.OrdinalIgnoreCase) ? 9
                            : name.Contains("Tdie", StringComparison.OrdinalIgnoreCase) ? 8
                            : name.Equals("Core Average", StringComparison.OrdinalIgnoreCase) ? 7
                            : name.Contains("Package", StringComparison.OrdinalIgnoreCase) ? 6
                            : name.Contains("CCD1", StringComparison.OrdinalIgnoreCase) ? 5
                            : name.Contains("Core Max", StringComparison.OrdinalIgnoreCase) ? 4
                            : 1;
                        if (prio > bestTempPrio)
                        {
                            bestTempPrio = prio;
                            tempC = v;
                        }
                    }
                    else if (s.SensorType == SensorType.Power && v > 0.2f && v < 600f)
                    {
                        int prio = name.Equals("Package", StringComparison.OrdinalIgnoreCase) ? 10
                            : name.Equals("CPU Package", StringComparison.OrdinalIgnoreCase) ? 9
                            : name.Contains("Package", StringComparison.OrdinalIgnoreCase) ? 7
                            : name.Equals("Cores", StringComparison.OrdinalIgnoreCase) ? 5
                            : 1;
                        if (prio > bestPwrPrio)
                        {
                            bestPwrPrio = prio;
                            powerW = v;
                        }
                    }
                    else if (s.SensorType == SensorType.Clock && v > 100f && v < 9000f)
                    {
                        if (!name.Contains("Bus", StringComparison.OrdinalIgnoreCase) && v > clockMhz)
                            clockMhz = v;
                    }
                }
            }
            return tempC > 1 || powerW > 0.5 || clockMhz > 100;
        }
        catch
        {
            return false;
        }
    }

    /// <summary>
    /// Headless background loop invoked via `LumeStation.exe --cpu-sensor-daemon` by the
    /// SYSTEM Scheduled Task `LumeStationCpuSensor`. Reads real CPU Temp (°C) and CPU Package Power (W)
    /// via Microsoft-WHQL-signed PawnIO and publishes them to Global\LumeCpuSensorsV1 every 1s.
    /// </summary>
    public static void RunDaemonLoop()
    {
        using var mutex = new Mutex(true, @"Global\LumeStationCpuSensorDaemonMutex", out bool createdNew);
        if (!createdNew) return;

        IntPtr sd = IntPtr.Zero;
        IntPtr hMap = IntPtr.Zero;
        IntPtr viewPtr = IntPtr.Zero;
        Computer? comp = null;

        try
        {
            // SYSTEM + Administrators: Full Access; Everyone (WD): Read-Only
            const string sddl = "D:(A;;GA;;;SY)(A;;GA;;;BA)(A;;GR;;;WD)";
            if (!ConvertStringSecurityDescriptorToSecurityDescriptorW(sddl, SDDL_REVISION_1, out sd, out _))
                return;

            var sa = new SECURITY_ATTRIBUTES
            {
                nLength = Marshal.SizeOf<SECURITY_ATTRIBUTES>(),
                lpSecurityDescriptor = sd,
                bInheritHandle = 0
            };

            hMap = CreateFileMappingW(new IntPtr(-1), ref sa, PAGE_READWRITE, 0, SharedMemSize, SharedMemName);
            if (hMap == IntPtr.Zero) return;

            viewPtr = MapViewOfFile(hMap, FILE_MAP_ALL_ACCESS, 0, 0, (UIntPtr)SharedMemSize);
            if (viewPtr == IntPtr.Zero) return;

            comp = new Computer { IsCpuEnabled = true };
            comp.Open();

            using var gamdiasDisplay = new GamdiasDisplayBridge();

            while (true)
            {
                ReadFromComputer(comp, out double t, out double p, out double c);
                var pkt = new SharedCpuPacket
                {
                    Magic = MagicHeader,
                    SourceFlags = 1,
                    TimestampUtcMs = DateTimeOffset.UtcNow.ToUnixTimeMilliseconds(),
                    CpuTempC = (float)t,
                    CpuPowerW = (float)p,
                    CpuClockMhz = (float)c
                };
                Marshal.StructureToPtr(pkt, viewPtr, fDeleteOld: false);

                // Project real CPU temperature onto GAMDIAS Digital Display AIO watercoolers (1B80:B53C/B53A/B538/B554)
                // automatically when ZEUS CAST isn't running (e.g., inside LumeStation OS)!
                if (t > 1.0 && t < 125.0)
                    gamdiasDisplay.UpdateTemperature(t);

                Thread.Sleep(1000);
            }
        }
        catch { }
        finally
        {
            try { comp?.Close(); } catch { }
            if (viewPtr != IntPtr.Zero) UnmapViewOfFile(viewPtr);
            if (hMap != IntPtr.Zero) CloseHandle(hMap);
            if (sd != IntPtr.Zero) LocalFree(sd);
        }
    }

    public void Dispose()
    {
        try { _directComputer?.Close(); } catch { }
        _directComputer = null;
    }
}
