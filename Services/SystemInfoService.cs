using System.Diagnostics;
using System.Text.Json;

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

public sealed class SystemInfoService
{
    private static readonly JsonSerializerOptions JsonOpts = new()
    {
        PropertyNamingPolicy = JsonNamingPolicy.CamelCase,
        PropertyNameCaseInsensitive = true,
        WriteIndented = true
    };

    private readonly SettingsStore _store;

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

        return new SystemInfoDto
        {
            Cpu = Environment.GetEnvironmentVariable("PROCESSOR_IDENTIFIER") ?? "x64 Processor",
            Threads = Environment.ProcessorCount,
            Disks = ReadDisksQuick()
        };
    }

    public async Task<SystemInfoDto> RefreshAsync()
    {
        const string psScript = @"
$ErrorActionPreference='SilentlyContinue'
$cpu = Get-CimInstance Win32_Processor | Select-Object -First 1 Name,NumberOfCores,NumberOfLogicalProcessors
$gpu = Get-CimInstance Win32_VideoController | Where-Object { $_.PNPDeviceID -like 'PCI*' } | Select-Object -First 1 Name
$ram = (Get-CimInstance Win32_PhysicalMemory | Measure-Object -Property Capacity -Sum).Sum
$board = Get-CimInstance Win32_BaseBoard | Select-Object -First 1 Manufacturer,Product
$os = (Get-CimInstance Win32_OperatingSystem | Select-Object -First 1 Caption).Caption
[ordered]@{
  cpu = ($cpu.Name -replace '\(R\)|\(TM\)','' -replace '\s+',' ').Trim()
  cores = [int]$cpu.NumberOfCores
  threads = [int]$cpu.NumberOfLogicalProcessors
  gpu = if ($gpu.Name) { $gpu.Name.Trim() } else { 'GPU Integrada' }
  ramGb = [math]::Round(($ram / 1GB), 1)
  board = (""$($board.Manufacturer) $($board.Product)"").Trim()
  os = if ($os) { $os.Trim() } else { 'Windows' }
} | ConvertTo-Json -Compress";

        var dto = new SystemInfoDto
        {
            Disks = ReadDisksQuick(),
            Threads = Environment.ProcessorCount
        };

        try
        {
            var psi = new ProcessStartInfo
            {
                FileName = "powershell.exe",
                Arguments = $"-NoProfile -NonInteractive -ExecutionPolicy Bypass -Command \"{psScript.Replace("\"", "\\\"")}\"",
                RedirectStandardOutput = true,
                RedirectStandardError = true,
                UseShellExecute = false,
                CreateNoWindow = true
            };

            using var proc = Process.Start(psi);
            if (proc != null)
            {
                var output = await proc.StandardOutput.ReadToEndAsync();
                await proc.WaitForExitAsync();
                if (!string.IsNullOrWhiteSpace(output))
                {
                    using var doc = JsonDocument.Parse(output.Trim());
                    var root = doc.RootElement;
                    if (root.TryGetProperty("cpu", out var c) && c.GetString() is { Length: > 0 } cs) dto.Cpu = cs;
                    if (root.TryGetProperty("cores", out var co) && co.TryGetInt32(out var ci)) dto.Cores = ci;
                    if (root.TryGetProperty("threads", out var th) && th.TryGetInt32(out var ti)) dto.Threads = ti;
                    if (root.TryGetProperty("gpu", out var g) && g.GetString() is { Length: > 0 } gs) dto.Gpu = gs;
                    if (root.TryGetProperty("ramGb", out var r) && r.TryGetDouble(out var rd)) dto.RamGb = rd;
                    if (root.TryGetProperty("board", out var b) && b.GetString() is { Length: > 0 } bs) dto.Board = bs;
                    if (root.TryGetProperty("os", out var o) && o.GetString() is { Length: > 0 } os) dto.Os = os;
                }
            }

            File.WriteAllText(_store.SysInfoCachePath, JsonSerializer.Serialize(dto, JsonOpts));
        }
        catch { }

        return dto;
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
