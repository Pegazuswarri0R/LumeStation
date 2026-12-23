using System.Diagnostics;
using System.Text.Json;
using System.Text.RegularExpressions;

namespace LumeConsole.Services;

public sealed class EmulatorConfigEntry
{
    public string Id { get; set; } = "";
    public string Name { get; set; } = "";
    public string ConsoleName { get; set; } = "";
    public string ShortTag { get; set; } = "";
    public string? ExePath { get; set; }
    public string? RomsDir { get; set; }
    public string LaunchArgs { get; set; } = "\"{rom}\"";
    public string[] Extensions { get; set; } = [];
    public string AccentHue { get; set; } = "#38bdf8";
    public string? InstalledVersion { get; set; }
    public bool CanAutoInstall { get; set; } = true;
    public string? OfficialUrl { get; set; }
    public int RomCount { get; set; }
    public bool Installed => !string.IsNullOrWhiteSpace(ExePath) && File.Exists(ExePath);
}

/// <summary>
/// Detects classic console emulators (PCSX2, RPCS3, Dolphin, Xenia, PPSSPP, DuckStation, Ryujinx, RetroArch),
/// manages ROM/ISO folders, scans games into the LUME library, and launches ROMs directly in fullscreen.
/// </summary>
public sealed class EmulatorService
{
    private static readonly JsonSerializerOptions JsonOpts = new()
    {
        WriteIndented = true,
        PropertyNamingPolicy = JsonNamingPolicy.CamelCase,
        PropertyNameCaseInsensitive = true
    };

    private readonly SettingsStore _store;
    private List<EmulatorConfigEntry> _emus = new();

    public EmulatorService(SettingsStore store)
    {
        _store = store;
        LoadOrInit();
    }

    public List<EmulatorConfigEntry> GetAll()
    {
        foreach (var e in _emus)
            e.RomCount = CountRoms(e);
        return _emus;
    }

    public bool SetEmulatorExe(string id, string exePath, string? installedVersion = null)
    {
        var e = _emus.FirstOrDefault(x => x.Id.Equals(id, StringComparison.OrdinalIgnoreCase));
        if (e == null || !File.Exists(exePath)) return false;
        e.ExePath = exePath;
        if (!string.IsNullOrWhiteSpace(installedVersion))
            e.InstalledVersion = installedVersion;
        Save();
        return true;
    }

    public bool SetRomsDir(string id, string romsDir)
    {
        var e = _emus.FirstOrDefault(x => x.Id.Equals(id, StringComparison.OrdinalIgnoreCase));
        if (e == null || !Directory.Exists(romsDir)) return false;
        e.RomsDir = romsDir;
        Save();
        return true;
    }

    public List<GameItem> ScanRomGames()
    {
        var list = new List<GameItem>();
        foreach (var emu in _emus)
        {
            if (string.IsNullOrWhiteSpace(emu.RomsDir) || !Directory.Exists(emu.RomsDir)) continue;
            var exts = new HashSet<string>(emu.Extensions, StringComparer.OrdinalIgnoreCase);

            IEnumerable<string> files;
            try
            {
                files = Directory.EnumerateFiles(emu.RomsDir, "*.*", SearchOption.AllDirectories)
                    .Where(f => exts.Contains(Path.GetExtension(f)));
            }
            catch { continue; }

            var seenNames = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
            foreach (var romPath in files)
            {
                try
                {
                    var cleanName = CleanRomTitle(Path.GetFileNameWithoutExtension(romPath));
                    if (string.IsNullOrWhiteSpace(cleanName) || !seenNames.Add(cleanName)) continue;

                    long size = 0;
                    try { size = new FileInfo(romPath).Length; } catch { }
                    var slug = Regex.Replace(cleanName, @"[^a-zA-Z0-9_-]", "-").ToLowerInvariant();
                    if (slug.Length > 48) slug = slug[..48];

                    list.Add(new GameItem
                    {
                        Id = $"emu:{emu.Id}:{slug}",
                        Name = cleanName,
                        Platform = "emulator",
                        PlatformLabel = emu.ShortTag,
                        AppId = emu.Id,
                        ExePath = romPath,
                        InstallDir = Path.GetDirectoryName(romPath),
                        SizeBytes = size,
                        Installed = true,
                        AccentHue = emu.AccentHue
                    });
                }
                catch { }
            }
        }
        return list;
    }

