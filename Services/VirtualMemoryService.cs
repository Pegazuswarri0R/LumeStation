using System.Diagnostics;
using System.Runtime.InteropServices;
using System.Text;
using System.Text.RegularExpressions;
using Microsoft.Win32;

namespace LumeConsole.Services;

public sealed class VirtualMemDriveDto
{
    public string Drive { get; set; } = "C";
    public string Label { get; set; } = "";
    public double TotalGb { get; set; }
    public double FreeGb { get; set; }
    public bool HasPagefile { get; set; }
}

public sealed class VirtualMemorySnapshotDto
{
    public long PhysicalTotalMb { get; set; }
    public long PhysicalFreeMb { get; set; }
    public long CommitTotalMb { get; set; }
    public long CommitLimitMb { get; set; }
    public long CommitPeakMb { get; set; }
    public long CommitFreeMb { get; set; }
    public int CommitLoadPercent { get; set; }
    public long PagefileActiveMb { get; set; }
    public string PagingMode { get; set; } = "auto"; // auto | custom | disabled
    public string PagingSummary { get; set; } = "";
    public List<string> RawPagingEntries { get; set; } = new();
    public string Health { get; set; } = "healthy"; // healthy | warning | critical
    public string Headline { get; set; } = "";
    public string Diagnosis { get; set; } = "";
    public int RecommendedMinMb { get; set; } = 16384;
    public int RecommendedMaxMb { get; set; } = 32768;
    public string RecommendedDrive { get; set; } = "C";
    public bool RebootPending { get; set; }
    public List<VirtualMemDriveDto> Drives { get; set; } = new();
}

public sealed class RecompTargetDto
{
    public string Name { get; set; } = "";
    public string Engine { get; set; } = "Larp / VODKA";
    public string RootDir { get; set; } = "";
    public string SettingsPath { get; set; } = "";
    public string OptionsPath { get; set; } = "";
    public string LaunchScriptPath { get; set; } = "";
    public string Resolution { get; set; } = "default";
    public string Upscaler { get; set; } = "default";
    public string UpscalerMode { get; set; } = "default";
    public string StreamBudget { get; set; } = "default";
    public string TextureDetail { get; set; } = "default";
    public string VrsEnabled { get; set; } = "default";
    public bool CopySlabOptimized { get; set; }
    public bool HasBackup { get; set; }
    public bool IsOptimized { get; set; }
    public string GpuDetected { get; set; } = "";
    public int GpuVramGb { get; set; }
    public string StatusNote { get; set; } = "";
}

/// <summary>
/// Gerenciador Nativo de Memória Virtual (Pagefile / Commit Charge) e
/// Otimizador de VRAM/FPS para Recomps baseados em Larp / VODKA / StivenLVDK.
/// </summary>
public sealed class VirtualMemoryService
{
    private bool _rebootPending;

    #region Win32 Interop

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
    private struct PERFORMANCE_INFORMATION
    {
        public uint cb;
        public UIntPtr CommitTotal;
        public UIntPtr CommitLimit;
        public UIntPtr CommitPeak;
        public UIntPtr PhysicalTotal;
        public UIntPtr PhysicalAvailable;
        public UIntPtr SystemCache;
        public UIntPtr KernelTotal;
        public UIntPtr KernelPaged;
        public UIntPtr KernelNonpaged;
        public UIntPtr PageSize;
        public uint HandleCount;
        public uint ProcessCount;
        public uint ThreadCount;
    }

    [DllImport("kernel32.dll", SetLastError = true)]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static extern bool GlobalMemoryStatusEx(ref MEMORYSTATUSEX lpBuffer);

    [DllImport("psapi.dll", SetLastError = true)]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static extern bool GetPerformanceInfo(out PERFORMANCE_INFORMATION pPerformanceInformation, uint cb);

    #endregion

