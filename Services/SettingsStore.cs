using System.Text.Json;

namespace LumeConsole.Services;

public sealed class CustomGameEntry
{
    public string Id { get; set; } = "";
    public string Name { get; set; } = "";
    public string ExePath { get; set; } = "";
    public string InstallDir { get; set; } = "";
    public string? CoverUrl { get; set; }
    public string? HeroUrl { get; set; }
    public string Platform { get; set; } = "custom"; // custom | recomp | gog | prime | ...
    public string? PlatformLabel { get; set; }
    public string? RecompId { get; set; }
    public string? OriginConsole { get; set; }
    public long AddedAt { get; set; }
}

public sealed class ArtOverrideEntry
{
    public string? CoverUrl { get; set; }
    public string? HeroUrl { get; set; }
    public long UpdatedAt { get; set; }
}

public sealed class LumePrefs
{
    public string Theme { get; set; } = "aurora";
    public string Skin { get; set; } = "ps5"; // ps5 | xmb | orbit | lume | bigpicture | shelf3d | xbox | switch | sidebar
    public bool OrbitDefaultApplied { get; set; } = false;
    public bool Ps5DefaultApplied { get; set; } = false;
    public bool OnboardingCompleted { get; set; } = false;
    public bool XmbAmbientAudio { get; set; } = true;
    public string Language { get; set; } = "pt-BR"; // pt-BR | en-US | es-ES
    public bool AutoSaveBackup { get; set; } = true;
    public bool BigPicture { get; set; } = false;
    public string CoverStyle { get; set; } = "poster";
    public bool Sounds { get; set; } = true;
    public bool Fullscreen { get; set; } = true;
    public bool BootBios { get; set; } = true;
    public bool DynamicCoverGlow { get; set; } = true;
    public bool Clock24h { get; set; } = true;
    public bool FpsOverlayEnabled { get; set; } = false;
    public string FpsOverlayStyle { get; set; } = "lume"; // lume | benchmarks | bar | classic | minimal
    public string FpsOverlayCorner { get; set; } = "tl"; // tl | tr | bl | br
    public double FpsOverlayScale { get; set; } = 1.0; // 0.60 .. 1.60
    public double FpsOverlayOpacity { get; set; } = 0.94; // 0.30 .. 1.00
    public bool NativeToastsEnabled { get; set; } = true;
    public bool AutoPerformanceMode { get; set; } = true;
    public bool AudioOverlayEnabled { get; set; } = true;
    public double AudioOverlayOpacity { get; set; } = 0.62;
    public bool AudioOverlayCompact { get; set; } = false;
    public bool AudioOverlayGhost { get; set; } = false;
    public int AudioOverlayX { get; set; } = -1;
    public int AudioOverlayY { get; set; } = -1;
    public bool? HandheldMode { get; set; } = null; // null = auto-detect Legion Go / ROG Ally / Steam Deck / Claw
    public string HandheldPowerProfile { get; set; } = "balanced"; // eco | balanced | turbo
    public bool ConsoleOsMode { get; set; } = false;
    public bool StartWithWindows { get; set; } = false;
    public bool ShellReplaceMode { get; set; } = false;
    public bool ShellBootChooser { get; set; } = true;
    public bool AutoGameModeOnBoot { get; set; } = false;
    public bool ReturnToLumeOnGameExit { get; set; } = true;
    public string Glyphs { get; set; } = "auto";
    public string SteamGridDbApiKey { get; set; } = "";
    public string RawgApiKey { get; set; } = "";
    public List<string> Favorites { get; set; } = new();
    public List<string> Recent { get; set; } = new();
    public Dictionary<string, int> PlayCounts { get; set; } = new();
    public Dictionary<string, long> LastPlayed { get; set; } = new();
}

public sealed class SettingsStore
{
    private static readonly JsonSerializerOptions JsonOpts = new()
    {
        WriteIndented = true,
        PropertyNamingPolicy = JsonNamingPolicy.CamelCase,
        PropertyNameCaseInsensitive = true
    };

    private readonly ProfileManager _profiles;

    public string DataDir { get; }
    public string CustomArtDir { get; }
    public string CustomGamesPath { get; }
    public string ArtOverridesPath { get; }
    public string TitleOverridesPath { get; }
    public string SysInfoCachePath { get; }
    public string ArtColorsCachePath { get; }
    public string RecompCatalogCachePath { get; }
    public string EmulatorsConfigPath { get; }
    public string ToolsDir { get; }