    public (bool Ok, string Message) LaunchRom(string emuId, string romPath, string gameName, string? extraArgs = null)
    {
        var emu = _emus.FirstOrDefault(x => x.Id.Equals(emuId, StringComparison.OrdinalIgnoreCase));
        if (emu == null) return (false, "Emulador não encontrado.");
        if (!emu.Installed || string.IsNullOrWhiteSpace(emu.ExePath))
            return (false, $"Configure ou instale primeiro o {emu.Name} na aba Consoles.");
        if (!File.Exists(romPath))
            return (false, "Arquivo de ROM/ISO não encontrado no disco.");

        try
        {
            var args = emu.LaunchArgs.Replace("{rom}", romPath);
            if (!string.IsNullOrWhiteSpace(extraArgs))
                args = $"{extraArgs.Trim()} {args}";
            Process.Start(new ProcessStartInfo
            {
                FileName = emu.ExePath,
                Arguments = args,
                WorkingDirectory = Path.GetDirectoryName(emu.ExePath) ?? "",
                UseShellExecute = true
            });
            return (true, $"Abrindo {gameName} no {emu.Name}...");
        }
        catch (Exception ex)
        {
            return (false, $"Erro ao abrir {emu.Name}: {ex.Message}");
        }
    }

    public void OpenEmulatorApp(string id)
    {
        var emu = _emus.FirstOrDefault(x => x.Id.Equals(id, StringComparison.OrdinalIgnoreCase));
        if (emu?.ExePath != null && File.Exists(emu.ExePath))
        {
            Process.Start(new ProcessStartInfo
            {
                FileName = emu.ExePath,
                WorkingDirectory = Path.GetDirectoryName(emu.ExePath) ?? "",
                UseShellExecute = true
            });
        }
    }

    private int CountRoms(EmulatorConfigEntry emu)
    {
        if (string.IsNullOrWhiteSpace(emu.RomsDir) || !Directory.Exists(emu.RomsDir)) return 0;
        var exts = new HashSet<string>(emu.Extensions, StringComparer.OrdinalIgnoreCase);
        try
        {
            return Directory.EnumerateFiles(emu.RomsDir, "*.*", SearchOption.AllDirectories)
                .Count(f => exts.Contains(Path.GetExtension(f)));
        }
        catch { return 0; }
    }

    private void LoadOrInit()
    {
        var defaults = CreateDefaults();
        try
        {
            if (File.Exists(_store.EmulatorsConfigPath))
            {
                var saved = JsonSerializer.Deserialize<List<EmulatorConfigEntry>>(File.ReadAllText(_store.EmulatorsConfigPath), JsonOpts);
                if (saved != null && saved.Count > 0)
                {
                    foreach (var d in defaults)
                    {
                        var hit = saved.FirstOrDefault(s => s.Id.Equals(d.Id, StringComparison.OrdinalIgnoreCase));
                        if (hit != null)
                        {
                            d.ExePath = hit.ExePath;
                            d.RomsDir = hit.RomsDir;
                            d.InstalledVersion = hit.InstalledVersion;
                        }
                    }
                }
            }
        }
        catch { }

        // Auto-detect missing emulator executables in common locations (including LumeStation Data\emulators)
        foreach (var emu in defaults)
        {
            emu.OfficialUrl = EmulatorInstallerService.GetOfficialUrl(emu.Id);
            if (!emu.Installed)
                emu.ExePath = AutoDetectExe(emu.Id, _store.DataDir);
        }

        _emus = defaults;
        Save();
    }