    public VirtualMemorySnapshotDto GetSnapshot()
    {
        var dto = new VirtualMemorySnapshotDto { RebootPending = _rebootPending };

        try
        {
            var ms = new MEMORYSTATUSEX { dwLength = (uint)Marshal.SizeOf<MEMORYSTATUSEX>() };
            if (GlobalMemoryStatusEx(ref ms))
            {
                dto.PhysicalTotalMb = (long)(ms.ullTotalPhys / (1024UL * 1024UL));
                dto.PhysicalFreeMb = (long)(ms.ullAvailPhys / (1024UL * 1024UL));
                dto.CommitLimitMb = (long)(ms.ullTotalPageFile / (1024UL * 1024UL));
                dto.CommitFreeMb = (long)(ms.ullAvailPageFile / (1024UL * 1024UL));
                dto.CommitTotalMb = Math.Max(0, dto.CommitLimitMb - dto.CommitFreeMb);
            }

            if (GetPerformanceInfo(out var pi, (uint)Marshal.SizeOf<PERFORMANCE_INFORMATION>()))
            {
                ulong pageBytes = (ulong)pi.PageSize;
                if (pageBytes > 0)
                {
                    dto.CommitTotalMb = (long)(((ulong)pi.CommitTotal * pageBytes) / (1024UL * 1024UL));
                    dto.CommitLimitMb = (long)(((ulong)pi.CommitLimit * pageBytes) / (1024UL * 1024UL));
                    dto.CommitPeakMb = (long)(((ulong)pi.CommitPeak * pageBytes) / (1024UL * 1024UL));
                    dto.CommitFreeMb = Math.Max(0, dto.CommitLimitMb - dto.CommitTotalMb);
                }
            }

            dto.PagefileActiveMb = Math.Max(0, dto.CommitLimitMb - dto.PhysicalTotalMb);
            dto.CommitLoadPercent = dto.CommitLimitMb > 0
                ? (int)Math.Clamp(Math.Round(dto.CommitTotalMb * 100.0 / dto.CommitLimitMb), 0, 100)
                : 0;
        }
        catch { }

        // Read Windows Registry PagingFiles configuration (read-only HKLM is always allowed)
        try
        {
            using var key = Registry.LocalMachine.OpenSubKey(@"SYSTEM\CurrentControlSet\Control\Session Manager\Memory Management", writable: false);
            var raw = key?.GetValue("PagingFiles") as string[];
            if (raw != null && raw.Length > 0)
            {
                foreach (var entry in raw)
                {
                    var clean = (entry ?? "").Trim();
                    if (!string.IsNullOrEmpty(clean)) dto.RawPagingEntries.Add(clean);
                }
            }

            if (dto.RawPagingEntries.Count == 0)
            {
                dto.PagingMode = "disabled";
                dto.PagingSummary = "Desativado (risco alto de crash em Recomps e jogos AAA)";
            }
            else if (dto.RawPagingEntries.Any(e => e.StartsWith("?:", StringComparison.OrdinalIgnoreCase) || e.EndsWith(" 0 0", StringComparison.OrdinalIgnoreCase)))
            {
                dto.PagingMode = "auto";
                dto.PagingSummary = $"Gerenciado pelo Windows (ativo: {FormatGb(dto.PagefileActiveMb)})";
            }
            else
            {
                dto.PagingMode = "custom";
                dto.PagingSummary = string.Join(" · ", dto.RawPagingEntries.Select(FormatPagingEntry));
            }
        }
        catch
        {
            dto.PagingMode = "auto";
            dto.PagingSummary = $"Ativo: {FormatGb(dto.PagefileActiveMb)}";
        }

        // Fixed drives for SSD placement selection
        try
        {
            foreach (var d in DriveInfo.GetDrives())
            {
                if (!d.IsReady || d.DriveType != DriveType.Fixed) continue;
                var letter = d.Name.Substring(0, 1).ToUpperInvariant();
                var hasPf = dto.RawPagingEntries.Any(e => e.StartsWith($"{letter}:", StringComparison.OrdinalIgnoreCase))
                            || File.Exists($"{letter}:\\pagefile.sys");
                dto.Drives.Add(new VirtualMemDriveDto
                {
                    Drive = letter,
                    Label = string.IsNullOrWhiteSpace(d.VolumeLabel) ? "Disco Local" : d.VolumeLabel,
                    TotalGb = Math.Round(d.TotalSize / 1073741824.0, 1),
                    FreeGb = Math.Round(d.AvailableFreeSpace / 1073741824.0, 1),
                    HasPagefile = hasPf
                });
            }
        }
        catch { }

        // Recommended drive: C: if it has >= 45 GB free, otherwise the fixed drive with most free space
        var cDrive = dto.Drives.FirstOrDefault(d => d.Drive == "C");
        if (cDrive != null && cDrive.FreeGb >= 45)
        {
            dto.RecommendedDrive = "C";
        }
        else
        {
            dto.RecommendedDrive = dto.Drives.OrderByDescending(d => d.FreeGb).FirstOrDefault()?.Drive ?? "C";
        }

        // Recommended pagefile size based on physical RAM (Recomps like VODKA/Larp commit ~25-38 GB!)
        var ramGb = dto.PhysicalTotalMb / 1024.0;
        if (ramGb <= 18)
        {
            dto.RecommendedMinMb = 16384;
            dto.RecommendedMaxMb = 32768;
        }
        else if (ramGb <= 36)
        {
            dto.RecommendedMinMb = 16384;
            dto.RecommendedMaxMb = 32768;
        }
        else
        {
            dto.RecommendedMinMb = 16384;
            dto.RecommendedMaxMb = 32768;
        }

        // Health evaluation
        if (dto.PagingMode == "disabled" || dto.PagefileActiveMb < 2048)
        {
            dto.Health = "critical";
            dto.Headline = "⚠️ Memória Virtual desativada ou muito baixa!";
            dto.Diagnosis = "Recomps (Larp/VODKA) e jogos DirectStorage/UE5 reservam 20–35 GB de Commit Virtual mesmo sem encher a RAM. Ative o perfil Recomp Seguro (16–32 GB) para eliminar crashes.";
        }
        else if (dto.CommitFreeMb < 14336 || (ramGb <= 34 && dto.PagefileActiveMb < 12288))
        {
            dto.Health = "warning";
            dto.Headline = "⚡ Folga de Commit Virtual apertada para Recomps pesados";
            dto.Diagnosis = $"Commit livre atual: {FormatGb(dto.CommitFreeMb)} (Pagefile ativo: {FormatGb(dto.PagefileActiveMb)}). Aplicar o perfil Recomp Seguro (16–32 GB) garante folga estável durante compilação de shaders e streaming.";
        }
        else
        {
            dto.Health = "healthy";
            dto.Headline = "✅ Memória Virtual saudável para jogos e Recomps";
            dto.Diagnosis = $"Limite total de Commit em {FormatGb(dto.CommitLimitMb)} ({FormatGb(dto.CommitFreeMb)} livres). Se algum Recomp fechar por falta de memória virtual, use o perfil Recomp Pesado (24–48 GB).";
        }

        return dto;
    }

