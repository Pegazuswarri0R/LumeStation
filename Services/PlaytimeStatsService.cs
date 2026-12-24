using System.Text.Json;
using System.Text.RegularExpressions;
using Microsoft.Win32;

namespace LumeConsole.Services;

public sealed class PlaySessionRecord
{
    public string Id { get; set; } = "";
    public string GameId { get; set; } = "";
    public string GameName { get; set; } = "";
    public string Platform { get; set; } = "pc";
    public string PlatformLabel { get; set; } = "PC";
    public long StartedAt { get; set; }
    public long EndedAt { get; set; }
    public int DurationMinutes { get; set; }
}

public sealed class PlatformStatDto
{
    public string Platform { get; set; } = "";
    public string Label { get; set; } = "";
    public int GameCount { get; set; }
    public int InstalledCount { get; set; }
    public int TotalMinutes { get; set; }
    public double Hours => Math.Round(TotalMinutes / 60.0, 1);
    public int SharePct { get; set; }
}

public sealed class TopGameStatDto
{
    public string GameId { get; set; } = "";
    public string Name { get; set; } = "";
    public string PlatformLabel { get; set; } = "";
    public string? CoverUrl { get; set; }
    public int TotalMinutes { get; set; }
    public double Hours => Math.Round(TotalMinutes / 60.0, 1);
    public int Plays { get; set; }
    public int BarPct { get; set; }
}

public sealed class PlaytimeStatsOverviewDto
{
    public double TotalHours { get; set; }
    public int TotalMinutes { get; set; }
    public int TotalGames { get; set; }
    public int InstalledGames { get; set; }
    public int CloudGames { get; set; }
    public int TotalSessions { get; set; }
    public string FavoritePlatform { get; set; } = "PC";
    public List<TopGameStatDto> TopGames { get; set; } = new();
    public List<PlatformStatDto> Platforms { get; set; } = new();
    public List<PlaySessionRecord> RecentSessions { get; set; } = new();
}

/// <summary>
/// Tracks per-profile gaming sessions with live crash-safe checkpointing AND automatically imports
/// official playtime from Steam (localconfig.vdf), Emulators (PCSX2 playtime.dat, RetroArch .lrtl, RPCS3),
/// and Recomp / PC game save files when playtime metadata is present.
/// </summary>
public sealed class PlaytimeStatsService
{
    private static readonly JsonSerializerOptions JsonOpts = new()
    {
        WriteIndented = true,
        PropertyNamingPolicy = JsonNamingPolicy.CamelCase,
        PropertyNameCaseInsensitive = true
    };

    private static readonly string[] SavePlaytimeExtensions =
    [
        ".json", ".ini", ".cfg", ".toml", ".yaml", ".yml", ".xml", ".txt", ".sav", ".dat", ".lrtl"
    ];

    private readonly SettingsStore _store;
    private readonly object _lock = new();
    private List<PlaySessionRecord> _sessions = new();
    private PlaySessionRecord? _activeSession;
    private long _lastCheckpointMs;

    private DateTimeOffset _externalCacheAt = DateTimeOffset.MinValue;
    private Dictionary<string, int> _steamLocalPlaytime = new(StringComparer.OrdinalIgnoreCase);
    private Dictionary<string, int> _retroArchPlaytime = new(StringComparer.OrdinalIgnoreCase);
    private Dictionary<string, int> _pcsx2Playtime = new(StringComparer.OrdinalIgnoreCase);
    private readonly Dictionary<string, int> _savePlaytimeCache = new(StringComparer.OrdinalIgnoreCase);

    private string SessionsPath => Path.Combine(_store.ActiveProfileDir, "play-sessions.json");

    public PlaytimeStatsService(SettingsStore store)
    {
        _store = store;
        ReloadForActiveProfile();
    }

    public void ReloadForActiveProfile()
    {
        lock (_lock)
        {
            _sessions = new();
            try
            {
                if (File.Exists(SessionsPath))
                {
                    var loaded = JsonSerializer.Deserialize<List<PlaySessionRecord>>(File.ReadAllText(SessionsPath), JsonOpts);
                    if (loaded != null) _sessions = loaded;
                }
            }
            catch { }
        }
    }

