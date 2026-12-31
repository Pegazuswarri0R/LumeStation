using System.Diagnostics;
using System.Runtime.InteropServices;
using System.Text;
using System.Text.Json;
using System.Text.RegularExpressions;
using System.Xml.Linq;
using Microsoft.Win32;

namespace LumeConsole.Services;

public sealed class GameItem
{
    public string Id { get; set; } = "";
    public string Name { get; set; } = "";
    public string Platform { get; set; } = "pc"; // steam | xbox | epic | gog | prime | ea | recomp | custom
    public string PlatformLabel { get; set; } = "PC";
    public string? AppId { get; set; }
    public string? LaunchUri { get; set; }
    public string? InstallUri { get; set; }
    public string? ExePath { get; set; }
    public string? InstallDir { get; set; }
    public long SizeBytes { get; set; }
    public int PlaytimeMinutes { get; set; }
    public bool Installed { get; set; } = true;
    public string? CoverUrl { get; set; }
    public string? HeroUrl { get; set; }
    public string? HeaderUrl { get; set; }
    public bool IsCustom { get; set; }
    public string? RecompId { get; set; }
    public long AcquiredAt { get; set; }
    public string AccentHue { get; set; } = "#7c5cff";
}

public sealed class RunningGameInfo
{
    public bool Running { get; set; }
    public string? GameId { get; set; }
    public string? Name { get; set; }
    public string? Platform { get; set; }
    public int? Pid { get; set; }
}

public sealed class LibraryScanner
{
    private readonly SettingsStore _store;
    private readonly Dictionary<string, int> _launchedPids = new();
    private List<GameItem> _lastCatalog = new();
    private string? _lastLaunchedGameId;
    private DateTimeOffset _lastLaunchedAt = DateTimeOffset.MinValue;

    private const uint PROCESS_QUERY_LIMITED_INFORMATION = 0x1000;
    private const uint WM_DEVICECHANGE = 0x0219;
    private const int DBT_DEVNODES_CHANGED = 0x0007;

    [DllImport("user32.dll", SetLastError = true)]
    private static extern bool PostMessage(IntPtr hWnd, uint msg, IntPtr wParam, IntPtr lParam);
    private const int SW_RESTORE = 9;

    [DllImport("kernel32.dll", SetLastError = true)]
    private static extern IntPtr OpenProcess(uint dwDesiredAccess, bool bInheritHandle, int dwProcessId);

    [DllImport("kernel32.dll", SetLastError = true)]
    private static extern bool CloseHandle(IntPtr hObject);

    [ComImport, Guid("2e941141-7f97-4756-ba1d-9decde894a3d"), InterfaceType(ComInterfaceType.InterfaceIsIUnknown)]
    private interface IApplicationActivationManager
    {
        IntPtr ActivateApplication([In] string appUserModelId, [In] string? arguments, [In] uint options, [Out] out uint processId);
    }

    private static bool TryActivateUwpAppCom(string appUserModelId, out int pid)
    {
        pid = 0;
        try
        {
            var t = Type.GetTypeFromCLSID(new Guid("45BA127D-10A8-46EA-8AB7-56EA9078943C"));
            if (t == null) return false;
            var mgr = Activator.CreateInstance(t) as IApplicationActivationManager;
            if (mgr == null) return false;
            try
            {
                mgr.ActivateApplication(appUserModelId, null, 0, out uint rawPid);
                pid = (int)rawPid;
                return true;
            }
            finally
            {
                Marshal.ReleaseComObject(mgr);
            }
        }
        catch
        {
            return false;
        }
    }

    [DllImport("kernel32.dll", CharSet = CharSet.Unicode, SetLastError = true)]
    private static extern bool QueryFullProcessImageName(IntPtr hProcess, int dwFlags, StringBuilder lpExeName, ref int lpdwSize);

    [DllImport("user32.dll")]
    private static extern bool SetForegroundWindow(IntPtr hWnd);

    [DllImport("user32.dll")]
    private static extern bool ShowWindow(IntPtr hWnd, int nCmdShow);

    [DllImport("user32.dll")]
    private static extern bool IsIconic(IntPtr hWnd);

    private static readonly HashSet<string> IgnoredLauncherProcesses = new(StringComparer.OrdinalIgnoreCase)
    {
        "LumeStation", "steam", "steamwebhelper", "steamservice", "GameOverlayUI",
        "EpicGamesLauncher", "EpicWebHelper", "EOSOverlayRenderer-Win64-Shipping",
        "GalaxyClient", "GalaxyClientService", "EADesktop", "EABackgroundService", "EALocalHostSvc",
        "XboxPcApp", "XboxApp", "GamingServices", "GamingServicesNet", "AmazonGames", "AmazonGamesServices",
        "explorer", "svchost", "ffmpeg", "obs64", "obs32", "apollo", "sunshine", "parsecd",
        "UnityCrashHandler64", "UnityCrashHandler32", "CrashReportClient", "UnrealCEFSubProcess",
        "BEService", "EasyAntiCheat_EOS", "vgc", "RTSS", "MSIAfterburner"
    };

    private static readonly HashSet<string> KnownEmulatorProcesses = new(StringComparer.OrdinalIgnoreCase)
    {
        "retroarch", "pcsx2-qt", "pcsx2", "dolphin", "rpcs3", "ryujinx", "yuzu", "suyu",
        "cemu", "PPSSPPWindows64", "PPSSPPWindows", "duckstation-qt-x64-ReleaseLTCG", "duckstation",
        "xenia_canary", "xenia", "azahar", "citra-qt", "melonDS", "flycast", "Mesen", "mGBA",
        "snes9x-x64", "snes9x", "Project64", "simple64-gui", "ares", "VisualBoyAdvance-M"
    };
    private string? _steamCacheDir;
    private string? _steamPath;
    private List<string>? _hostWindowsRoots;

    public string? SteamLibraryCacheDir => _steamCacheDir;
    public IReadOnlyList<GameItem> LastCatalog => _lastCatalog;

    /// <summary>
    /// Detects other Windows installations on fixed drives (e.g., the host Windows C:\ partition
    /// appearing as F:\ or G:\ when booted inside LumeStation OS VHDX) so games, Steam/Epic/GOG
    /// manifests and custom paths installed on the host OS are discovered automatically.
    /// </summary>
    private List<string> GetHostWindowsRoots()
    {
        if (_hostWindowsRoots != null) return _hostWindowsRoots;
        var list = new List<string>();
        try
        {
            var curRoot = Path.GetPathRoot(Environment.SystemDirectory) ?? @"C:\";
            foreach (var drv in DriveInfo.GetDrives())
            {
                try
                {
                    if (!drv.IsReady || drv.DriveType != DriveType.Fixed) continue;
                    var root = drv.RootDirectory.FullName;
                    if (root.Equals(curRoot, StringComparison.OrdinalIgnoreCase)) continue;
                    if (Directory.Exists(Path.Combine(root, "Windows", "System32")))
                        list.Add(root);
                }
                catch { }
            }
        }
        catch { }
        _hostWindowsRoots = list;
        return list;
    }

    /// <summary>
    /// If a saved path points to C:\... and doesn't exist on the current OS drive (e.g., inside
    /// LumeStation OS VHDX where C:\ is the VHDX), tries remapping it to the host Windows drive.
    /// </summary>
    private string? RemapHostCPath(string? path)
    {
        if (string.IsNullOrWhiteSpace(path)) return path;
        if (File.Exists(path) || Directory.Exists(path)) return path;
        if (path.Length >= 3 && (path[0] == 'C' || path[0] == 'c') && path[1] == ':' && (path[2] == '\\' || path[2] == '/'))
        {
            var rel = path[3..].Replace('/', '\\');
            foreach (var hostRoot in GetHostWindowsRoots())
            {
                var candidate = Path.Combine(hostRoot, rel);
                if (File.Exists(candidate) || Directory.Exists(candidate))
                    return candidate;
            }
        }
        return path;
    }

    private static bool IsUrlProtocolRegistered(string scheme)
    {
        try
        {
            using var k = Registry.ClassesRoot.OpenSubKey($@"{scheme}\shell\open\command");
            var val = k?.GetValue(null) as string;
            return !string.IsNullOrWhiteSpace(val);
        }
        catch { return false; }
    }

    public LibraryScanner(SettingsStore store)
    {
        _store = store;
    }