    public (bool Ok, string Message) ApplyPagefileProfileElevated(string mode, string driveLetter, int minMb, int maxMb)
    {
        mode = (mode ?? "recomp_safe").Trim().ToLowerInvariant();
        driveLetter = string.IsNullOrWhiteSpace(driveLetter) ? "C" : driveLetter.Trim().Substring(0, 1).ToUpperInvariant();

        if (mode == "recomp_safe")
        {
            minMb = 16384;
            maxMb = 32768;
        }
        else if (mode == "recomp_heavy")
        {
            minMb = 24576;
            maxMb = 49152;
        }
        else if (mode != "auto")
        {
            minMb = Math.Clamp(minMb, 4096, 65536);
            maxMb = Math.Clamp(Math.Max(maxMb, minMb), minMb, 98304);
        }

        if (mode != "auto")
        {
            try
            {
                var di = new DriveInfo(driveLetter);
                if (!di.IsReady || di.DriveType != DriveType.Fixed)
                    return (false, $"Unidade {driveLetter}: não é um disco fixo disponível.");

                var freeMb = di.AvailableFreeSpace / (1024L * 1024L);
                if (freeMb < maxMb + 8192)
                {
                    return (false, $"Espaço livre insuficiente em {driveLetter}: ({freeMb / 1024.0:F1} GB livres). São necessários pelo menos {(maxMb + 8192) / 1024.0:F0} GB livres para aplicar {minMb / 1024}–{maxMb / 1024} GB com segurança.");
                }
            }
            catch (Exception ex)
            {
                return (false, $"Não foi possível validar o disco {driveLetter}: {ex.Message}");
            }
        }

        string psBody;
        if (mode == "auto")
        {
            psBody = @"
$ErrorActionPreference = 'Stop'
$cs = Get-CimInstance Win32_ComputerSystem
Set-CimInstance -InputObject $cs -Property @{ AutomaticManagedPagefile = $true }
Set-ItemProperty -Path 'HKLM:\SYSTEM\CurrentControlSet\Control\Session Manager\Memory Management' -Name 'PagingFiles' -Type MultiString -Value @('?:\pagefile.sys')
";
        }
        else
        {
            var entry = $"{driveLetter}:\\pagefile.sys {minMb} {maxMb}";
            psBody = $@"
$ErrorActionPreference = 'Stop'
$cs = Get-CimInstance Win32_ComputerSystem
if ($cs.AutomaticManagedPagefile) {{
    Set-CimInstance -InputObject $cs -Property @{{ AutomaticManagedPagefile = $false }}
}}
Get-CimInstance Win32_PageFileSetting -ErrorAction SilentlyContinue | Remove-CimInstance -ErrorAction SilentlyContinue
Set-ItemProperty -Path 'HKLM:\SYSTEM\CurrentControlSet\Control\Session Manager\Memory Management' -Name 'PagingFiles' -Type MultiString -Value @('{entry}')
";
        }

        var tempScript = Path.Combine(Path.GetTempPath(), $"lumestation_pagefile_{Guid.NewGuid():N}.ps1");
        try
        {
            File.WriteAllText(tempScript, psBody, new UTF8Encoding(false));
            var psi = new ProcessStartInfo
            {
                FileName = "powershell.exe",
                Arguments = $"-NoProfile -ExecutionPolicy Bypass -File \"{tempScript}\"",
                UseShellExecute = true,
                Verb = "runas",
                WindowStyle = ProcessWindowStyle.Hidden
            };
            using var proc = Process.Start(psi);
            if (proc == null) return (false, "Não foi possível iniciar o configurador elevado.");
            proc.WaitForExit(20000);
            if (proc.ExitCode != 0)
                return (false, $"Windows retornou código {proc.ExitCode} ao configurar o arquivo de paginação.");

            _rebootPending = true;
            var label = mode == "auto"
                ? "Gerenciado automaticamente pelo Windows"
                : $"{driveLetter}:\\pagefile.sys ({minMb / 1024} GB inicial → {maxMb / 1024} GB máximo)";
            return (true, $"Memória Virtual configurada para {label}! Reinicie o PC para o Windows aplicar o novo limite de Commit.");
        }
        catch (System.ComponentModel.Win32Exception ex) when (ex.NativeErrorCode == 1223)
        {
            return (false, "Configuração cancelada no aviso de Administrador (UAC).");
        }
        catch (Exception ex)
        {
            return (false, $"Erro ao aplicar memória virtual: {ex.Message}");
        }
        finally
        {
            try { if (File.Exists(tempScript)) File.Delete(tempScript); } catch { }
        }
    }

