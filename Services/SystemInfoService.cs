using System.Runtime.InteropServices;
using System.Text.Json;
using System.Text.RegularExpressions;
using Microsoft.Win32;

namespace LumeConsole.Services;

public sealed class DiskInfoDto
{
    public string Letter { get; set; } = "";
    public string Label { get; set; } = "";
    public double TotalGb { get; set; }
    public double FreeGb { get; set; }
}

public sealed class SystemInfoDto
{
    public string Cpu { get; set; } = "Detectando processador...";
    public int Cores { get; set; }
    public int Threads { get; set; }
    public string Gpu { get; set; } = "Detectando placa de vídeo...";
    public double RamGb { get; set; }
    public string Board { get; set; } = "";
    public string Os { get; set; } = Environment.OSVersion.ToString();
    public string MachineName { get; set; } = Environment.MachineName;
    public List<DiskInfoDto> Disks { get; set; } = new();
    public bool FromCache { get; set; }
}

/// <summary>
/// 100% Native C# Hardware & OS Telemetry Reader (Registry + Win32 Kernel APIs).
/// Zero external process spawns (never launches powershell.exe or cmd.exe on startup!).
/// </summary>
public sealed class SystemInfoService
{
    private static readonly JsonSerializerOptions JsonOpts = new()
    {
        PropertyNamingPolicy = JsonNamingPolicy.CamelCase,
        PropertyNameCaseInsensitive = true,
        WriteIndented = true
    };

    private readonly SettingsStore _store;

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

    [DllImport("kernel32.dll", SetLastError = true)]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static extern bool GlobalMemoryStatusEx(ref MEMORYSTATUSEX lpBuffer);

    [DllImport("kernel32.dll", SetLastError = true)]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static extern bool GetLogicalProcessorInformationEx(int relationshipType, IntPtr buffer, ref uint returnedLength);

    public SystemInfoService(SettingsStore store) => _store = store;

    public SystemInfoDto LoadCachedOrQuick()
    {
        try
        {
            if (File.Exists(_store.SysInfoCachePath))
            {
                var cached = JsonSerializer.Deserialize<SystemInfoDto>(File.ReadAllText(_store.SysInfoCachePath), JsonOpts);
                if (cached != null)
                {
                    cached.FromCache = true;
                    return cached;
                }
            }
        }
        catch { }

        return ReadNativeSnapshot();
    }

    public Task<SystemInfoDto> RefreshAsync()
    {
        return Task.Run(() =>
        {
            var dto = ReadNativeSnapshot();
            try
            {
                Directory.CreateDirectory(Path.GetDirectoryName(_store.SysInfoCachePath)!);
                File.WriteAllText(_store.SysInfoCachePath, JsonSerializer.Serialize(dto, JsonOpts));
            }
            catch { }
            return dto;
        });
    }

    private static SystemInfoDto ReadNativeSnapshot()
    {
        int threads = Environment.ProcessorCount;
        int cores = ReadPhysicalCoreCount();
        if (cores <= 0 || cores > threads) cores = Math.Max(1, threads / 2);

        return new SystemInfoDto
        {
            Cpu = ReadCpuName(),
            Cores = cores,
            Threads = threads,
            Gpu = ReadPrimaryGpuName(),
            RamGb = ReadTotalRamGb(),
            Board = ReadMotherboardName(),
            Os = ReadWindowsCaption(),
            MachineName = Environment.MachineName,
            Disks = ReadDisksQuick(),
            FromCache = false
        };
    }

    private static string ReadCpuName()
    {
        try
        {
            using var key = Registry.LocalMachine.OpenSubKey(@"HARDWARE\DESCRIPTION\System\CentralProcessor\0", writable: false);
            var raw = key?.GetValue("ProcessorNameString") as string;
            if (!string.IsNullOrWhiteSpace(raw))
            {
                var clean = Regex.Replace(raw, @"\(R\)|\(TM\)", "", RegexOptions.IgnoreCase);
                return Regex.Replace(clean, @"\s+", " ").Trim();
            }
        }
        catch { }
        return Environment.GetEnvironmentVariable("PROCESSOR_IDENTIFIER") ?? "x64 Processor";
    }

    private static int ReadPhysicalCoreCount()
    {
        const int RelationProcessorCore = 0;
        uint len = 0;
        GetLogicalProcessorInformationEx(RelationProcessorCore, IntPtr.Zero, ref len);
        if (len == 0) return 0;

        IntPtr buf = Marshal.AllocHGlobal((int)len);
        try
        {
            if (!GetLogicalProcessorInformationEx(RelationProcessorCore, buf, ref len))
                return 0;

            int count = 0;
            int offset = 0;
            while (offset < (int)len)
            {
                int size = Marshal.ReadInt32(buf, offset + 4);
                if (size <= 0) break;
                count++;
                offset += size;
            }
            return count;
        }
        catch
        {
            return 0;
        }
        finally
        {
            Marshal.FreeHGlobal(buf);
        }
    }