    public void RecordSessionStart(string? gameId, string? gameName, string? platform, string? platformLabel)
    {
        if (string.IsNullOrWhiteSpace(gameName)) return;
        lock (_lock)
        {
            if (_activeSession != null && _activeSession.GameId.Equals(gameId ?? "", StringComparison.OrdinalIgnoreCase))
                return;

            // If another session was active (switched games), finalize it first
            if (_activeSession != null)
                FinalizeActiveSessionLocked();

            var now = DateTimeOffset.UtcNow.ToUnixTimeMilliseconds();
            _activeSession = new PlaySessionRecord
            {
                Id = Guid.NewGuid().ToString("N")[..10],
                GameId = gameId ?? "",
                GameName = gameName.Trim(),
                Platform = string.IsNullOrWhiteSpace(platform) ? "pc" : platform,
                PlatformLabel = string.IsNullOrWhiteSpace(platformLabel) ? "PC" : platformLabel,
                StartedAt = now,
                EndedAt = now,
                DurationMinutes = 1
            };
            _sessions.Insert(0, _activeSession);
            if (_sessions.Count > 250) _sessions = _sessions.Take(250).ToList();
            _lastCheckpointMs = now;
            SaveLocked();
        }
    }

    /// <summary>
    /// Periodically checkpoints the active gaming session every ~45s so playtime is never lost
    /// even if LumeStation is closed or the PC restarts while a game is running.
    /// </summary>
    public void TickActiveSession()
    {
        lock (_lock)
        {
            if (_activeSession == null) return;
            var now = DateTimeOffset.UtcNow.ToUnixTimeMilliseconds();
            var mins = (int)Math.Max(1, Math.Round((now - _activeSession.StartedAt) / 60000.0));
            if (mins != _activeSession.DurationMinutes || (now - _lastCheckpointMs) >= 45_000)
            {
                _activeSession.EndedAt = now;
                _activeSession.DurationMinutes = mins;
                _lastCheckpointMs = now;
                SaveLocked();
            }
        }
    }

    public PlaySessionRecord? RecordSessionEnd()
    {
        lock (_lock)
        {
            return FinalizeActiveSessionLocked();
        }
    }

    private PlaySessionRecord? FinalizeActiveSessionLocked()
    {
        if (_activeSession == null) return null;
        var finished = _activeSession;
        _activeSession = null;
        var now = DateTimeOffset.UtcNow.ToUnixTimeMilliseconds();
        finished.EndedAt = now;
        var elapsedSec = (now - finished.StartedAt) / 1000.0;
        finished.DurationMinutes = elapsedSec >= 10
            ? (int)Math.Max(1, Math.Round(elapsedSec / 60.0))
            : Math.Max(1, finished.DurationMinutes);
        SaveLocked();
        return finished;
    }

    /// <summary>
    /// Enriches every GameItem in the catalog with the best available playtime in minutes:
    /// Official Store (Steam localconfig.vdf / synced account) + Emulator playtime DB + Recomp/PC Save files + LumeStation sessions.
    /// </summary>
    public void ApplyPlaytimeToCatalog(
        IReadOnlyList<GameItem> catalog,
        SaveBackupService? saveBackups = null,
        EmulatorService? emulators = null,
        bool forceRefreshExternal = false)
    {
        if (catalog == null || catalog.Count == 0) return;
        RefreshExternalCachesIfStale(emulators, forceRefreshExternal);

        var sessionMinsByGame = GetRecordedMinutesByGame();

        foreach (var g in catalog)
        {
            int bestMins = g.PlaytimeMinutes;

            // 1. Official Steam localconfig.vdf playtime (always accurate even offline or with private profile!)
            if (g.Platform.Equals("steam", StringComparison.OrdinalIgnoreCase) &&
                !string.IsNullOrWhiteSpace(g.AppId) &&
                _steamLocalPlaytime.TryGetValue(g.AppId, out var steamLocalMins) &&
                steamLocalMins > bestMins)
            {
                bestMins = steamLocalMins;
            }

            // 2. Official Emulator playtime databases (RetroArch .lrtl & PCSX2 playtime.dat)
            if (g.Platform.Equals("emulator", StringComparison.OrdinalIgnoreCase))
            {
                var normTitle = NormalizeKey(g.Name);
                if (!string.IsNullOrEmpty(normTitle) &&
                    _retroArchPlaytime.TryGetValue(normTitle, out var raMins) &&
                    raMins > bestMins)
                {
                    bestMins = raMins;
                }
                if (_pcsx2Playtime.Count > 0 && !string.IsNullOrWhiteSpace(g.ExePath))
                {
                    var fn = Path.GetFileNameWithoutExtension(g.ExePath);
                    foreach (var kv in _pcsx2Playtime)
                    {
                        if (fn.Contains(kv.Key, StringComparison.OrdinalIgnoreCase) && kv.Value > bestMins)
                            bestMins = kv.Value;
                    }
                }
            }

            // 3. Recomps / PC Local / Installed Games save-file playtime extraction
            if (g.Installed && (g.Platform is "recomp" or "custom" or "emulator" || bestMins == 0))
            {
                if (!_savePlaytimeCache.TryGetValue(g.Id, out var saveMins) || forceRefreshExternal)
                {
                    saveMins = TryReadPlaytimeFromSaveFiles(g, saveBackups, emulators);
                    _savePlaytimeCache[g.Id] = saveMins;
                }
                if (saveMins > bestMins) bestMins = saveMins;
            }

            // 4. LumeStation tracked session minutes
            int lumeMins = sessionMinsByGame.GetValueOrDefault(g.Id);
            if (lumeMins > 0)
            {
                // For Steam (where Steam itself already counts the session in localconfig.vdf), take Max to avoid double-counting.
                // For Recomps / PC Local / Emulators / Xbox where external store might not auto-update, ensure tracked time always counts!
                if (g.Platform.Equals("steam", StringComparison.OrdinalIgnoreCase))
                    bestMins = Math.Max(bestMins, lumeMins);
                else
                    bestMins = Math.Max(bestMins, lumeMins);
            }

            g.PlaytimeMinutes = bestMins;
        }
    }