    // ═══════════════════ RECOMP VRAM & FPS AUTO-OPTIMIZER (Larp / VODKA / StivenLVDK) ═══════════════════

    public List<RecompTargetDto> ScanRecomps(IEnumerable<string>? candidatePaths = null, string? knownGpuName = null)
    {
        var dirs = new HashSet<string>(StringComparer.OrdinalIgnoreCase);

        if (candidatePaths != null)
        {
            foreach (var p in candidatePaths)
            {
                if (string.IsNullOrWhiteSpace(p)) continue;
                try
                {
                    var dir = Directory.Exists(p) ? p : Path.GetDirectoryName(p);
                    if (!string.IsNullOrWhiteSpace(dir) && Directory.Exists(dir))
                    {
                        dirs.Add(dir);
                        // Also check parent if executable was inside bin\
                        var parent = Directory.GetParent(dir)?.FullName;
                        if (!string.IsNullOrWhiteSpace(parent)) dirs.Add(parent);
                    }
                }
                catch { }
            }
        }

        // Also inspect common RECOMP folders on fixed drives (shallow depth 1)
        try
        {
            foreach (var d in DriveInfo.GetDrives())
            {
                if (!d.IsReady || d.DriveType != DriveType.Fixed) continue;
                foreach (var subName in new[] { "RECOMP", "Recomps", "Games\\RECOMP", "Jogos\\RECOMP" })
                {
                    var baseDir = Path.Combine(d.RootDirectory.FullName, subName);
                    if (!Directory.Exists(baseDir)) continue;
                    dirs.Add(baseDir);
                    try
                    {
                        foreach (var child in Directory.GetDirectories(baseDir))
                            dirs.Add(child);
                    }
                    catch { }
                }
            }
        }
        catch { }

        var results = new List<RecompTargetDto>();
        foreach (var dir in dirs)
        {
            var target = TryInspectRecompDir(dir, knownGpuName);
            if (target != null && !results.Any(r => r.RootDir.Equals(target.RootDir, StringComparison.OrdinalIgnoreCase)))
                results.Add(target);
        }

        return results.OrderBy(r => r.Name, StringComparer.OrdinalIgnoreCase).ToList();
    }