    private static double ReadTotalRamGb()
    {
        try
        {
            var ms = new MEMORYSTATUSEX { dwLength = (uint)Marshal.SizeOf<MEMORYSTATUSEX>() };
            if (GlobalMemoryStatusEx(ref ms) && ms.ullTotalPhys > 0)
                return Math.Round(ms.ullTotalPhys / 1073741824.0, 1);
        }
        catch { }
        return 0;
    }

    private static string ReadMotherboardName()
    {
        try
        {
            using var key = Registry.LocalMachine.OpenSubKey(@"HARDWARE\DESCRIPTION\System\BIOS", writable: false);
            var mfg = (key?.GetValue("BaseBoardManufacturer") as string ?? "").Trim();
            var prod = (key?.GetValue("BaseBoardProduct") as string ?? "").Trim();
            var combined = $"{mfg} {prod}".Trim();
            if (!string.IsNullOrWhiteSpace(combined)) return combined;
        }
        catch { }
        return "";
    }

    private static string ReadWindowsCaption()
    {
        try
        {
            using var key = Registry.LocalMachine.OpenSubKey(@"SOFTWARE\Microsoft\Windows NT\CurrentVersion", writable: false);
            var prod = (key?.GetValue("ProductName") as string ?? "Windows").Trim();
            var buildStr = (key?.GetValue("CurrentBuildNumber") as string ?? "").Trim();
            var dispVer = (key?.GetValue("DisplayVersion") as string ?? "").Trim();
            if (int.TryParse(buildStr, out var build) && build >= 22000 && prod.Contains("Windows 10", StringComparison.OrdinalIgnoreCase))
                prod = prod.Replace("Windows 10", "Windows 11", StringComparison.OrdinalIgnoreCase);
            return string.IsNullOrWhiteSpace(dispVer) ? prod : $"{prod} ({dispVer})";
        }
        catch { }
        return Environment.OSVersion.ToString();
    }

    private static string ReadPrimaryGpuName()
    {
        const string displayClassPath = @"SYSTEM\CurrentControlSet\Control\Class\{4d36e968-e325-11ce-bfc1-08002be10318}";
        var candidates = new List<(string Name, int Priority)>();

        try
        {
            using var root = Registry.LocalMachine.OpenSubKey(displayClassPath, writable: false);
            if (root != null)
            {
                foreach (var subName in root.GetSubKeyNames())
                {
                    if (!Regex.IsMatch(subName, @"^\d{4}$")) continue;
                    try
                    {
                        using var sub = root.OpenSubKey(subName, writable: false);
                        var desc = (sub?.GetValue("DriverDesc") as string
                                    ?? sub?.GetValue("HardwareInformation.AdapterString") as string
                                    ?? "").Trim();
                        if (string.IsNullOrWhiteSpace(desc)) continue;
                        if (desc.Contains("Microsoft Basic", StringComparison.OrdinalIgnoreCase)
                            || desc.Contains("Virtual Display", StringComparison.OrdinalIgnoreCase)
                            || desc.Contains("Parsec", StringComparison.OrdinalIgnoreCase)
                            || desc.Contains("SudoMaker", StringComparison.OrdinalIgnoreCase)
                            || desc.Contains("Indirect Display", StringComparison.OrdinalIgnoreCase))
                        {
                            candidates.Add((desc, 0));
                            continue;
                        }

                        int prio = 1;
                        if (desc.Contains("NVIDIA", StringComparison.OrdinalIgnoreCase)
                            || desc.Contains("GeForce", StringComparison.OrdinalIgnoreCase)
                            || desc.Contains("RTX", StringComparison.OrdinalIgnoreCase)
                            || desc.Contains("GTX", StringComparison.OrdinalIgnoreCase))
                            prio = 3;
                        else if (desc.Contains("Radeon", StringComparison.OrdinalIgnoreCase)
                                 || desc.Contains("AMD", StringComparison.OrdinalIgnoreCase)
                                 || desc.Contains("Arc", StringComparison.OrdinalIgnoreCase))
                            prio = 2;

                        candidates.Add((desc, prio));
                    }
                    catch { }
                }
            }
        }
        catch { }

        return candidates.OrderByDescending(c => c.Priority).Select(c => c.Name).FirstOrDefault() ?? "GPU Integrada";
    }

    private static List<DiskInfoDto> ReadDisksQuick()
    {
        var list = new List<DiskInfoDto>();
        foreach (var d in DriveInfo.GetDrives())
        {
            try
            {
                if (!d.IsReady || d.DriveType != DriveType.Fixed) continue;
                list.Add(new DiskInfoDto
                {
                    Letter = d.Name.TrimEnd('\\'),
                    Label = string.IsNullOrWhiteSpace(d.VolumeLabel) ? "Disco Local" : d.VolumeLabel,
                    TotalGb = Math.Round(d.TotalSize / 1073741824.0, 1),
                    FreeGb = Math.Round(d.AvailableFreeSpace / 1073741824.0, 1)
                });
            }
            catch { }
        }
        return list;
    }
}