    public PlaytimeStatsOverviewDto BuildOverview(
        IReadOnlyList<GameItem> catalog,
        LumePrefs prefs,
        SaveBackupService? saveBackups = null,
        EmulatorService? emulators = null)
    {
        ApplyPlaytimeToCatalog(catalog, saveBackups, emulators, forceRefreshExternal: false);

        List<PlaySessionRecord> sessionsCopy;
        lock (_lock)
        {
            if (_activeSession != null)
            {
                var now = DateTimeOffset.UtcNow.ToUnixTimeMilliseconds();
                _activeSession.DurationMinutes = (int)Math.Max(1, Math.Round((now - _activeSession.StartedAt) / 60000.0));
            }
            sessionsCopy = _sessions.ToList();
        }

        var extraMinsByGame = GetRecordedMinutesByGame();

        int totalMinutes = 0;
        var platMap = new Dictionary<string, PlatformStatDto>(StringComparer.OrdinalIgnoreCase);
        var topCandidates = new List<TopGameStatDto>();

        foreach (var g in catalog)
        {
            int gMins = Math.Max(g.PlaytimeMinutes, extraMinsByGame.GetValueOrDefault(g.Id));
            int plays = prefs.PlayCounts.GetValueOrDefault(g.Id);
            totalMinutes += gMins;

            var pKey = string.IsNullOrWhiteSpace(g.Platform) ? "custom" : g.Platform.ToLowerInvariant();
            if (!platMap.TryGetValue(pKey, out var ps))
            {
                ps = new PlatformStatDto
                {
                    Platform = pKey,
                    Label = string.IsNullOrWhiteSpace(g.PlatformLabel) ? pKey.ToUpperInvariant() : g.PlatformLabel
                };
                platMap[pKey] = ps;
            }
            ps.GameCount++;
            if (g.Installed) ps.InstalledCount++;
            ps.TotalMinutes += gMins;

            if (gMins > 0 || plays > 0)
            {
                topCandidates.Add(new TopGameStatDto
                {
                    GameId = g.Id,
                    Name = g.Name,
                    PlatformLabel = g.PlatformLabel,
                    CoverUrl = g.CoverUrl ?? g.HeaderUrl ?? g.HeroUrl,
                    TotalMinutes = gMins,
                    Plays = plays
                });
            }
        }

        var topGames = topCandidates
            .OrderByDescending(x => x.TotalMinutes)
            .ThenByDescending(x => x.Plays)
            .Take(10)
            .ToList();
        int maxTopMins = Math.Max(1, topGames.FirstOrDefault()?.TotalMinutes ?? 1);
        foreach (var tg in topGames)
            tg.BarPct = Math.Clamp((int)Math.Round(tg.TotalMinutes * 100.0 / maxTopMins), tg.TotalMinutes > 0 ? 6 : 3, 100);

        var platforms = platMap.Values
            .OrderByDescending(p => p.TotalMinutes)
            .ThenByDescending(p => p.InstalledCount)
            .ToList();

        int denom = totalMinutes > 0 ? totalMinutes : Math.Max(1, catalog.Count);
        foreach (var p in platforms)
            p.SharePct = totalMinutes > 0
                ? (int)Math.Round(p.TotalMinutes * 100.0 / denom)
                : (int)Math.Round(p.GameCount * 100.0 / denom);

        var favPlat = platforms.FirstOrDefault()?.Label ?? "PC";
        int totalSessions = Math.Max(sessionsCopy.Count, prefs.PlayCounts.Values.Sum());

        return new PlaytimeStatsOverviewDto
        {
            TotalHours = Math.Round(totalMinutes / 60.0, 1),
            TotalMinutes = totalMinutes,
            TotalGames = catalog.Count,
            InstalledGames = catalog.Count(g => g.Installed),
            CloudGames = catalog.Count(g => !g.Installed),
            TotalSessions = totalSessions,
            FavoritePlatform = favPlat,
            TopGames = topGames,
            Platforms = platforms,
            RecentSessions = sessionsCopy.Take(15).ToList()
        };
    }