    private static RecompTargetDto? TryInspectRecompDir(string dir, string? knownGpuName)
    {
        try
        {
            var optionsPath = Path.Combine(dir, "options.ini");
            var launchPath = Path.Combine(dir, "bin", "launch.ps1");
            var dataDir = Path.Combine(dir, "data");
            if (!File.Exists(optionsPath) || !File.Exists(launchPath) || !Directory.Exists(dataDir))
                return null;

            string? settingsPath = null;
            foreach (var sub in Directory.GetDirectories(dataDir))
            {
                var candidate = Path.Combine(sub, "settings.ini");
                if (File.Exists(candidate))
                {
                    settingsPath = candidate;
                    break;
                }
            }
            if (settingsPath == null) return null;

            var optsText = File.ReadAllText(optionsPath);
            var setText = File.ReadAllText(settingsPath);
            var launchText = File.ReadAllText(launchPath);

            var streamBudget = ReadIniValue(optsText, "stream_budget") ?? "default";
            var resolution = ReadIniValue(setText, "resolution") ?? "default";
            var upscaler = ReadIniValue(setText, "upscaler") ?? "default";
            var upscalerMode = ReadIniValue(setText, "upscaler_mode") ?? "default";
            var texDetail = ReadIniValue(setText, "texture_detail") ?? "default";
            var vrs = ReadIniValue(setText, "vrs_enabled") ?? "default";
            var copySlabOpt = launchText.Contains("LARP_COPY_SLAB_BUDGET", StringComparison.OrdinalIgnoreCase);

            var backupDir = Path.Combine(dir, "backup-lume-antes");
            var hasBackup = File.Exists(Path.Combine(backupDir, "settings.ini")) && File.Exists(Path.Combine(backupDir, "options.ini"));

            // Detect GPU / VRAM from play.log if available
            var gpuName = knownGpuName ?? "";
            int vramGb = 0;
            var playLog = Path.Combine(dir, "logs", "play.log");
            if (File.Exists(playLog))
            {
                try
                {
                    using var fs = new FileStream(playLog, FileMode.Open, FileAccess.Read, FileShare.ReadWrite);
                    using var sr = new StreamReader(fs);
                    for (int i = 0; i < 120 && !sr.EndOfStream; i++)
                    {
                        var line = sr.ReadLine() ?? "";
                        if (line.Contains("selected hardware adapter", StringComparison.OrdinalIgnoreCase))
                        {
                            var mName = Regex.Match(line, @"name.*?=([^\r\n]+?)\s+luid", RegexOptions.IgnoreCase);
                            if (mName.Success) gpuName = StripAnsi(mName.Groups[1].Value).Trim();
                            var mVram = Regex.Match(line, @"vram_mib.*?=(\d+)", RegexOptions.IgnoreCase);
                            if (mVram.Success && int.TryParse(mVram.Groups[1].Value, out var mib))
                                vramGb = (int)Math.Round(mib / 1024.0);
                            break;
                        }
                    }
                }
                catch { }
            }

            if (vramGb <= 0) vramGb = EstimateVramGbFromName(gpuName);

            bool isOpt = copySlabOpt
                         && vrs.Equals("on", StringComparison.OrdinalIgnoreCase)
                         && !upscalerMode.Equals("native", StringComparison.OrdinalIgnoreCase);

            string note;
            if (upscalerMode.Equals("native", StringComparison.OrdinalIgnoreCase))
                note = "Renderizando em Nativo (100%) — alto consumo de GPU/VRAM. Recomendado otimizar!";
            else if (isOpt)
                note = "Perfil LumeStation VRAM & FPS ativo (Copy-Slab Budget + VRS + Upscaler inteligente).";
            else
                note = "Pronto para otimização de VRAM e FPS (backup automático antes de aplicar).";

            return new RecompTargetDto
            {
                Name = Path.GetFileName(dir.TrimEnd('\\', '/')),
                Engine = File.Exists(Path.Combine(dir, "StivenLVDK Launcher.exe")) ? "StivenLVDK (VODKA/Larp)" : "Larp / VODKA",
                RootDir = dir,
                SettingsPath = settingsPath,
                OptionsPath = optionsPath,
                LaunchScriptPath = launchPath,
                Resolution = resolution,
                Upscaler = upscaler,
                UpscalerMode = upscalerMode,
                StreamBudget = streamBudget,
                TextureDetail = texDetail,
                VrsEnabled = vrs,
                CopySlabOptimized = copySlabOpt,
                HasBackup = hasBackup,
                IsOptimized = isOpt,
                GpuDetected = string.IsNullOrWhiteSpace(gpuName) ? "GPU detectada automaticamente" : gpuName,
                GpuVramGb = vramGb,
                StatusNote = note
            };
        }
        catch
        {
            return null;
        }
    }