    private static List<EmulatorConfigEntry> CreateDefaults() =>
    [
        new() { Id = "pcsx2", Name = "PCSX2", ConsoleName = "PlayStation 2", ShortTag = "PS2", LaunchArgs = "-batch -fullscreen \"{rom}\"", Extensions = [".iso", ".chd", ".gz", ".cso", ".bin"], AccentHue = "#3b82f6", CanAutoInstall = true },
        new() { Id = "duckstation", Name = "DuckStation", ConsoleName = "PlayStation 1", ShortTag = "PS1", LaunchArgs = "-batch -fullscreen \"{rom}\"", Extensions = [".chd", ".cue", ".bin", ".iso", ".pbp"], AccentHue = "#64748b", CanAutoInstall = true },
        new() { Id = "rpcs3", Name = "RPCS3", ConsoleName = "PlayStation 3", ShortTag = "PS3", LaunchArgs = "--no-gui \"{rom}\"", Extensions = [".bin", ".iso"], AccentHue = "#6366f1", CanAutoInstall = true },
        new() { Id = "ppsspp", Name = "PPSSPP", ConsoleName = "PlayStation Portable", ShortTag = "PSP", LaunchArgs = "--fullscreen \"{rom}\"", Extensions = [".iso", ".cso", ".chd", ".pbp"], AccentHue = "#0ea5e9", CanAutoInstall = true },
        new() { Id = "vita3k", Name = "Vita3K", ConsoleName = "PlayStation Vita", ShortTag = "PS Vita", LaunchArgs = "--fullscreen \"{rom}\"", Extensions = [".vpk", ".zip"], AccentHue = "#2563eb", CanAutoInstall = true },
        new() { Id = "dolphin", Name = "Dolphin", ConsoleName = "GameCube / Wii", ShortTag = "GC / Wii", LaunchArgs = "-b -e \"{rom}\"", Extensions = [".rvz", ".iso", ".wbfs", ".gcm", ".ciso"], AccentHue = "#06b6d4", CanAutoInstall = true },
        new() { Id = "cemu", Name = "Cemu", ConsoleName = "Nintendo Wii U", ShortTag = "Wii U", LaunchArgs = "-f -g \"{rom}\"", Extensions = [".wua", ".wud", ".wux", ".rpx"], AccentHue = "#0284c7", CanAutoInstall = true },
        new() { Id = "azahar", Name = "Azahar", ConsoleName = "Nintendo 3DS", ShortTag = "3DS", LaunchArgs = "-f \"{rom}\"", Extensions = [".cci", ".3ds", ".cxi", ".cia"], AccentHue = "#f97316", CanAutoInstall = true },
        new() { Id = "melonds", Name = "melonDS", ConsoleName = "Nintendo DS", ShortTag = "NDS", LaunchArgs = "-f \"{rom}\"", Extensions = [".nds", ".dsi", ".zip"], AccentHue = "#14b8a6", CanAutoInstall = true },
        new() { Id = "xenia", Name = "Xenia Canary", ConsoleName = "Xbox 360", ShortTag = "Xbox 360", LaunchArgs = "--fullscreen \"{rom}\"", Extensions = [".iso", ".xex", ".zar"], AccentHue = "#10b981", CanAutoInstall = true },
        new() { Id = "xemu", Name = "xemu", ConsoleName = "Xbox Original", ShortTag = "Xbox", LaunchArgs = "-full-screen -dvd_path \"{rom}\"", Extensions = [".xiso", ".iso"], AccentHue = "#22c55e", CanAutoInstall = true },
        new() { Id = "switch", Name = "Ryujinx / Switch", ConsoleName = "Nintendo Switch", ShortTag = "Switch", LaunchArgs = "-f \"{rom}\"", Extensions = [".nsp", ".xci", ".nca"], AccentHue = "#ef4444", CanAutoInstall = false },
        new() { Id = "retroarch", Name = "RetroArch", ConsoleName = "Multi-Console Retro", ShortTag = "Retro", LaunchArgs = "-f \"{rom}\"", Extensions = [".z64", ".n64", ".sfc", ".smc", ".gba", ".nds", ".md", ".nes", ".zip"], AccentHue = "#a855f7", CanAutoInstall = true }
    ];

    private static string? AutoDetectExe(string id, string? dataDir = null)
    {
        var local = Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData);
        var pf = Environment.GetFolderPath(Environment.SpecialFolder.ProgramFiles);
        var user = Environment.GetFolderPath(Environment.SpecialFolder.UserProfile);