    private Dictionary<string, int> GetRecordedMinutesByGame()
    {
        var map = new Dictionary<string, int>(StringComparer.OrdinalIgnoreCase);
        lock (_lock)
        {
            foreach (var s in _sessions)
            {
                if (string.IsNullOrWhiteSpace(s.GameId)) continue;
                map[s.GameId] = map.GetValueOrDefault(s.GameId) + Math.Max(0, s.DurationMinutes);
            }
        }
        return map;
    }

    private void RefreshExternalCachesIfStale(EmulatorService? emulators, bool force)
    {
        if (!force && (DateTimeOffset.UtcNow - _externalCacheAt).TotalMinutes < 2) return;
        _externalCacheAt = DateTimeOffset.UtcNow;
        _steamLocalPlaytime = ReadSteamLocalConfigPlaytime();
        _retroArchPlaytime = ReadRetroArchPlaytime(emulators);
        _pcsx2Playtime = ReadPcsx2Playtime(emulators);
    }

    /// <summary>
    /// Robustly reads ALL official Steam playtime values (in minutes) directly from userdata/*/config/localconfig.vdf.
    /// Works even when the user's Steam profile is private or offline!
    /// </summary>
    public static Dictionary<string, int> ReadSteamLocalConfigPlaytime()
    {
        var map = new Dictionary<string, int>(StringComparer.OrdinalIgnoreCase);
        string? steamPath = null;
        try
        {
            using var k = Registry.CurrentUser.OpenSubKey(@"Software\Valve\Steam");
            steamPath = k?.GetValue("SteamPath")?.ToString()?.Replace('/', '\\');
        }
        catch { }

        if (string.IsNullOrWhiteSpace(steamPath) || !Directory.Exists(steamPath))
        {
            string[] fallbacks = [@"C:\Program Files (x86)\Steam", @"C:\Program Files\Steam"];
            steamPath = fallbacks.FirstOrDefault(Directory.Exists);
        }
        if (string.IsNullOrWhiteSpace(steamPath)) return map;

        var userData = Path.Combine(steamPath, "userdata");
        if (!Directory.Exists(userData)) return map;

        foreach (var dir in Directory.GetDirectories(userData))
        {
            var cfg = Path.Combine(dir, "config", "localconfig.vdf");
            if (!File.Exists(cfg)) continue;
            try
            {
                var lines = File.ReadAllLines(cfg);
                string? currentAppId = null;
                int appBraceDepth = -1;
                int depth = 0;

                foreach (var raw in lines)
                {
                    var line = raw.Trim();
                    if (line == "{")
                    {
                        depth++;
                        continue;
                    }
                    if (line == "}")
                    {
                        if (currentAppId != null && depth == appBraceDepth)
                        {
                            currentAppId = null;
                            appBraceDepth = -1;
                        }
                        depth = Math.Max(0, depth - 1);
                        continue;
                    }

                    // Match any numeric AppID key header line like "32430"
                    var mId = Regex.Match(line, @"^""(\d{2,8})""$");
                    if (mId.Success)
                    {
                        currentAppId = mId.Groups[1].Value;
                        appBraceDepth = depth + 1;
                        continue;
                    }

                    if (currentAppId != null && depth == appBraceDepth)
                    {
                        var mPt = Regex.Match(line, @"^""Playtime""\s+""(\d+)""", RegexOptions.IgnoreCase);
                        if (mPt.Success && int.TryParse(mPt.Groups[1].Value, out var mins) && mins > 0)
                        {
                            if (!map.TryGetValue(currentAppId, out var prev) || mins > prev)
                                map[currentAppId] = mins;
                        }
                    }
                }
            }
            catch { }
        }
        return map;
    }