    public (bool Ok, string Message, RecompTargetDto? Updated) OptimizeRecomp(string rootDir, string preset, string? knownGpuName = null)
    {
        var info = TryInspectRecompDir(rootDir, knownGpuName);
        if (info == null)
            return (false, "Pasta de Recomp Larp/VODKA/StivenLVDK não reconhecida.", null);

        preset = (preset ?? "balanced").Trim().ToLowerInvariant();
        var isAmd = info.GpuDetected.Contains("AMD", StringComparison.OrdinalIgnoreCase)
                    || info.GpuDetected.Contains("Radeon", StringComparison.OrdinalIgnoreCase);
        var upscaler = isAmd ? "fsr" : "dlss";

        // Ensure original backup exists ONCE (never overwrite the true original!)
        var bakDir = Path.Combine(info.RootDir, "backup-lume-antes");
        Directory.CreateDirectory(bakDir);
        if (!File.Exists(Path.Combine(bakDir, "options.ini")))
            File.Copy(info.OptionsPath, Path.Combine(bakDir, "options.ini"), overwrite: false);
        if (!File.Exists(Path.Combine(bakDir, "settings.ini")))
            File.Copy(info.SettingsPath, Path.Combine(bakDir, "settings.ini"), overwrite: false);
        if (!File.Exists(Path.Combine(bakDir, "launch.ps1")))
            File.Copy(info.LaunchScriptPath, Path.Combine(bakDir, "launch.ps1"), overwrite: false);

        // Compute optimal stream_budget for GPU VRAM
        int budgetMb;
        string upMode;
        string texDetail;
        string hairBudget;
        string waterX, waterY;

        if (preset == "ultra_vram")
        {
            budgetMb = info.GpuVramGb >= 12 ? 3200 : (info.GpuVramGb >= 8 ? 2400 : 2000);
            upMode = "balanced";
            texDetail = info.GpuVramGb >= 10 ? "full" : "1 level down";
            hairBudget = "low";
            waterX = "256";
            waterY = "128";
        }
        else // balanced (Zero visible quality loss, high FPS + VRAM savings)
        {
            budgetMb = info.GpuVramGb >= 16 ? 5200
                     : info.GpuVramGb >= 12 ? 4200
                     : info.GpuVramGb >= 8 ? 2600
                     : 2200;
            upMode = "quality";
            texDetail = info.GpuVramGb >= 10 ? "full" : "1 level down";
            hairBudget = "medium";
            waterX = "512";
            waterY = "256";
        }

        // 1. Update options.ini
        var optsText = File.ReadAllText(info.OptionsPath);
        optsText = ReplaceIniKey(optsText, "stream_budget", budgetMb.ToString());
        File.WriteAllText(info.OptionsPath, optsText, new UTF8Encoding(false));

        // 2. Update settings.ini
        var setText = File.ReadAllText(info.SettingsPath);
        setText = ReplaceIniKey(setText, "upscaler", upscaler);
        setText = ReplaceIniKey(setText, "upscaler_mode", upMode);
        setText = ReplaceIniKey(setText, "upscaler_sharpening", "0.6");
        setText = ReplaceIniKey(setText, "texture_detail", texDetail);
        setText = ReplaceIniKey(setText, "hair_gpu_memory_budget", hairBudget);
        setText = ReplaceIniKey(setText, "volumetrics_raymarch_resolution_unclamped", "off");
        setText = ReplaceIniKey(setText, "water_reflection_res_x", waterX);
        setText = ReplaceIniKey(setText, "water_reflection_res_y", waterY);
        setText = ReplaceIniKey(setText, "vrs_enabled", "on");
        File.WriteAllText(info.SettingsPath, setText, new UTF8Encoding(false));

        // 3. Inject LARP_COPY_SLAB_BUDGET + LARP_COPY_SLAB_BINS into bin\launch.ps1 (if not present)
        var launchText = File.ReadAllText(info.LaunchScriptPath);
        if (!launchText.Contains("LARP_COPY_SLAB_BUDGET", StringComparison.OrdinalIgnoreCase))
        {
            var anchor = "$env:LARP_DSTORAGE_STORE_ZLIB = '0'";
            var idx = launchText.IndexOf(anchor, StringComparison.OrdinalIgnoreCase);
            if (idx >= 0)
            {
                var lineEnd = launchText.IndexOf('\n', idx);
                if (lineEnd < 0) lineEnd = launchText.Length;
                else lineEnd++;
                var inject = "    # LumeStation VRAM Optimizer: ativa controle de orcamento e agrupamento de copy-slabs na VRAM\r\n" +
                             "    if (-not (Test-Path -LiteralPath (Join-Path $bin 'sem-lume-vram.txt'))) { $env:LARP_COPY_SLAB_BUDGET = '1'; $env:LARP_COPY_SLAB_BINS = '1' }\r\n";
                launchText = launchText.Insert(lineEnd, inject);
                File.WriteAllText(info.LaunchScriptPath, launchText, new UTF8Encoding(false));
            }
        }

        // Write 1-click restore batch
        var restoreCmd = Path.Combine(info.RootDir, "restaurar-backup-lume.cmd");
        if (!File.Exists(restoreCmd))
        {
            var relSettings = Path.GetRelativePath(info.RootDir, info.SettingsPath);
            var cmd = $"@echo off\r\ntitle Restaurar Backup Original (LumeStation)\r\ncopy /Y \"%~dp0backup-lume-antes\\options.ini\" \"%~dp0options.ini\" >nul\r\ncopy /Y \"%~dp0backup-lume-antes\\settings.ini\" \"%~dp0{relSettings}\" >nul\r\ncopy /Y \"%~dp0backup-lume-antes\\launch.ps1\" \"%~dp0bin\\launch.ps1\" >nul\r\necho Backup restaurado com sucesso!\r\npause\r\n";
            File.WriteAllText(restoreCmd, cmd, new UTF8Encoding(false));
        }

        var updated = TryInspectRecompDir(info.RootDir, knownGpuName);
        var label = preset == "ultra_vram" ? "Ultra Leve (Máximo FPS / Menor VRAM)" : "Qualidade Equilibrada (Menos VRAM + Mais FPS)";
        return (true, $"Perfil {label} aplicado em {info.Name}! (Upscaler {upscaler.ToUpperInvariant()} {upMode}, Stream Budget {budgetMb} MB, VRS ON, Copy-Slab Budget ON)", updated);
    }

