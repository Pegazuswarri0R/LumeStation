using System.Text.Json;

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
/// Tracks per-profile gaming sessions and computes the "Meus Números" dashboard
/// (total hours, top most-played games, platform breakdown and session timeline).
/// </summary>
public sealed class PlaytimeStatsService
{
    private static readonly JsonSerializerOptions JsonOpts = new()
    {
        WriteIndented = true,
        PropertyNamingPolicy = JsonNamingPolicy.CamelCase,
        PropertyNameCaseInsensitive = true
    };

    private readonly SettingsStore _store;
    private readonly object _lock = new();
    private List<PlaySessionRecord> _sessions = new();
    private PlaySessionRecord? _activeSession;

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
            _activeSession = new PlaySessionRecord
            {
                Id = Guid.NewGuid().ToString("N")[..10],
                GameId = gameId ?? "",
                GameName = gameName.Trim(),
                Platform = string.IsNullOrWhiteSpace(platform) ? "pc" : platform,
                PlatformLabel = string.IsNullOrWhiteSpace(platformLabel) ? "PC" : platformLabel,
                StartedAt = DateTimeOffset.UtcNow.ToUnixTimeMilliseconds()
            };
        }
    }

    public PlaySessionRecord? RecordSessionEnd()
    {
        PlaySessionRecord? finished;
        lock (_lock)
        {
            if (_activeSession == null) return null;
            finished = _activeSession;
            _activeSession = null;
            finished.EndedAt = DateTimeOffset.UtcNow.ToUnixTimeMilliseconds();
            var mins = (int)Math.Max(1, Math.Round((finished.EndedAt - finished.StartedAt) / 60000.0));
            finished.DurationMinutes = mins;
            _sessions.Insert(0, finished);
            if (_sessions.Count > 250) _sessions = _sessions.Take(250).ToList();
            SaveLocked();
        }
        return finished;
    }

    public PlaytimeStatsOverviewDto BuildOverview(IReadOnlyList<GameItem> catalog, LumePrefs prefs)
    {
        List<PlaySessionRecord> sessionsCopy;
        lock (_lock) { sessionsCopy = _sessions.ToList(); }

        // Sum extra recorded LumeStation session minutes per gameId
        var extraMinsByGame = new Dictionary<string, int>(StringComparer.OrdinalIgnoreCase);
        foreach (var s in sessionsCopy)
        {
            if (string.IsNullOrWhiteSpace(s.GameId)) continue;
            extraMinsByGame[s.GameId] = extraMinsByGame.GetValueOrDefault(s.GameId) + s.DurationMinutes;
        }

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
        int totalSessions = sessionsCopy.Count + prefs.PlayCounts.Values.Sum();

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