    // Per-profile isolated paths
    public string ActiveProfileDir => _profiles.GetProfileDir();
    public string PrefsPath => Path.Combine(ActiveProfileDir, "prefs.json");
    public string StoreAccountsPath => Path.Combine(ActiveProfileDir, "store-accounts.json");
    public string TrophiesCachePath => Path.Combine(ActiveProfileDir, "trophies-cache.json");
    public string IptvConfigPath => Path.Combine(ActiveProfileDir, "iptv-config.json");
    public string LocalAudioConfigPath => Path.Combine(ActiveProfileDir, "local-audio.json");
    public string BroadcastConfigPath => Path.Combine(ActiveProfileDir, "broadcast-config.json");
    public string HotkeysConfigPath => Path.Combine(ActiveProfileDir, "hotkeys.json");
    public string ProfileWebViewDir => Path.Combine(ActiveProfileDir, "WebView2-Session");

    public SettingsStore(ProfileManager profiles)
    {
        _profiles = profiles;
        DataDir = profiles.RootDataDir;
        CustomArtDir = Path.Combine(DataDir, "custom-art");
        Directory.CreateDirectory(DataDir);
        Directory.CreateDirectory(CustomArtDir);

        CustomGamesPath = Path.Combine(DataDir, "custom-games.json");
        ArtOverridesPath = Path.Combine(DataDir, "game-art-overrides.json");
        TitleOverridesPath = Path.Combine(DataDir, "game-title-overrides.json");
        SysInfoCachePath = Path.Combine(DataDir, "sysinfo.json");
        ArtColorsCachePath = Path.Combine(DataDir, "art-colors.json");
        RecompCatalogCachePath = Path.Combine(DataDir, "recomp-catalog.json");
        EmulatorsConfigPath = Path.Combine(DataDir, "emulators.json");
        ToolsDir = Path.Combine(DataDir, "tools");
        Directory.CreateDirectory(ToolsDir);
    }

    public LumePrefs LoadPrefs()
    {
        try
        {
            if (File.Exists(PrefsPath))
            {
                var json = File.ReadAllText(PrefsPath);
                var prefs = JsonSerializer.Deserialize<LumePrefs>(json, JsonOpts) ?? new LumePrefs();
                if (!prefs.Ps5DefaultApplied)
                {
                    prefs.Skin = "ps5";
                    prefs.OrbitDefaultApplied = true;
                    prefs.Ps5DefaultApplied = true;
                    SavePrefs(prefs);
                }
                return prefs;
            }
        }
        catch { }
        var fresh = new LumePrefs { Skin = "ps5", OrbitDefaultApplied = true, Ps5DefaultApplied = true };
        return fresh;
    }

    public void SavePrefs(LumePrefs prefs)
    {
        try
        {
            File.WriteAllText(PrefsPath, JsonSerializer.Serialize(prefs, JsonOpts));
        }
        catch { }
    }

    public List<CustomGameEntry> LoadCustomGames()
    {
        try
        {
            if (File.Exists(CustomGamesPath))
            {
                var json = File.ReadAllText(CustomGamesPath);
                return JsonSerializer.Deserialize<List<CustomGameEntry>>(json, JsonOpts) ?? new();
            }
        }
        catch { }
        return new();
    }

    public void SaveCustomGames(List<CustomGameEntry> games)
    {
        try
        {
            File.WriteAllText(CustomGamesPath, JsonSerializer.Serialize(games, JsonOpts));
        }
        catch { }
    }

    public Dictionary<string, ArtOverrideEntry> LoadArtOverrides()
    {
        try
        {
            if (File.Exists(ArtOverridesPath))
            {
                var json = File.ReadAllText(ArtOverridesPath);
                return JsonSerializer.Deserialize<Dictionary<string, ArtOverrideEntry>>(json, JsonOpts)
                    ?? new(StringComparer.OrdinalIgnoreCase);
            }
        }
        catch { }
        return new(StringComparer.OrdinalIgnoreCase);
    }

    public void SaveArtOverrides(Dictionary<string, ArtOverrideEntry> map)
    {
        try
        {
            File.WriteAllText(ArtOverridesPath, JsonSerializer.Serialize(map, JsonOpts));
        }
        catch { }
    }

    public Dictionary<string, string> LoadTitleOverrides()
    {
        try
        {
            if (File.Exists(TitleOverridesPath))
            {
                var json = File.ReadAllText(TitleOverridesPath);
                return JsonSerializer.Deserialize<Dictionary<string, string>>(json, JsonOpts)
                    ?? new(StringComparer.OrdinalIgnoreCase);
            }
        }
        catch { }
        return new(StringComparer.OrdinalIgnoreCase);
    }

    public void SaveTitleOverrides(Dictionary<string, string> map)
    {
        try
        {
            File.WriteAllText(TitleOverridesPath, JsonSerializer.Serialize(map, JsonOpts));
        }
        catch { }
    }
}