    public (bool Ok, string Message, RecompTargetDto? Updated) RestoreRecompBackup(string rootDir, string? knownGpuName = null)
    {
        var info = TryInspectRecompDir(rootDir, knownGpuName);
        if (info == null)
            return (false, "Pasta de Recomp não encontrada.", null);

        var bakDir = Path.Combine(info.RootDir, "backup-lume-antes");
        if (!File.Exists(Path.Combine(bakDir, "settings.ini")) || !File.Exists(Path.Combine(bakDir, "options.ini")))
            return (false, "Nenhum backup original encontrado em backup-lume-antes\\.", info);

        File.Copy(Path.Combine(bakDir, "options.ini"), info.OptionsPath, overwrite: true);
        File.Copy(Path.Combine(bakDir, "settings.ini"), info.SettingsPath, overwrite: true);
        if (File.Exists(Path.Combine(bakDir, "launch.ps1")))
            File.Copy(Path.Combine(bakDir, "launch.ps1"), info.LaunchScriptPath, overwrite: true);

        var updated = TryInspectRecompDir(info.RootDir, knownGpuName);
        return (true, $"Configurações originais de {info.Name} restauradas com sucesso!", updated);
    }

    private static string? ReadIniValue(string text, string key)
    {
        var m = Regex.Match(text, $@"(?m)^\s*{Regex.Escape(key)}\s*=\s*([^;#\r\n]+)");
        return m.Success ? m.Groups[1].Value.Trim() : null;
    }