    public List<GameItem> ScanAll(StoreAccountsService? accounts = null, EmulatorService? emulators = null)
    {
        var items = new List<GameItem>();
        var byId = new Dictionary<string, GameItem>(StringComparer.OrdinalIgnoreCase);

        void AddRangeUnique(IEnumerable<GameItem> source)
        {
            foreach (var g in source)
            {
                if (byId.TryAdd(g.Id, g))
                    items.Add(g);
            }
        }

        AddRangeUnique(ScanSteam());
        AddRangeUnique(ScanXboxPc());
        AddRangeUnique(ScanEpic());
        AddRangeUnique(ScanGog());
        AddRangeUnique(ScanPrimeAndLuna());
        AddRangeUnique(ScanEaApp());
        AddRangeUnique(ScanCustomAndRecomps());
        AddRangeUnique(ScanHostBridgeGames());
        if (emulators != null) AddRangeUnique(emulators.ScanRomGames());

        // Merge owned (not yet installed) games from connected store accounts
        if (accounts != null)
        {
            static string NormPlatTitle(string plat, string name) =>
                $"{(plat ?? "").Trim().ToLowerInvariant()}|{Regex.Replace((name ?? "").ToLowerInvariant(), @"[^a-z0-9]+", "")}";

            var byPlatTitle = new Dictionary<string, GameItem>(StringComparer.OrdinalIgnoreCase);
            foreach (var it in items)
            {
                var k = NormPlatTitle(it.Platform, it.Name);
                if (!byPlatTitle.ContainsKey(k)) byPlatTitle[k] = it;
            }

            foreach (var owned in accounts.GetAllOwnedGames())
            {
                var ptKey = NormPlatTitle(owned.Platform, owned.Name);
                if (byId.TryGetValue(owned.Id, out var existing) || byPlatTitle.TryGetValue(ptKey, out existing))
                {
                    if (existing.PlaytimeMinutes == 0 && owned.PlaytimeMinutes > 0)
                        existing.PlaytimeMinutes = owned.PlaytimeMinutes;
                    if (owned.AcquiredAt > existing.AcquiredAt)
                        existing.AcquiredAt = owned.AcquiredAt;
                    if (string.IsNullOrWhiteSpace(existing.CoverUrl) && !string.IsNullOrWhiteSpace(owned.CoverUrl))
                        existing.CoverUrl = owned.CoverUrl;
                    if (string.IsNullOrWhiteSpace(existing.HeroUrl) && !string.IsNullOrWhiteSpace(owned.HeroUrl))
                        existing.HeroUrl = owned.HeroUrl;
                    if (string.IsNullOrWhiteSpace(existing.InstallUri) && !string.IsNullOrWhiteSpace(owned.InstallUri))
                        existing.InstallUri = owned.InstallUri;
                    if (string.IsNullOrWhiteSpace(existing.AppId) && !string.IsNullOrWhiteSpace(owned.AppId))
                        existing.AppId = owned.AppId;
                    continue;
                }

                var cloudItem = new GameItem
                {
                    Id = owned.Id,
                    Name = owned.Name,
                    Platform = owned.Platform,
                    PlatformLabel = owned.PlatformLabel,
                    AppId = owned.AppId,
                    InstallUri = owned.InstallUri,
                    CoverUrl = owned.CoverUrl,
                    HeroUrl = owned.HeroUrl,
                    PlaytimeMinutes = owned.PlaytimeMinutes,
                    AcquiredAt = owned.AcquiredAt,
                    Installed = false,
                    AccentHue = PickHue(owned.Name)
                };
                byId[cloudItem.Id] = cloudItem;
                byPlatTitle[ptKey] = cloudItem;
                items.Add(cloudItem);
            }
        }

        // Apply custom SteamGridDB / local art overrides & custom game title overrides (manual, recomps, emulators)
        var overrides = _store.LoadArtOverrides();
        var titleOverrides = _store.LoadTitleOverrides();
        // Populate AcquiredAt from local install folder / exe creation time for installed games missing a timestamp
        foreach (var item in items)
        {
            if (item.AcquiredAt <= 0 && item.Installed)
            {
                try
                {
                    if (!string.IsNullOrWhiteSpace(item.ExePath) && File.Exists(item.ExePath))
                        item.AcquiredAt = new DateTimeOffset(File.GetCreationTimeUtc(item.ExePath)).ToUnixTimeMilliseconds();
                    else if (!string.IsNullOrWhiteSpace(item.InstallDir) && Directory.Exists(item.InstallDir))
                        item.AcquiredAt = new DateTimeOffset(Directory.GetCreationTimeUtc(item.InstallDir)).ToUnixTimeMilliseconds();
                }
                catch { }
            }
            if (overrides.TryGetValue(item.Id, out var ov))
            {
                if (!string.IsNullOrWhiteSpace(ov.CoverUrl)) item.CoverUrl = ov.CoverUrl;
                if (!string.IsNullOrWhiteSpace(ov.HeroUrl)) item.HeroUrl = ov.HeroUrl;
            }
            if (titleOverrides.TryGetValue(item.Id, out var customName) && !string.IsNullOrWhiteSpace(customName))
            {
                item.Name = customName.Trim();
                item.AccentHue = PickHue(item.Name);
            }
        }

        items.Sort((a, b) =>
        {
            // Installed games come first within equal alphabetical ordering only when needed; keep alphabetical
            return string.Compare(a.Name, b.Name, StringComparison.OrdinalIgnoreCase);
        });
        _lastCatalog = items;
        return items;
    }

    // ─────────────────────────── STEAM ───────────────────────────
    private string? FindSteamPath()
    {
        try
        {
            using var key = Registry.CurrentUser.OpenSubKey(@"Software\Valve\Steam");
            var val = key?.GetValue("SteamPath") as string;
            if (!string.IsNullOrWhiteSpace(val))
            {
                var full = Path.GetFullPath(val.Replace('/', '\\'));
                if (Directory.Exists(full)) return full;
            }
        }
        catch { }

        string[] fallbacks = [@"C:\Program Files (x86)\Steam", @"C:\Program Files\Steam"];
        var local = fallbacks.FirstOrDefault(Directory.Exists);
        if (local != null) return local;

        // Cross-OS / Multi-Drive fallback (e.g., LumeStation OS VHDX finding Host Windows Steam on F:\ or D:\)
        try
        {
            foreach (var drv in DriveInfo.GetDrives())
            {
                if (!drv.IsReady || drv.DriveType != DriveType.Fixed) continue;
                var root = drv.RootDirectory.FullName;
                string[] candidates =
                [
                    Path.Combine(root, "Program Files (x86)", "Steam"),
                    Path.Combine(root, "Program Files", "Steam"),
                    Path.Combine(root, "Steam")
                ];
                foreach (var c in candidates)
                {
                    if (File.Exists(Path.Combine(c, "steam.exe")) || Directory.Exists(Path.Combine(c, "steamapps")))
                        return c;
                }
            }
        }
        catch { }

        return null;
    }