    private static Dictionary<string, int> ReadRetroArchPlaytime(EmulatorService? emulators)
    {
        var map = new Dictionary<string, int>(StringComparer.OrdinalIgnoreCase);
        var dirs = new List<string>
        {
            Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.ApplicationData), "RetroArch", "playlists", "logs")
        };
        var raExe = emulators?.GetAll().FirstOrDefault(e => e.Id.Equals("retroarch", StringComparison.OrdinalIgnoreCase))?.ExePath;
        if (!string.IsNullOrWhiteSpace(raExe))
        {
            var d = Path.Combine(Path.GetDirectoryName(raExe) ?? "", "playlists", "logs");
            if (Directory.Exists(d)) dirs.Add(d);
        }

        foreach (var dir in dirs.Distinct(StringComparer.OrdinalIgnoreCase))
        {
            if (!Directory.Exists(dir)) continue;
            try
            {
                foreach (var file in Directory.EnumerateFiles(dir, "*.lrtl", SearchOption.AllDirectories).Take(200))
                {
                    var txt = File.ReadAllText(file);
                    var m = Regex.Match(txt, @"""runtime""\s*:\s*""(\d+):(\d{2}):(\d{2})""");
                    if (m.Success &&
                        int.TryParse(m.Groups[1].Value, out var hh) &&
                        int.TryParse(m.Groups[2].Value, out var mm) &&
                        int.TryParse(m.Groups[3].Value, out var ss))
                    {
                        int mins = hh * 60 + mm + (ss >= 30 ? 1 : 0);
                        if (mins > 0)
                        {
                            var key = NormalizeKey(Path.GetFileNameWithoutExtension(file));
                            if (!string.IsNullOrEmpty(key) && (!map.TryGetValue(key, out var prev) || mins > prev))
                                map[key] = mins;
                        }
                    }
                }
            }
            catch { }
        }
        return map;
    }

    private static Dictionary<string, int> ReadPcsx2Playtime(EmulatorService? emulators)
    {
        var map = new Dictionary<string, int>(StringComparer.OrdinalIgnoreCase);
        var paths = new List<string>
        {
            Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.MyDocuments), "PCSX2", "inis", "playtime.dat")
        };
        var exe = emulators?.GetAll().FirstOrDefault(e => e.Id.Equals("pcsx2", StringComparison.OrdinalIgnoreCase))?.ExePath;
        if (!string.IsNullOrWhiteSpace(exe))
            paths.Add(Path.Combine(Path.GetDirectoryName(exe) ?? "", "inis", "playtime.dat"));

        foreach (var p in paths.Distinct(StringComparer.OrdinalIgnoreCase))
        {
            if (!File.Exists(p)) continue;
            try
            {
                foreach (var line in File.ReadAllLines(p))
                {
                    var m = Regex.Match(line.Trim(), @"^([A-Z]{4}-\d{5})\s*=\s*(\d+)", RegexOptions.IgnoreCase);
                    if (m.Success && long.TryParse(m.Groups[2].Value, out var secs) && secs >= 60)
                    {
                        int mins = (int)Math.Round(secs / 60.0);
                        if (!map.TryGetValue(m.Groups[1].Value, out var prev) || mins > prev)
                            map[m.Groups[1].Value] = mins;
                    }
                }
            }
            catch { }
        }
        return map;
    }

    /// <summary>
    /// Inspects save files of Recomps, PC ports and local games for readable playtime metadata
    /// (JSON/INI/YAML/XML/text save formats like Ship of Harkinian, 2Ship, indie Unity/Godot/Ren'Py/Unreal JSON saves).
    /// </summary>
    private static int TryReadPlaytimeFromSaveFiles(GameItem game, SaveBackupService? saveBackups, EmulatorService? emulators)
    {
        var dirs = new List<string>();
        try
        {
            if (saveBackups != null)
            {
                var (sd, _) = saveBackups.ResolveSaveDir(game, emulators);
                if (!string.IsNullOrWhiteSpace(sd) && Directory.Exists(sd)) dirs.Add(sd);
            }
            if (!string.IsNullOrWhiteSpace(game.InstallDir) && Directory.Exists(game.InstallDir))
            {
                foreach (var sub in new[] { "Save", "Saves", "save", "saves", "savedata", "userdata" })
                {
                    var p = Path.Combine(game.InstallDir, sub);
                    if (Directory.Exists(p)) dirs.Add(p);
                }
                dirs.Add(game.InstallDir);
            }
        }
        catch { }

        int bestMins = 0;
        int inspected = 0;

        foreach (var dir in dirs.Distinct(StringComparer.OrdinalIgnoreCase))
        {
            if (inspected >= 10) break;
            try
            {
                var files = Directory.EnumerateFiles(dir, "*.*", SearchOption.TopDirectoryOnly)
                    .Where(f => SavePlaytimeExtensions.Contains(Path.GetExtension(f), StringComparer.OrdinalIgnoreCase))
                    .Take(6);

                foreach (var file in files)
                {
                    if (inspected >= 10) break;
                    var fi = new FileInfo(file);
                    if (fi.Length == 0 || fi.Length > 1_500_000) continue;
                    inspected++;

                    // Quick check that file is mostly readable text/JSON/INI
                    var sample = File.ReadAllText(file);
                    if (sample.Length == 0 || sample.IndexOf('\0') >= 0) continue;

                    int parsed = ParsePlaytimeFromText(sample);
                    if (parsed > bestMins) bestMins = parsed;
                }
            }
            catch { }
        }

        return bestMins;
    }

    internal static int ParsePlaytimeFromText(string text)
    {
        if (string.IsNullOrWhiteSpace(text)) return 0;
        int bestMins = 0;

        // 1. HH:MM:SS string format next to a playtime key
        foreach (Match m in Regex.Matches(text, @"(?:play_?time|time_?played|total_?play_?time|runtime)[""'\s:=]+""?(\d{1,4}):(\d{2}):(\d{2})""?", RegexOptions.IgnoreCase))
        {
            if (int.TryParse(m.Groups[1].Value, out var hh) &&
                int.TryParse(m.Groups[2].Value, out var mm) &&
                int.TryParse(m.Groups[3].Value, out var ss))
            {
                int mins = hh * 60 + mm + (ss >= 30 ? 1 : 0);
                if (mins is > 0 and < 600_000 && mins > bestMins) bestMins = mins;
            }
        }

        // 2. Explicit minutes fields (playtimeMinutes / play_time_mins)
        foreach (Match m in Regex.Matches(text, @"(?:play_?time_?min(?:ute)?s?|minutes_?played)[""'\s:=]+(\d+(?:\.\d+)?)", RegexOptions.IgnoreCase))
        {
            if (double.TryParse(m.Groups[1].Value, System.Globalization.NumberStyles.Float, System.Globalization.CultureInfo.InvariantCulture, out var val))
            {
                int mins = (int)Math.Round(val);
                if (mins is > 0 and < 600_000 && mins > bestMins) bestMins = mins;
            }
        }

        // 3. Explicit seconds / generic playTime fields (most PC/recomp saves store seconds!)
        foreach (Match m in Regex.Matches(text, @"""?(?:play_?time(?:_?sec(?:ond)?s?)?|time_?played|total_?play_?time|seconds_?played|elapsed_?time)""?\s*[:=]\s*(\d+(?:\.\d+)?)", RegexOptions.IgnoreCase))
        {
            if (double.TryParse(m.Groups[1].Value, System.Globalization.NumberStyles.Float, System.Globalization.CultureInfo.InvariantCulture, out var val))
            {
                if (val <= 0) continue;
                // Convert seconds -> minutes (if huge value > 10_000_000 treat as milliseconds)
                double minsD = val > 10_000_000 ? val / 60000.0 : val / 60.0;
                int mins = (int)Math.Round(minsD);
                if (mins is > 0 and < 600_000 && mins > bestMins) bestMins = mins;
            }
        }

        return bestMins;
    }

    private static string NormalizeKey(string raw) =>
        Regex.Replace((raw ?? "").ToLowerInvariant(), @"[^a-z0-9]+", "");

    private void SaveLocked()
    {
        try
        {
            Directory.CreateDirectory(Path.GetDirectoryName(SessionsPath)!);
            File.WriteAllText(SessionsPath, JsonSerializer.Serialize(_sessions, JsonOpts));
        }
        catch { }
    }
}