        // First check LumeStation managed emulators directory (Data\emulators\<id>)
        if (!string.IsNullOrWhiteSpace(dataDir))
        {
            var managedDir = Path.Combine(dataDir, "emulators", id);
            if (Directory.Exists(managedDir))
            {
                try
                {
                    var hit = Directory.EnumerateFiles(managedDir, "*.exe", SearchOption.AllDirectories)
                        .FirstOrDefault(f =>
                        {
                            var n = Path.GetFileName(f).ToLowerInvariant();
                            return !n.Contains("unins") && !n.Contains("updater") && !n.Contains("crash");
                        });
                    if (hit != null) return hit;
                }
                catch { }
            }
        }

        string[] candidates = id switch
        {
            "pcsx2" => [Path.Combine(local, "Programs", "PCSX2", "pcsx2-qt.exe"), @"C:\PCSX2\pcsx2-qt.exe", @"C:\Emulators\PCSX2\pcsx2-qt.exe", Path.Combine(pf, "PCSX2", "pcsx2-qt.exe")],
            "duckstation" => [Path.Combine(local, "Programs", "DuckStation", "duckstation-qt-x64-ReleaseLTCG.exe"), @"C:\Emulators\DuckStation\duckstation-qt-x64-ReleaseLTCG.exe"],
            "rpcs3" => [@"C:\RPCS3\rpcs3.exe", @"C:\Emulators\RPCS3\rpcs3.exe", Path.Combine(user, "Games", "RPCS3", "rpcs3.exe")],
            "ppsspp" => [Path.Combine(pf, "PPSSPP", "PPSSPPWindows64.exe"), @"C:\PPSSPP\PPSSPPWindows64.exe", @"C:\Emulators\PPSSPP\PPSSPPWindows64.exe"],
            "vita3k" => [@"C:\Vita3K\Vita3K.exe", @"C:\Emulators\Vita3K\Vita3K.exe", Path.Combine(local, "Vita3K", "Vita3K.exe")],
            "dolphin" => [Path.Combine(pf, "Dolphin-x64", "Dolphin.exe"), @"C:\Dolphin\Dolphin.exe", @"C:\Emulators\Dolphin\Dolphin.exe"],
            "cemu" => [@"C:\Cemu\Cemu.exe", @"C:\Emulators\Cemu\Cemu.exe", Path.Combine(local, "Cemu", "Cemu.exe")],
            "azahar" => [@"C:\Emulators\Azahar\azahar.exe", Path.Combine(local, "Azahar", "azahar.exe")],
            "melonds" => [@"C:\Emulators\melonDS\melonDS.exe", Path.Combine(local, "melonDS", "melonDS.exe")],
            "xenia" => [@"C:\Xenia\xenia_canary.exe", @"C:\Xenia\xenia.exe", @"C:\Emulators\Xenia\xenia_canary.exe"],
            "xemu" => [@"C:\Emulators\xemu\xemu.exe", Path.Combine(local, "xemu", "xemu.exe")],
            "switch" => [Path.Combine(local, "Ryujinx", "Ryujinx.exe"), @"C:\Emulators\Ryujinx\Ryujinx.exe"],
            "retroarch" => [@"C:\RetroArch-Win64\retroarch.exe", Path.Combine(pf, "RetroArch", "retroarch.exe"), Path.Combine(local, "RetroArch", "retroarch.exe")],
            _ => []
        };

        return candidates.FirstOrDefault(File.Exists);
    }

    private static string CleanRomTitle(string raw)
    {
        // Strip region/version tags like (USA), [Rev 1], (En,Fr,De)
        var clean = Regex.Replace(raw, @"\s*[\(\[][^\)\]]*[\)\]]", "");
        clean = Regex.Replace(clean, @"[_\.]+", " ");
        clean = Regex.Replace(clean, @"\s+", " ").Trim();
        return string.IsNullOrWhiteSpace(clean) ? raw : clean;
    }

    private void Save()
    {
        try
        {
            File.WriteAllText(_store.EmulatorsConfigPath, JsonSerializer.Serialize(_emus, JsonOpts));
        }
        catch { }
    }
}