    private List<GameItem> ScanSteam()
    {
        var list = new List<GameItem>();
        var steamPath = FindSteamPath();
        _steamPath = steamPath;

        string? cacheDir = null;
        var libraries = new HashSet<string>(StringComparer.OrdinalIgnoreCase);

        if (!string.IsNullOrWhiteSpace(steamPath) && Directory.Exists(steamPath))
        {
            var cDir = Path.Combine(steamPath, "appcache", "librarycache");
            if (Directory.Exists(cDir))
            {
                cacheDir = cDir;
                _steamCacheDir = cDir;
            }

            var mainApps = Path.Combine(steamPath, "steamapps");
            if (Directory.Exists(mainApps)) libraries.Add(mainApps);

            var vdfPath = Path.Combine(steamPath, "steamapps", "libraryfolders.vdf");
            if (File.Exists(vdfPath))
            {
                try
                {
                    var vdf = File.ReadAllText(vdfPath);
                    foreach (Match m in Regex.Matches(vdf, @"""path""\s+""([^""]+)""", RegexOptions.IgnoreCase))
                    {
                        var libRoot = RemapHostCPath(m.Groups[1].Value.Replace(@"\\", @"\"));
                        if (string.IsNullOrWhiteSpace(libRoot)) continue;
                        var steamapps = Path.Combine(libRoot, "steamapps");
                        if (Directory.Exists(steamapps))
                            libraries.Add(steamapps);
                    }
                }
                catch { }
            }
        }

        // Also discover SteamLibrary folders directly on ALL fixed drives (works even without Steam installed on VHDX C:\)
        try
        {
            foreach (var drv in DriveInfo.GetDrives())
            {
                if (!drv.IsReady || drv.DriveType != DriveType.Fixed) continue;
                var root = drv.RootDirectory.FullName;
                string[] extraLibs =
                [
                    Path.Combine(root, "SteamLibrary", "steamapps"),
                    Path.Combine(root, "Games", "SteamLibrary", "steamapps"),
                    Path.Combine(root, "Steam", "steamapps"),
                    Path.Combine(root, "Program Files (x86)", "Steam", "steamapps")
                ];
                foreach (var lib in extraLibs)
                {
                    if (Directory.Exists(lib)) libraries.Add(lib);
                }
            }
        }
        catch { }

        if (libraries.Count == 0)
            return list;

        var skipAppIds = new HashSet<string> { "228980" };

        foreach (var lib in libraries)
        {
            if (!Directory.Exists(lib)) continue;
            string[] manifests;
            try { manifests = Directory.GetFiles(lib, "appmanifest_*.acf"); }
            catch { continue; }

            foreach (var acf in manifests)
            {
                try
                {
                    var text = File.ReadAllText(acf);
                    var appId = MatchVdfField(text, "appid");
                    var name = MatchVdfField(text, "name");
                    if (string.IsNullOrWhiteSpace(appId) || string.IsNullOrWhiteSpace(name)) continue;
                    if (skipAppIds.Contains(appId)) continue;
                    if (name.Contains("Proton", StringComparison.OrdinalIgnoreCase) ||
                        name.Contains("Steam Linux Runtime", StringComparison.OrdinalIgnoreCase) ||
                        name.Contains("Steamworks", StringComparison.OrdinalIgnoreCase))
                        continue;

                    var installDirName = MatchVdfField(text, "installdir") ?? "";
                    var installDir = string.IsNullOrWhiteSpace(installDirName)
                        ? null
                        : Path.Combine(lib, "common", installDirName);
                    long.TryParse(MatchVdfField(text, "SizeOnDisk"), out var sizeBytes);
                    long acqAt = 0;
                    if (long.TryParse(MatchVdfField(text, "LastUpdated"), out var lastUpdSec) && lastUpdSec > 0)
                        acqAt = lastUpdSec * 1000L;
                    else
                        try { acqAt = new DateTimeOffset(File.GetLastWriteTimeUtc(acf)).ToUnixTimeMilliseconds(); } catch { }

                    var (coverUrl, heroUrl, headerUrl) = ResolveSteamArt(appId, cacheDir);

                    list.Add(new GameItem
                    {
                        Id = $"steam:{appId}",
                        Name = name,
                        Platform = "steam",
                        PlatformLabel = "Steam",
                        AppId = appId,
                        LaunchUri = $"steam://rungameid/{appId}",
                        InstallDir = installDir,
                        SizeBytes = sizeBytes,
                        AcquiredAt = acqAt,
                        CoverUrl = coverUrl,
                        HeroUrl = heroUrl,
                        HeaderUrl = headerUrl,
                        AccentHue = PickHue(name)
                    });
                }
                catch { }
            }
        }

        return list;
    }

    private static (string? Cover, string? Hero, string? Header) ResolveSteamArt(string appId, string? cacheDir)
    {
        string? localCover = null;
        string? localHero = null;
        string? localHeader = null;

        if (!string.IsNullOrWhiteSpace(cacheDir) && Directory.Exists(cacheDir))
        {
            string? FindLocal(params string[] names)
            {
                foreach (var n in names)
                {
                    var direct = Path.Combine(cacheDir, $"{appId}_{n}");
                    if (File.Exists(direct)) return $"https://lume-steam.local/{Uri.EscapeDataString($"{appId}_{n}")}";

                    var nested = Path.Combine(cacheDir, appId, n);
                    if (File.Exists(nested)) return $"https://lume-steam.local/{appId}/{Uri.EscapeDataString(n)}";
                }
                return null;
            }

            localCover = FindLocal("library_600x900.jpg", "library_capsule.jpg", "header.jpg");
            localHero = FindLocal("library_hero.jpg", "page_bg_generated_v6b.jpg", "header.jpg");
            localHeader = FindLocal("header.jpg", "library_600x900.jpg");
        }

        var cdnCover = $"https://shared.fastly.steamstatic.com/store_item_assets/steam/apps/{appId}/library_600x900.jpg";
        var cdnHero = $"https://shared.fastly.steamstatic.com/store_item_assets/steam/apps/{appId}/library_hero.jpg";
        var cdnHeader = $"https://shared.fastly.steamstatic.com/store_item_assets/steam/apps/{appId}/header.jpg";

        return (localCover ?? cdnCover, localHero ?? cdnHero, localHeader ?? cdnHeader);
    }

    // ─────────────────────────── XBOX PC / GAME PASS ───────────────────────────
    private List<GameItem> ScanXboxPc()
    {
        var list = new List<GameItem>();
        var roots = new HashSet<string>(StringComparer.OrdinalIgnoreCase);

        foreach (var drive in DriveInfo.GetDrives())
        {
            try
            {
                if (!drive.IsReady || drive.DriveType != DriveType.Fixed) continue;
                var rootPath = drive.RootDirectory.FullName;

                var defaultXbox = Path.Combine(rootPath, "XboxGames");
                if (Directory.Exists(defaultXbox)) roots.Add(defaultXbox);

                var gamingRootFile = Path.Combine(rootPath, ".GamingRoot");
                if (File.Exists(gamingRootFile))
                {
                    var raw = File.ReadAllBytes(gamingRootFile);
                    // .GamingRoot stores a UTF-16LE relative path after the 8-byte RGBX header
                    if (raw.Length > 10)
                    {
                        var folder = Encoding.Unicode.GetString(raw, 8, raw.Length - 8).TrimEnd('\0', '\\', ' ');
                        if (!string.IsNullOrWhiteSpace(folder))
                        {
                            var candidate = Path.Combine(rootPath, folder);
                            if (Directory.Exists(candidate)) roots.Add(candidate);
                        }
                    }
                }
            }
            catch { }
        }

        // Map package full/family names from Appx registry if needed
        var appxFamilies = ReadXboxPackageFamilies();

        foreach (var root in roots)
        {
            string[] gameDirs;
            try { gameDirs = Directory.GetDirectories(root); }
            catch { continue; }

            foreach (var dir in gameDirs)
            {
                try
                {
                    var contentDir = Directory.Exists(Path.Combine(dir, "Content"))
                        ? Path.Combine(dir, "Content")
                        : dir;
                    var cfgPath = Path.Combine(contentDir, "MicrosoftGame.config");
                    if (!File.Exists(cfgPath)) continue;

                    var doc = XDocument.Load(cfgPath);
                    var identity = doc.Descendants("Identity").FirstOrDefault();
                    var pkgName = identity?.Attribute("Name")?.Value?.Trim();
                    var shellVisuals = doc.Descendants("ShellVisuals").FirstOrDefault();
                    var displayName = shellVisuals?.Attribute("DefaultDisplayName")?.Value?.Trim();

                    if (string.IsNullOrWhiteSpace(displayName) || displayName.StartsWith("ms-resource:", StringComparison.OrdinalIgnoreCase))
                        displayName = Path.GetFileName(dir);

                    var execEl = doc.Descendants("Executable").FirstOrDefault();
                    var execId = execEl?.Attribute("Id")?.Value?.Trim() ?? "Game";
                    var execRel = execEl?.Attribute("Name")?.Value?.Trim();
                    var exePath = !string.IsNullOrWhiteSpace(execRel)
                        ? Path.Combine(contentDir, execRel.Replace('/', '\\'))
                        : null;

                    string? launchUri = null;
                    if (!string.IsNullOrWhiteSpace(pkgName) && appxFamilies.TryGetValue(pkgName, out var pfn))
                    {
                        launchUri = $"shell:AppsFolder\\{pfn}!{execId}";
                    }
                    else if (exePath == null || !File.Exists(exePath))
                    {
                        exePath = FindMainExeInDir(contentDir);
                    }

                    // Extract cover/splash art into custom-art cache so WebView2 serves it fast via lume-art.local
                    string? coverUrl = null;
                    string? heroUrl = null;
                    var safeId = Regex.Replace(pkgName ?? Path.GetFileName(dir), @"[^a-zA-Z0-9_-]", "_");

                    var logoAttr = shellVisuals?.Attribute("Square480x480Logo")?.Value
                        ?? shellVisuals?.Attribute("StoreLogo")?.Value
                        ?? shellVisuals?.Attribute("Square150x150Logo")?.Value;
                    var splashAttr = shellVisuals?.Attribute("SplashScreenImage")?.Value;

                    if (!string.IsNullOrWhiteSpace(logoAttr))
                        coverUrl = CacheLocalImage(Path.Combine(contentDir, logoAttr.Replace('/', '\\')), $"xbox-{safeId}-cover");
                    if (!string.IsNullOrWhiteSpace(splashAttr))
                        heroUrl = CacheLocalImage(Path.Combine(contentDir, splashAttr.Replace('/', '\\')), $"xbox-{safeId}-hero");

                    list.Add(new GameItem
                    {
                        Id = $"xbox:{safeId.ToLowerInvariant()}",
                        Name = displayName,
                        Platform = "xbox",
                        PlatformLabel = "XBOX",
                        AppId = pkgName,
                        LaunchUri = launchUri,
                        ExePath = exePath,
                        InstallDir = dir,
                        CoverUrl = coverUrl ?? heroUrl,
                        HeroUrl = heroUrl ?? coverUrl,
                        AccentHue = "#10b981"
                    });
                }
                catch { }
            }
        }

        return list;
    }

    private static Dictionary<string, string> ReadXboxPackageFamilies()
    {
        var map = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);
        try
        {
            using var key = Registry.CurrentUser.OpenSubKey(@"Software\Classes\Local Settings\Software\Microsoft\Windows\CurrentVersion\AppModel\Repository\Families");
            if (key == null) return map;
            foreach (var pfn in key.GetSubKeyNames())
            {
                var idx = pfn.LastIndexOf('_');
                if (idx > 0)
                {
                    var name = pfn[..idx];
                    map[name] = pfn;
                }
            }
        }
        catch { }
        return map;
    }

    // ─────────────────────────── EPIC GAMES ───────────────────────────
    private List<GameItem> ScanEpic()
    {
        var list = new List<GameItem>();
        var seenApps = new HashSet<string>(StringComparer.OrdinalIgnoreCase);

        var candidateRoots = new List<string> { @"C:\" };
        candidateRoots.AddRange(GetHostWindowsRoots());

        // 1. Official Epic Manifests (*.item) across current C:\ and Host Windows drives
        foreach (var rootDrive in candidateRoots.Distinct(StringComparer.OrdinalIgnoreCase))
        {
            var manifestsDir = Path.Combine(rootDrive, "ProgramData", "Epic", "EpicGamesLauncher", "Data", "Manifests");
            if (!Directory.Exists(manifestsDir)) continue;

            foreach (var file in Directory.GetFiles(manifestsDir, "*.item"))
            {
                try
                {
                    using var doc = JsonDocument.Parse(File.ReadAllText(file));
                    var root = doc.RootElement;
                    var name = root.TryGetProperty("DisplayName", out var dn) ? dn.GetString() : null;
                    var appName = root.TryGetProperty("AppName", out var an) ? an.GetString() : null;
                    var catalogNs = root.TryGetProperty("CatalogNamespace", out var ns) ? ns.GetString() : null;
                    var catalogItem = root.TryGetProperty("CatalogItemId", out var ci) ? ci.GetString() : null;
                    var installDir = RemapHostCPath(root.TryGetProperty("InstallLocation", out var il) ? il.GetString() : null);
                    var launchExe = root.TryGetProperty("LaunchExecutable", out var le) ? le.GetString() : null;
                    long size = root.TryGetProperty("InstallSize", out var sz) && sz.TryGetInt64(out var s) ? s : 0;

                    if (string.IsNullOrWhiteSpace(name) || string.IsNullOrWhiteSpace(appName)) continue;
                    if (!string.IsNullOrWhiteSpace(installDir) && !Directory.Exists(installDir)) continue;
                    if (!seenApps.Add(appName)) continue;

                    var fullExe = !string.IsNullOrWhiteSpace(installDir) && !string.IsNullOrWhiteSpace(launchExe)
                        ? Path.Combine(installDir, launchExe)
                        : null;

                    var uri = !string.IsNullOrWhiteSpace(catalogNs) && !string.IsNullOrWhiteSpace(catalogItem)
                        ? $"com.epicgames.launcher://apps/{catalogNs}%3A{catalogItem}%3A{appName}?action=launch&silent=true"
                        : $"com.epicgames.launcher://apps/{appName}?action=launch&silent=true";

                    list.Add(new GameItem
                    {
                        Id = $"epic:{appName}",
                        Name = name,
                        Platform = "epic",
                        PlatformLabel = "Epic Games",
                        AppId = appName,
                        LaunchUri = uri,
                        ExePath = fullExe,
                        InstallDir = installDir,
                        SizeBytes = size,
                        AccentHue = PickHue(name)
                    });
                }
                catch { }
            }
        }

        // 2. Official Epic LauncherInstalled.dat across current C:\ and Host Windows drives
        foreach (var rootDrive in candidateRoots.Distinct(StringComparer.OrdinalIgnoreCase))
        {
            var launcherDat = Path.Combine(rootDrive, "ProgramData", "Epic", "UnrealEngineLauncher", "LauncherInstalled.dat");
            if (!File.Exists(launcherDat)) continue;
            try
            {
                using var doc = JsonDocument.Parse(File.ReadAllText(launcherDat));
                if (doc.RootElement.TryGetProperty("InstallationList", out var arr) && arr.ValueKind == JsonValueKind.Array)
                {
                    foreach (var el in arr.EnumerateArray())
                    {
                        var appName = el.TryGetProperty("AppName", out var an) ? an.GetString() : null;
                        var installDir = RemapHostCPath(el.TryGetProperty("InstallLocation", out var il) ? il.GetString() : null);
                        var ns = el.TryGetProperty("NamespaceId", out var nse) ? nse.GetString() : null;
                        var itemId = el.TryGetProperty("ItemId", out var ie) ? ie.GetString() : null;
                        if (string.IsNullOrWhiteSpace(appName) || string.IsNullOrWhiteSpace(installDir)) continue;
                        if (appName.StartsWith("UE_", StringComparison.OrdinalIgnoreCase)) continue; // skip Unreal Engine editors
                        if (!Directory.Exists(installDir) || !seenApps.Add(appName)) continue;

                        var folderName = Path.GetFileName(installDir.TrimEnd('\\', '/'));
                        if (string.IsNullOrWhiteSpace(folderName)) folderName = appName;
                        var exe = FindMainExeInDir(installDir);
                        var uri = !string.IsNullOrWhiteSpace(ns) && !string.IsNullOrWhiteSpace(itemId)
                            ? $"com.epicgames.launcher://apps/{ns}%3A{itemId}%3A{appName}?action=launch&silent=true"
                            : $"com.epicgames.launcher://apps/{appName}?action=launch&silent=true";

                        list.Add(new GameItem
                        {
                            Id = $"epic:{appName}",
                            Name = folderName,
                            Platform = "epic",
                            PlatformLabel = "Epic Games",
                            AppId = appName,
                            LaunchUri = uri,
                            ExePath = exe,
                            InstallDir = installDir,
                            AccentHue = PickHue(folderName)
                        });
                    }
                }
            }
            catch { }
        }

        // 3. Heroic Games Launcher / Legendary installed Epic games
        string[] heroicInstalledPaths =
        {
            Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.ApplicationData), "heroic", "legendaryConfig", "legendary", "installed.json"),
            Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.UserProfile), ".config", "legendary", "installed.json")
        };
        foreach (var hp in heroicInstalledPaths)
        {
            if (!File.Exists(hp)) continue;
            try
            {
                using var doc = JsonDocument.Parse(File.ReadAllText(hp));
                if (doc.RootElement.ValueKind != JsonValueKind.Object) continue;
                foreach (var prop in doc.RootElement.EnumerateObject())
                {
                    var el = prop.Value;
                    var appName = prop.Name;
                    var title = el.TryGetProperty("title", out var t) ? t.GetString() : null;
                    var installPath = el.TryGetProperty("install_path", out var ip) ? ip.GetString() : null;
                    var relExe = el.TryGetProperty("executable", out var ex) ? ex.GetString() : null;
                    if (string.IsNullOrWhiteSpace(title) || string.IsNullOrWhiteSpace(installPath) || !Directory.Exists(installPath)) continue;
                    if (!seenApps.Add(appName)) continue;

                    var fullExe = !string.IsNullOrWhiteSpace(relExe) ? Path.Combine(installPath, relExe) : FindMainExeInDir(installPath);
                    list.Add(new GameItem
                    {
                        Id = $"epic:{appName}",
                        Name = title.Trim(),
                        Platform = "epic",
                        PlatformLabel = "Epic Games",
                        AppId = appName,
                        LaunchUri = $"com.epicgames.launcher://apps/{appName}?action=launch&silent=true",
                        ExePath = fullExe,
                        InstallDir = installPath,
                        AccentHue = PickHue(title)
                    });
                }
            }
            catch { }
        }

        return list;
    }

    // ─────────────────────────── GOG GALAXY ───────────────────────────
    private List<GameItem> ScanGog()
    {
        var list = new List<GameItem>();
        var seenIds = new HashSet<string>(StringComparer.OrdinalIgnoreCase);

        void ReadGogRoot(RegistryKey hive, string subKeyPath)
        {
            try
            {
                using var root = hive.OpenSubKey(subKeyPath);
                if (root == null) return;
                foreach (var gameId in root.GetSubKeyNames())
                {
                    if (!seenIds.Add(gameId)) continue;
                    using var gk = root.OpenSubKey(gameId);
                    if (gk == null) continue;

                    var name = gk.GetValue("gameName") as string ?? gk.GetValue("GAMENAME") as string;
                    var path = gk.GetValue("path") as string ?? gk.GetValue("PATH") as string;
                    var exe = gk.GetValue("exe") as string ?? gk.GetValue("EXE") as string;
                    if (string.IsNullOrWhiteSpace(name)) continue;

                    if (string.IsNullOrWhiteSpace(exe) && !string.IsNullOrWhiteSpace(path) && Directory.Exists(path))
                        exe = FindMainExeInDir(path);

                    if (string.IsNullOrWhiteSpace(exe) || !File.Exists(exe))
                        continue;

                    list.Add(new GameItem
                    {
                        Id = $"gog:{gameId}",
                        Name = name.Trim(),
                        Platform = "gog",
                        PlatformLabel = "GOG Galaxy",
                        AppId = gameId,
                        ExePath = exe,
                        InstallDir = path ?? Path.GetDirectoryName(exe),
                        AccentHue = "#a855f7"
                    });
                }
            }
            catch { }
        }

        ReadGogRoot(Registry.LocalMachine, @"SOFTWARE\WOW6432Node\GOG.com\Games");
        ReadGogRoot(Registry.LocalMachine, @"SOFTWARE\GOG.com\Games");
        ReadGogRoot(Registry.CurrentUser, @"SOFTWARE\GOG.com\Games");

        // 2. Heroic GOG installed.json
        var heroicGog = Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.ApplicationData), "heroic", "gog_store", "installed.json");
        if (File.Exists(heroicGog))
        {
            try
            {
                using var doc = JsonDocument.Parse(File.ReadAllText(heroicGog));
                if (doc.RootElement.TryGetProperty("installed", out var arr) && arr.ValueKind == JsonValueKind.Array)
                {
                    foreach (var el in arr.EnumerateArray())
                    {
                        var appId = el.TryGetProperty("appName", out var a) ? a.GetString() : null;
                        var installPath = el.TryGetProperty("install_path", out var ip) ? ip.GetString() : null;
                        if (string.IsNullOrWhiteSpace(appId) || string.IsNullOrWhiteSpace(installPath) || !Directory.Exists(installPath)) continue;
                        if (!seenIds.Add(appId)) continue;
                        var title = Path.GetFileName(installPath.TrimEnd('\\', '/'));
                        var infoFile = Path.Combine(installPath, $"goggame-{appId}.info");
                        if (File.Exists(infoFile))
                        {
                            try
                            {
                                using var idoc = JsonDocument.Parse(File.ReadAllText(infoFile));
                                if (idoc.RootElement.TryGetProperty("name", out var nm) && !string.IsNullOrWhiteSpace(nm.GetString()))
                                    title = nm.GetString()!.Trim();
                            }
                            catch { }
                        }
                        var exe = FindMainExeInDir(installPath);
                        if (string.IsNullOrWhiteSpace(exe)) continue;
                        list.Add(new GameItem
                        {
                            Id = $"gog:{appId}",
                            Name = title,
                            Platform = "gog",
                            PlatformLabel = "GOG Galaxy",
                            AppId = appId,
                            ExePath = exe,
                            InstallDir = installPath,
                            AccentHue = "#a855f7"
                        });
                    }
                }
            }
            catch { }
        }

        // 3. Scan common GOG Games folders across all fixed drives for goggame-*.info (survives Windows reinstalls!)
        try
        {
            foreach (var drv in DriveInfo.GetDrives())
            {
                if (!drv.IsReady || drv.DriveType != DriveType.Fixed) continue;
                string[] roots =
                {
                    Path.Combine(drv.RootDirectory.FullName, "GOG Games"),
                    Path.Combine(drv.RootDirectory.FullName, "Games", "GOG"),
                    Path.Combine(drv.RootDirectory.FullName, "Program Files (x86)", "GOG Galaxy", "Games"),
                    Path.Combine(drv.RootDirectory.FullName, "Program Files", "GOG Galaxy", "Games")
                };
                foreach (var gogRoot in roots)
                {
                    if (!Directory.Exists(gogRoot)) continue;
                    foreach (var gameDir in Directory.GetDirectories(gogRoot))
                    {
                        try
                        {
                            var info = Directory.GetFiles(gameDir, "goggame-*.info").FirstOrDefault();
                            if (info == null) continue;
                            using var idoc = JsonDocument.Parse(File.ReadAllText(info));
                            var root = idoc.RootElement;
                            var gid = root.TryGetProperty("gameId", out var ge) ? ge.ToString() : null;
                            var name = root.TryGetProperty("name", out var ne) ? ne.GetString()?.Trim() : null;
                            if (string.IsNullOrWhiteSpace(gid) || string.IsNullOrWhiteSpace(name) || !seenIds.Add(gid)) continue;

                            string? exe = null;
                            if (root.TryGetProperty("playTasks", out var tasks) && tasks.ValueKind == JsonValueKind.Array)
                            {
                                foreach (var t in tasks.EnumerateArray())
                                {
                                    if (t.TryGetProperty("path", out var tp))
                                    {
                                        var cand = Path.Combine(gameDir, tp.GetString() ?? "");
                                        if (File.Exists(cand) && cand.EndsWith(".exe", StringComparison.OrdinalIgnoreCase))
                                        {
                                            exe = cand;
                                            if (t.TryGetProperty("isPrimary", out var ip) && ip.ValueKind == JsonValueKind.True) break;
                                        }
                                    }
                                }
                            }
                            exe ??= FindMainExeInDir(gameDir);
                            if (string.IsNullOrWhiteSpace(exe)) continue;

                            list.Add(new GameItem
                            {
                                Id = $"gog:{gid}",
                                Name = name,
                                Platform = "gog",
                                PlatformLabel = "GOG Galaxy",
                                AppId = gid,
                                ExePath = exe,
                                InstallDir = gameDir,
                                AccentHue = "#a855f7"
                            });
                        }
                        catch { }
                    }
                }
            }
        }
        catch { }

        return list;
    }

    // ─────────────────────────── PRIME GAMING / AMAZON LUNA ───────────────────────────
    private List<GameItem> ScanPrimeAndLuna()
    {
        var list = new List<GameItem>();
        var seenDirs = new HashSet<string>(StringComparer.OrdinalIgnoreCase);

        // 1. Uninstall registry entries for Amazon Games
        try
        {
            using var uninst = Registry.CurrentUser.OpenSubKey(@"Software\Microsoft\Windows\CurrentVersion\Uninstall");
            if (uninst != null)
            {
                foreach (var sub in uninst.GetSubKeyNames())
                {
                    using var k = uninst.OpenSubKey(sub);
                    if (k == null) continue;
                    var loc = k.GetValue("InstallLocation") as string;
                    var display = k.GetValue("DisplayName") as string;
                    var uninstStr = k.GetValue("UninstallString") as string ?? "";
                    bool isAmazon = sub.StartsWith("AmazonGames", StringComparison.OrdinalIgnoreCase)
                        || uninstStr.Contains("Amazon Games", StringComparison.OrdinalIgnoreCase)
                        || (loc?.Contains("Amazon Games", StringComparison.OrdinalIgnoreCase) ?? false);

                    if (!isAmazon || string.IsNullOrWhiteSpace(display) || string.IsNullOrWhiteSpace(loc)) continue;
                    if (display.Contains("Amazon Games", StringComparison.OrdinalIgnoreCase) && !Directory.Exists(Path.Combine(loc, "..", "Library")))
                        continue;
                    if (!Directory.Exists(loc) || !seenDirs.Add(loc)) continue;

                    var exe = FindMainExeInDir(loc);
                    if (exe == null) continue;

                    var slug = Regex.Replace(sub, @"[^a-zA-Z0-9_-]", "_").ToLowerInvariant();
                    list.Add(new GameItem
                    {
                        Id = $"prime:{slug}",
                        Name = display.Trim(),
                        Platform = "prime",
                        PlatformLabel = "Prime Gaming",
                        ExePath = exe,
                        InstallDir = loc,
                        AccentHue = "#38bdf8"
                    });
                }
            }
        }
        catch { }

        // 2. Standard Amazon Games\Library folders across fixed drives
        foreach (var drive in DriveInfo.GetDrives())
        {
            try
            {
                if (!drive.IsReady || drive.DriveType != DriveType.Fixed) continue;
                var libDir = Path.Combine(drive.RootDirectory.FullName, "Amazon Games", "Library");
                if (!Directory.Exists(libDir)) continue;

                foreach (var dir in Directory.GetDirectories(libDir))
                {
                    if (!seenDirs.Add(dir)) continue;
                    var exe = FindMainExeInDir(dir);
                    if (exe == null) continue;
                    var name = Path.GetFileName(dir);
                    var slug = Regex.Replace(name, @"[^a-zA-Z0-9_-]", "-").ToLowerInvariant();
                    list.Add(new GameItem
                    {
                        Id = $"prime:{slug}",
                        Name = name,
                        Platform = "prime",
                        PlatformLabel = "Prime Gaming",
                        ExePath = exe,
                        InstallDir = dir,
                        AccentHue = "#38bdf8"
                    });
                }
            }
            catch { }
        }

        // 3. Amazon Luna Cloud Gaming entry (always available if user has Prime/Luna)
        var lunaInstalled = File.Exists(Path.Combine(
            Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData),
            "Amazon Games", "App", "Amazon Games.exe"));
        if (lunaInstalled || list.Count > 0)
        {
            list.Add(new GameItem
            {
                Id = "prime:amazon-luna-cloud",
                Name = "Amazon Luna (Cloud Gaming)",
                Platform = "prime",
                PlatformLabel = "Prime / Luna",
                LaunchUri = "https://luna.amazon.com/",
                AccentHue = "#8b5cf6"
            });
        }

        return list;
    }

    // ─────────────────────────── EA APP ───────────────────────────
    private List<GameItem> ScanEaApp()
    {
        var list = new List<GameItem>();
        var seen = new HashSet<string>(StringComparer.OrdinalIgnoreCase);

        foreach (var drive in DriveInfo.GetDrives())
        {
            try
            {
                if (!drive.IsReady || drive.DriveType != DriveType.Fixed) continue;
                string[] roots = [
                    Path.Combine(drive.RootDirectory.FullName, "Program Files", "EA Games"),
                    Path.Combine(drive.RootDirectory.FullName, "EA Games"),
                    Path.Combine(drive.RootDirectory.FullName, "Program Files (x86)", "Origin Games"),
                    Path.Combine(drive.RootDirectory.FullName, "Origin Games")
                ];
                foreach (var root in roots)
                {
                    if (!Directory.Exists(root)) continue;
                    foreach (var dir in Directory.GetDirectories(root))
                    {
                        if (!seen.Add(dir)) continue;
                        var name = Path.GetFileName(dir);
                        var exe = FindMainExeInDir(dir);
                        if (exe == null) continue;
                        list.Add(new GameItem
                        {
                            Id = $"ea:{Regex.Replace(name, @"[^a-zA-Z0-9_-]", "-").ToLowerInvariant()}",
                            Name = name,
                            Platform = "ea",
                            PlatformLabel = "EA App",
                            ExePath = exe,
                            InstallDir = dir,
                            AccentHue = "#f97316"
                        });
                    }
                }
            }
            catch { }
        }

        return list;
    }

    // ─────────────────────────── CUSTOM & RECOMPS ───────────────────────────
    private List<GameItem> ScanCustomAndRecomps()
    {
        var list = new List<GameItem>();
        foreach (var c in _store.LoadCustomGames())
        {
            var plat = string.IsNullOrWhiteSpace(c.Platform) ? "custom" : c.Platform;
            var label = !string.IsNullOrWhiteSpace(c.PlatformLabel)
                ? c.PlatformLabel
                : plat == "recomp"
                    ? (string.IsNullOrWhiteSpace(c.OriginConsole) ? "Recomp" : $"Recomp · {c.OriginConsole.ToUpperInvariant()}")
                    : "PC Local";

            var exePath = RemapHostCPath(c.ExePath);
            var installDir = RemapHostCPath(c.InstallDir);

            list.Add(new GameItem
            {
                Id = c.Id,
                Name = c.Name,
                Platform = plat,
                PlatformLabel = label,
                ExePath = exePath,
                InstallDir = installDir,
                CoverUrl = c.CoverUrl,
                HeroUrl = c.HeroUrl,
                RecompId = c.RecompId,
                IsCustom = true,
                AccentHue = plat == "recomp" ? "#f43f5e" : PickHue(c.Name)
            });
        }
        return list;
    }

    // ─────────────────────────── HOST OS BRIDGE (PER-USER / REGISTRY GAMES) ───────────────────────────
    private List<GameItem> ScanHostBridgeGames()
    {
        var list = new List<GameItem>();
        var bridgePath = Path.Combine(_store.DataDir, "host-bridge-games.json");
        if (!File.Exists(bridgePath)) return list;

        try
        {
            using var doc = JsonDocument.Parse(File.ReadAllText(bridgePath));
            if (doc.RootElement.ValueKind != JsonValueKind.Array) return list;

            foreach (var el in doc.RootElement.EnumerateArray())
            {
                var id = el.TryGetProperty("id", out var idEl) ? idEl.GetString() : null;
                var name = el.TryGetProperty("name", out var nEl) ? nEl.GetString() : null;
                var plat = el.TryGetProperty("platform", out var pEl) ? pEl.GetString() : "custom";
                var label = el.TryGetProperty("platformLabel", out var plEl) ? plEl.GetString() : "PC Local";
                var appId = el.TryGetProperty("appId", out var aEl) ? aEl.GetString() : null;
                var exeRaw = el.TryGetProperty("exePath", out var eEl) ? eEl.GetString() : null;
                var dirRaw = el.TryGetProperty("installDir", out var dEl) ? dEl.GetString() : null;

                if (string.IsNullOrWhiteSpace(id) || string.IsNullOrWhiteSpace(name)) continue;

                var exe = RemapHostCPath(exeRaw);
                var dir = RemapHostCPath(dirRaw);
                if (string.IsNullOrWhiteSpace(exe) || !File.Exists(exe)) continue;

                list.Add(new GameItem
                {
                    Id = id,
                    Name = name,
                    Platform = string.IsNullOrWhiteSpace(plat) ? "custom" : plat,
                    PlatformLabel = string.IsNullOrWhiteSpace(label) ? "PC Local" : label,
                    AppId = appId,
                    ExePath = exe,
                    InstallDir = !string.IsNullOrWhiteSpace(dir) && Directory.Exists(dir) ? dir : Path.GetDirectoryName(exe),
                    AccentHue = PickHue(name)
                });
            }
        }
        catch { }

        return list;
    }

    // ─────────────────────────── HELPERS & LAUNCH ───────────────────────────
    private string? CacheLocalImage(string srcPath, string cacheBaseName)
    {
        try
        {
            if (!File.Exists(srcPath)) return null;
            var ext = Path.GetExtension(srcPath);
            if (string.IsNullOrWhiteSpace(ext)) ext = ".png";
            var destName = $"{cacheBaseName}{ext}";
            var destPath = Path.Combine(_store.CustomArtDir, destName);
            if (!File.Exists(destPath))
                File.Copy(srcPath, destPath, overwrite: true);
            return $"https://lume-art.local/{Uri.EscapeDataString(destName)}";
        }
        catch { return null; }
    }

    private static string? FindMainExeInDir(string dir)
    {
        try
        {
            var candidates = Directory.GetFiles(dir, "*.exe", SearchOption.TopDirectoryOnly)
                .Concat(Directory.GetDirectories(dir)
                    .Where(d => !Path.GetFileName(d).StartsWith("_") && !Path.GetFileName(d).Equals("Redist", StringComparison.OrdinalIgnoreCase))
                    .SelectMany(d =>
                    {
                        try { return Directory.GetFiles(d, "*.exe", SearchOption.TopDirectoryOnly); }
                        catch { return Array.Empty<string>(); }
                    }))
                .Where(f =>
                {
                    var fn = Path.GetFileName(f).ToLowerInvariant();
                    return !fn.Contains("unins") && !fn.Contains("crash") && !fn.Contains("cleanup")
                        && !fn.Contains("redist") && !fn.Contains("dxsetup") && !fn.Contains("prereq")
                        && !fn.Contains("helper") && !fn.Contains("updater") && !fn.Contains("report")
                        && !fn.Contains("anticheat") && !fn.Contains("battleye") && !fn.Contains("eac_");
                })
                .OrderByDescending(f => { try { return new FileInfo(f).Length; } catch { return 0L; } })
                .ToList();

            return candidates.FirstOrDefault();
        }
        catch { return null; }
    }

    public (bool Ok, string Message) InstallGame(string id)
    {
        var game = _lastCatalog.FirstOrDefault(g => g.Id == id);
        if (game == null) return (false, "Jogo não encontrado na biblioteca.");

        var uri = game.InstallUri;
        if (string.IsNullOrWhiteSpace(uri))
        {
            uri = game.Platform switch
            {
                "steam" when !string.IsNullOrWhiteSpace(game.AppId) => $"steam://install/{game.AppId}",
                "epic" when !string.IsNullOrWhiteSpace(game.AppId) => $"com.epicgames.launcher://apps/{game.AppId}?action=install",
                "gog" when !string.IsNullOrWhiteSpace(game.AppId) => $"goggalaxy://openGameView/{game.AppId}",
                "xbox" or "gamepass" when !string.IsNullOrWhiteSpace(game.AppId) => $"msxbox://game/?productId={game.AppId}",
                "xbox" or "gamepass" => "xbox://",
                "prime" => "amazon-games://",
                "ea" => "origin2://",
                _ => null
            };
        }

        if (string.IsNullOrWhiteSpace(uri))
            return (false, "Protocolo de instalação não disponível para este título.");

        try
        {
            Process.Start(new ProcessStartInfo { FileName = uri, UseShellExecute = true });
            return (true, $"Iniciando instalação de {game.Name} via {game.PlatformLabel}...");
        }
        catch (Exception ex)
        {
            // Fallback for Xbox / Game Pass if msxbox:// protocol isn't registered: open directly in Microsoft Store PDP
            if ((game.Platform == "xbox" || game.Platform == "gamepass") && !string.IsNullOrWhiteSpace(game.AppId))
            {
                try
                {
                    Process.Start(new ProcessStartInfo { FileName = $"ms-windows-store://pdp/?productid={game.AppId}", UseShellExecute = true });
                    return (true, $"Abrindo {game.Name} na Microsoft Store para instalar...");
                }
                catch { }
            }
            // Fallback for GOG if GOG Galaxy client is not installed: open GOG account downloads page
            if (game.Platform == "gog")
            {
                Process.Start(new ProcessStartInfo { FileName = "https://www.gog.com/account", UseShellExecute = true });
                return (true, $"Abrindo página de download da GOG para {game.Name}...");
            }
            return (false, $"Não foi possível acionar o instalador ({game.PlatformLabel}): {ex.Message}");
        }
    }

    public (bool Ok, string Message) LaunchGame(string id, EmulatorService? emulators = null, GameModsService? mods = null)
    {
        var game = _lastCatalog.FirstOrDefault(g => g.Id == id);
        if (game == null) return (false, "Jogo não encontrado na biblioteca.");
        if (!game.Installed) return InstallGame(id);

        var modCfg = mods?.GetConfig(game.Id);
        var extraArgs = modCfg?.LaunchArgs;

        if (game.Platform == "emulator" && emulators != null &&
            !string.IsNullOrWhiteSpace(game.AppId) && !string.IsNullOrWhiteSpace(game.ExePath))
        {
            var r = emulators.LaunchRom(game.AppId, game.ExePath, game.Name, extraArgs);
            if (r.Ok)
            {
                _lastLaunchedGameId = game.Id;
                _lastLaunchedAt = DateTimeOffset.UtcNow;
                RecordPlay(game.Id);
            }
            return r;
        }

        try
        {
            if (!string.IsNullOrWhiteSpace(game.LaunchUri))
            {
                var uri = game.LaunchUri;
                // Steam Cross-OS fallback: if steam:// isn't registered in this OS (e.g. LumeStation OS VHDX),
                // launch the host's portable steam.exe directly with -applaunch <AppId>!
                if (game.Platform == "steam" &&
                    uri.StartsWith("steam://rungameid/", StringComparison.OrdinalIgnoreCase) &&
                    !IsUrlProtocolRegistered("steam") &&
                    !string.IsNullOrWhiteSpace(_steamPath) &&
                    !string.IsNullOrWhiteSpace(game.AppId))
                {
                    var steamExe = Path.Combine(_steamPath, "steam.exe");
                    if (File.Exists(steamExe))
                    {
                        var args = string.IsNullOrWhiteSpace(extraArgs)
                            ? $"-applaunch {game.AppId}"
                            : $"-applaunch {game.AppId} {extraArgs}";
                        Process.Start(new ProcessStartInfo
                        {
                            FileName = steamExe,
                            Arguments = args,
                            WorkingDirectory = _steamPath,
                            UseShellExecute = true
                        });
                        _lastLaunchedGameId = game.Id;
                        _lastLaunchedAt = DateTimeOffset.UtcNow;
                        RecordPlay(game.Id);
                        return (true, $"Abrindo {game.Name} via Steam ({Path.GetPathRoot(_steamPath)?.TrimEnd('\\')})...");
                    }
                }

                // Epic Cross-OS fallback: if com.epicgames.launcher:// isn't registered in this OS,
                // launch the game's executable directly when available!
                if (game.Platform == "epic" &&
                    uri.StartsWith("com.epicgames.launcher://", StringComparison.OrdinalIgnoreCase) &&
                    !IsUrlProtocolRegistered("com.epicgames.launcher") &&
                    !string.IsNullOrWhiteSpace(game.ExePath) &&
                    File.Exists(game.ExePath))
                {
                    var proc = Process.Start(new ProcessStartInfo
                    {
                        FileName = game.ExePath,
                        Arguments = extraArgs ?? "",
                        WorkingDirectory = game.InstallDir ?? Path.GetDirectoryName(game.ExePath) ?? "",
                        UseShellExecute = true
                    });
                    if (proc != null) _launchedPids[game.Id] = proc.Id;
                    _lastLaunchedGameId = game.Id;
                    _lastLaunchedAt = DateTimeOffset.UtcNow;
                    RecordPlay(game.Id);
                    return (true, $"Iniciando {game.Name} diretamente...");
                }

                // Steam supports passing custom launch arguments directly via steam://rungameid/<id>//<args>
                if (game.Platform == "steam" && !string.IsNullOrWhiteSpace(extraArgs) &&
                    uri.StartsWith("steam://rungameid/", StringComparison.OrdinalIgnoreCase))
                {
                    uri = $"{uri}//{Uri.EscapeDataString(extraArgs)}";
                }

                if (uri.StartsWith("shell:", StringComparison.OrdinalIgnoreCase))
                {
                    // Launch UWP / Xbox / Microsoft Store apps directly via Windows COM IApplicationActivationManager
                    // so they work reliably EVEN in True Console OS Shell Mode (when explorer.exe is not running!)
                    const string prefix = "shell:AppsFolder\\";
                    bool activated = false;
                    if (uri.StartsWith(prefix, StringComparison.OrdinalIgnoreCase))
                    {
                        var aumid = uri[prefix.Length..].Trim();
                        if (!string.IsNullOrWhiteSpace(aumid))
                            activated = TryActivateUwpAppCom(aumid, out var pid);
                    }
                    if (!activated)
                        Process.Start(new ProcessStartInfo("explorer.exe", uri) { UseShellExecute = true });
                }
                else
                {
                    Process.Start(new ProcessStartInfo { FileName = uri, UseShellExecute = true });
                }
                _lastLaunchedGameId = game.Id;
                _lastLaunchedAt = DateTimeOffset.UtcNow;
                RecordPlay(game.Id);
                return (true, $"Abrindo {game.Name}...");
            }

            if (!string.IsNullOrWhiteSpace(game.ExePath) && File.Exists(game.ExePath))
            {
                var envVars = mods?.ParseEnvVars(game.Id);
                var psi = new ProcessStartInfo
                {
                    FileName = game.ExePath,
                    Arguments = extraArgs ?? "",
                    WorkingDirectory = game.InstallDir ?? Path.GetDirectoryName(game.ExePath) ?? "",
                    UseShellExecute = envVars == null || envVars.Count == 0
                };
                if (envVars != null && envVars.Count > 0)
                {
                    foreach (var kv in envVars)
                        psi.EnvironmentVariables[kv.Key] = kv.Value;
                }
                var proc = Process.Start(psi);
                if (proc != null) _launchedPids[game.Id] = proc.Id;
                _lastLaunchedGameId = game.Id;
                _lastLaunchedAt = DateTimeOffset.UtcNow;
                RecordPlay(game.Id);
                return (true, $"Iniciando {game.Name}...");
            }

            return (false, "Executável ou URI de abertura não encontrado.");
        }
        catch (System.ComponentModel.Win32Exception wex)
        {
            var exe = game.ExePath ?? "";
            var dir = game.InstallDir ?? Path.GetDirectoryName(exe) ?? "";
            bool looksLikeXboxGdk =
                exe.Contains("\\Content\\", StringComparison.OrdinalIgnoreCase) ||
                (!string.IsNullOrWhiteSpace(dir) &&
                 (File.Exists(Path.Combine(dir, "MicrosoftGame.config")) ||
                  File.Exists(Path.Combine(dir, "Content", "MicrosoftGame.config")) ||
                  File.Exists(Path.Combine(dir, "appxmanifest.xml")) ||
                  File.Exists(Path.Combine(dir, "Content", "appxmanifest.xml"))));
            if (looksLikeXboxGdk)
            {
                return (false, "Este jogo é um pacote protegido da Microsoft Store / Xbox App (GDK). Abra o app Xbox uma vez neste Windows para vinculá-lo ou use a versão Steam.");
            }
            return (false, $"Erro ao abrir: {wex.Message}");
        }
        catch (Exception ex)
        {
            return (false, $"Erro ao abrir: {ex.Message}");
        }
    }

    private static string? TryGetProcessImagePath(Process proc)
    {
        try
        {
            var p = proc.MainModule?.FileName;
            if (!string.IsNullOrWhiteSpace(p)) return p;
        }
        catch { }

        IntPtr h = IntPtr.Zero;
        try
        {
            h = OpenProcess(PROCESS_QUERY_LIMITED_INFORMATION, false, proc.Id);
            if (h != IntPtr.Zero)
            {
                var sb = new StringBuilder(1024);
                int len = sb.Capacity;
                if (QueryFullProcessImageName(h, 0, sb, ref len) && len > 0)
                    return sb.ToString(0, len);
            }
        }
        catch { }
        finally
        {
            if (h != IntPtr.Zero) CloseHandle(h);
        }
        return null;
    }

    private List<Process> FindRunningProcessesForGame(GameItem? game, int? knownPid = null)
    {
        var matches = new List<Process>();
        var seenPids = new HashSet<int>();
        int myPid = Environment.ProcessId;

        if (knownPid is int kpid && kpid > 4 && kpid != myPid)
        {
            try
            {
                var p = Process.GetProcessById(kpid);
                if (!p.HasExited && !IgnoredLauncherProcesses.Contains(p.ProcessName))
                {
                    matches.Add(p);
                    seenPids.Add(kpid);
                }
                else p.Dispose();
            }
            catch { }
        }

        string? installDir = null;
        if (!string.IsNullOrWhiteSpace(game?.InstallDir))
            installDir = game.InstallDir.TrimEnd('\\', '/') + "\\";
        else if (!string.IsNullOrWhiteSpace(game?.ExePath) && game.Platform != "emulator")
        {
            var d = Path.GetDirectoryName(game.ExePath);
            if (!string.IsNullOrWhiteSpace(d)) installDir = d.TrimEnd('\\', '/') + "\\";
        }

        string? exeNameNoExt = (!string.IsNullOrWhiteSpace(game?.ExePath) && game.Platform != "emulator")
            ? Path.GetFileNameWithoutExtension(game.ExePath)
            : null;
        bool isEmu = string.Equals(game?.Platform, "emulator", StringComparison.OrdinalIgnoreCase);
        var normGameTitle = !string.IsNullOrWhiteSpace(game?.Name)
            ? Regex.Replace(game.Name.ToLowerInvariant(), @"[^a-z0-9]+", "")
            : "";
        if (normGameTitle.Length > 24) normGameTitle = normGameTitle[..24];

        foreach (var proc in Process.GetProcesses())
        {
            try
            {
                if (proc.Id <= 4 || proc.Id == myPid || seenPids.Contains(proc.Id))
                {
                    proc.Dispose();
                    continue;
                }
                if (IgnoredLauncherProcesses.Contains(proc.ProcessName))
                {
                    proc.Dispose();
                    continue;
                }

                bool hit = false;
                if (isEmu && KnownEmulatorProcesses.Contains(proc.ProcessName))
                {
                    hit = true;
                }
                else if (!string.IsNullOrWhiteSpace(exeNameNoExt) &&
                         proc.ProcessName.Equals(exeNameNoExt, StringComparison.OrdinalIgnoreCase))
                {
                    hit = true;
                }
                else if (!string.IsNullOrWhiteSpace(installDir))
                {
                    var imgPath = TryGetProcessImagePath(proc);
                    if (!string.IsNullOrWhiteSpace(imgPath) &&
                        imgPath.StartsWith(installDir, StringComparison.OrdinalIgnoreCase))
                    {
                        hit = true;
                    }
                }

                // Fallback for UWP/Xbox/Launcher-spawned games whose real executable spawns under a different path/name
                if (!hit && normGameTitle.Length >= 4 && proc.MainWindowHandle != IntPtr.Zero)
                {
                    var winTitle = proc.MainWindowTitle ?? "";
                    if (!string.IsNullOrWhiteSpace(winTitle))
                    {
                        var pn = proc.ProcessName.ToLowerInvariant();
                        bool isNonGameApp = pn is "chrome" or "msedge" or "firefox" or "brave" or "opera" or "explorer" or "code" or "powershell" or "cmd" or "windowsterminal" or "lumestation" or "obs64" or "discord";
                        if (!isNonGameApp)
                        {
                            var normWin = Regex.Replace(winTitle.ToLowerInvariant(), @"[^a-z0-9]+", "");
                            if (normWin.Length >= 4 &&
                                (normWin.Contains(normGameTitle, StringComparison.Ordinal) ||
                                 (normGameTitle.Length >= 6 && normWin.Contains(normGameTitle[..Math.Min(10, normGameTitle.Length)], StringComparison.Ordinal))))
                            {
                                hit = true;
                            }
                        }
                    }
                }

                if (hit)
                {
                    seenPids.Add(proc.Id);
                    matches.Add(proc);
                }
                else
                {
                    proc.Dispose();
                }
            }
            catch
            {
                try { proc.Dispose(); } catch { }
            }
        }

        // Prefer processes that own a visible main window first (the real game executable over helper stubs)
        return matches.OrderByDescending(p =>
        {
            try { return p.MainWindowHandle != IntPtr.Zero ? 1 : 0; }
            catch { return 0; }
        }).ToList();
    }

    public RunningGameInfo GetRunningGame()
    {
        try
        {
            using var key = Registry.CurrentUser.OpenSubKey(@"Software\Valve\Steam");
            if (key?.GetValue("RunningAppID") is int runningAppId && runningAppId > 0)
            {
                var steamId = $"steam:{runningAppId}";
                var found = _lastCatalog.FirstOrDefault(g => g.Id == steamId);
                int? resolvedPid = null;
                if (found != null)
                {
                    var procs = FindRunningProcessesForGame(found);
                    if (procs.Count > 0) resolvedPid = procs[0].Id;
                    foreach (var p in procs) try { p.Dispose(); } catch { }
                }
                return new RunningGameInfo
                {
                    Running = true,
                    GameId = steamId,
                    Name = found?.Name ?? $"Steam App #{runningAppId}",
                    Platform = "Steam",
                    Pid = resolvedPid
                };
            }
        }
        catch { }

        foreach (var kv in _launchedPids.ToList())
        {
            try
            {
                using var proc = Process.GetProcessById(kv.Value);
                if (!proc.HasExited)
                {
                    var found = _lastCatalog.FirstOrDefault(g => g.Id == kv.Key);
                    return new RunningGameInfo
                    {
                        Running = true,
                        GameId = kv.Key,
                        Name = found?.Name ?? proc.ProcessName,
                        Platform = found?.PlatformLabel ?? "PC",
                        Pid = kv.Value
                    };
                }
                _launchedPids.Remove(kv.Key);
            }
            catch
            {
                _launchedPids.Remove(kv.Key);
            }
        }

        // Also track URI-launched games (Xbox PC, Epic, GOG, EA, Prime, Emulators) launched from LumeStation!
        if (!string.IsNullOrWhiteSpace(_lastLaunchedGameId) &&
            (DateTimeOffset.UtcNow - _lastLaunchedAt).TotalHours < 12)
        {
            var lastGame = _lastCatalog.FirstOrDefault(g => g.Id == _lastLaunchedGameId);
            if (lastGame != null)
            {
                var procs = FindRunningProcessesForGame(lastGame);
                if (procs.Count > 0)
                {
                    int pid = procs[0].Id;
                    foreach (var p in procs) try { p.Dispose(); } catch { }
                    return new RunningGameInfo
                    {
                        Running = true,
                        GameId = lastGame.Id,
                        Name = lastGame.Name,
                        Platform = lastGame.PlatformLabel ?? "PC",
                        Pid = pid
                    };
                }
            }
        }

        return new RunningGameInfo { Running = false };
    }

    public (bool Ok, string Message) CloseRunningGame(bool force = false)
    {
        var running = GetRunningGame();
        if (!running.Running)
            return (false, "Nenhum jogo em execução foi detectado.");

        var game = !string.IsNullOrWhiteSpace(running.GameId)
            ? _lastCatalog.FirstOrDefault(g => g.Id == running.GameId)
            : null;
        var targets = FindRunningProcessesForGame(game, running.Pid);

        if (targets.Count == 0)
            return (false, $"Não foi possível localizar o processo de {running.Name} (pode estar protegido ou já fechado).");

        int closedCount = 0;
        try
        {
            // Step 1: Graceful close first (WM_CLOSE) so games can save settings cleanly
            if (!force)
            {
                foreach (var p in targets)
                {
                    try
                    {
                        if (!p.HasExited && p.MainWindowHandle != IntPtr.Zero)
                            p.CloseMainWindow();
                    }
                    catch { }
                }

                var sw = Stopwatch.StartNew();
                while (sw.ElapsedMilliseconds < 2200)
                {
                    if (targets.All(p => { try { return p.HasExited; } catch { return true; } }))
                        break;
                    Thread.Sleep(120);
                }
            }

            // Step 2: Force-terminate any remaining process trees cleanly
            foreach (var p in targets)
            {
                try
                {
                    if (p.HasExited)
                    {
                        closedCount++;
                        continue;
                    }
                    try
                    {
                        p.Kill(entireProcessTree: true);
                        p.WaitForExit(1500);
                        closedCount++;
                    }
                    catch
                    {
                        // Fallback via taskkill /F /T for stubborn child trees
                        using var tk = Process.Start(new ProcessStartInfo
                        {
                            FileName = "taskkill.exe",
                            Arguments = $"/F /T /PID {p.Id}",
                            UseShellExecute = false,
                            CreateNoWindow = true
                        });
                        tk?.WaitForExit(2000);
                        if (p.HasExited) closedCount++;
                    }
                }
                catch { }
            }
        }
        finally
        {
            foreach (var p in targets) try { p.Dispose(); } catch { }
        }

        if (!string.IsNullOrWhiteSpace(running.GameId))
        {
            _launchedPids.Remove(running.GameId);
            if (_lastLaunchedGameId == running.GameId)
                _lastLaunchedGameId = null;
        }

        return closedCount > 0
            ? (true, $"{running.Name ?? "Jogo"} encerrado com sucesso!")
            : (false, $"Não foi possível encerrar {running.Name ?? "o jogo"} (execute o LumeStation como Admin se o jogo usar anti-cheat elevado).");
    }

    [DllImport("user32.dll")]
    private static extern bool IsWindowVisible(IntPtr hWnd);

    [DllImport("user32.dll")]
    private static extern bool GetWindowRect(IntPtr hWnd, out RECT lpRect);

    [StructLayout(LayoutKind.Sequential)]
    private struct RECT { public int Left, Top, Right, Bottom; }

    /// <summary>
    /// Returns the best active visible window for the currently running game, prioritizing the ACTUAL game
    /// process window over any helper Launcher/Updater window (so Recomp/Steam/Epic launcher -> game handoffs
    /// automatically bring the real game window to foreground!).
    /// </summary>
    public (IntPtr Hwnd, int Pid, bool IsLauncherWindow) GetBestRunningGameWindow()
    {
        var running = GetRunningGame();
        if (!running.Running) return (IntPtr.Zero, 0, false);

        var game = !string.IsNullOrWhiteSpace(running.GameId)
            ? _lastCatalog.FirstOrDefault(g => g.Id == running.GameId)
            : null;
        var targets = FindRunningProcessesForGame(game, running.Pid);
        try
        {
            IntPtr bestHwnd = IntPtr.Zero;
            int bestPid = 0;
            bool bestIsLauncher = true;
            long bestScore = long.MinValue;

            foreach (var p in targets)
            {
                try
                {
                    if (p.HasExited) continue;
                    var h = p.MainWindowHandle;
                    if (h == IntPtr.Zero || !IsWindowVisible(h)) continue;

                    var pn = (p.ProcessName ?? "").ToLowerInvariant();
                    bool isLauncher = pn.Contains("launcher") || pn.Contains("updater") ||
                                      pn.Contains("bootstrap") || pn.Contains("patcher") ||
                                      pn.Contains("crash");

                    long area = 0;
                    if (GetWindowRect(h, out var rc))
                        area = Math.Max(0, (long)(rc.Right - rc.Left) * Math.Max(0, rc.Bottom - rc.Top));

                    // Real game windows always outrank launcher windows; tie-break by larger window + higher memory
                    long score = (isLauncher ? 0L : 10_000_000_000L) + area + (p.WorkingSet64 / 4096);
                    if (score > bestScore)
                    {
                        bestScore = score;
                        bestHwnd = h;
                        bestPid = p.Id;
                        bestIsLauncher = isLauncher;
                    }
                }
                catch { }
            }

            return (bestHwnd, bestPid, bestIsLauncher);
        }
        finally
        {
            foreach (var p in targets) try { p.Dispose(); } catch { }
        }
    }

    public bool FocusRunningGame(bool notifyDeviceChange = false)
    {
        var (h, _, _) = GetBestRunningGameWindow();
        if (h == IntPtr.Zero) return false;
        try
        {
            LumeConsole.Native.AltTabHookService.FocusWindowReliably(h);
            if (notifyDeviceChange)
            {
                // Prompt DirectInput / SDL2 / XInput / Unity / Unreal inside the resumed game
                // to re-enumerate the freshly reconnected controller!
                PostMessage(h, WM_DEVICECHANGE, (IntPtr)DBT_DEVNODES_CHANGED, IntPtr.Zero);
            }
            return true;
        }
        catch { return false; }
    }

    public bool OpenFolder(string id)
    {
        var game = _lastCatalog.FirstOrDefault(g => g.Id == id);
        var dir = game?.InstallDir ?? (game?.ExePath != null ? Path.GetDirectoryName(game.ExePath) : null);
        if (string.IsNullOrWhiteSpace(dir) || !Directory.Exists(dir)) return false;
        Process.Start(new ProcessStartInfo("explorer.exe", $"\"{dir}\"") { UseShellExecute = true });
        return true;
    }

    private void RecordPlay(string id)
    {
        var prefs = _store.LoadPrefs();
        prefs.Recent.Remove(id);
        prefs.Recent.Insert(0, id);
        if (prefs.Recent.Count > 24) prefs.Recent.RemoveRange(24, prefs.Recent.Count - 24);
        prefs.PlayCounts[id] = prefs.PlayCounts.GetValueOrDefault(id, 0) + 1;
        prefs.LastPlayed[id] = DateTimeOffset.UtcNow.ToUnixTimeMilliseconds();
        _store.SavePrefs(prefs);
    }

    private static string? MatchVdfField(string text, string field)
    {
        var m = Regex.Match(text, $@"""{Regex.Escape(field)}""\s+""([^""]*)""", RegexOptions.IgnoreCase);
        return m.Success ? m.Groups[1].Value : null;
    }

    private static string PickHue(string seed)
    {
        string[] palette = ["#38bdf8", "#818cf8", "#c084fc", "#f472b6", "#34d399", "#fbbf24", "#fb7185", "#22d3ee"];
        int hash = 0;
        foreach (char c in seed) hash = (hash * 31 + c) & 0x7fffffff;
        return palette[hash % palette.Length];
    }
}