    private static string ReplaceIniKey(string text, string key, string newValue)
    {
        var rx = new Regex($@"(?m)^(\s*{Regex.Escape(key)}\s*=\s*)([^;#\r\n]*)");
        if (rx.IsMatch(text))
            return rx.Replace(text, m => m.Groups[1].Value + newValue, 1);
        return text.TrimEnd() + $"\r\n{key} = {newValue}\r\n";
    }

    private static string StripAnsi(string s) => Regex.Replace(s, @"\x1B\[[0-9;]*[A-Za-z]", "");

    private static int EstimateVramGbFromName(string gpu)
    {
        if (string.IsNullOrWhiteSpace(gpu)) return 12;
        if (Regex.IsMatch(gpu, @"4090|5090|7900\s*XTX|3090", RegexOptions.IgnoreCase)) return 24;
        if (Regex.IsMatch(gpu, @"4080|5080|4070\s*Ti\s*SUPER|4060\s*Ti\s*16|7800\s*XT|7900\s*GRE|9070", RegexOptions.IgnoreCase)) return 16;
        if (Regex.IsMatch(gpu, @"4070|5070|3080\s*Ti|3060(?!\s*Ti)|6700\s*XT|6750\s*XT|7700\s*XT", RegexOptions.IgnoreCase)) return 12;
        if (Regex.IsMatch(gpu, @"4060|3070|3060\s*Ti|2080|2070|6600|7600", RegexOptions.IgnoreCase)) return 8;
        if (Regex.IsMatch(gpu, @"2060|1660|5600", RegexOptions.IgnoreCase)) return 6;
        return 8;
    }

    private static string FormatGb(long mb) => $"{mb / 1024.0:F1} GB";

    private static string FormatPagingEntry(string raw)
    {
        var parts = raw.Split(' ', StringSplitOptions.RemoveEmptyEntries);
        if (parts.Length >= 3 && int.TryParse(parts[1], out var min) && int.TryParse(parts[2], out var max))
        {
            if (min == 0 && max == 0) return $"{parts[0]} (Auto)";
            return $"{parts[0]} ({min / 1024.0:F0}–{max / 1024.0:F0} GB)";
        }
        return raw;
    }
}
