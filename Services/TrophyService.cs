using System.Text.Json;
using System.Xml.Linq;

namespace LumeConsole.Services;

public sealed class TrophyEntryDto
{
    public string Id { get; set; } = "";
    public string Title { get; set; } = "";
    public string Description { get; set; } = "";
    public bool Unlocked { get; set; }
    public long UnlockedAt { get; set; }
    public string Grade { get; set; } = "bronze"; // platinum | gold | silver | bronze
    public double RarityPct { get; set; } = 50;
    public string? IconUrl { get; set; }
}

public sealed class GameTrophiesDto
{
    public string GameId { get; set; } = "";
    public string GameName { get; set; } = "";
    public string Platform { get; set; } = "steam";
    public string PlatformLabel { get; set; } = "Steam";
    public string? CoverUrl { get; set; }
    public int Total { get; set; }
    public int Unlocked { get; set; }
    public int Percent { get; set; }
    public bool HasPlatinum { get; set; }
    public int Gold { get; set; }
    public int Silver { get; set; }
    public int Bronze { get; set; }
    public string Source { get; set; } = "";
    public long UpdatedAt { get; set; }
    public List<TrophyEntryDto> Items { get; set; } = new();
}

public sealed class TrophiesSummaryDto
{
    public int TotalPlatinum { get; set; }
    public int TotalGold { get; set; }
    public int TotalSilver { get; set; }
    public int TotalBronze { get; set; }
    public int TotalUnlocked { get; set; }
    public int TotalAvailable { get; set; }
    public int CompletionPct { get; set; }
    public long LastSyncAt { get; set; }
    public List<GameTrophiesDto> Games { get; set; } = new();
}

/// <summary>
/// Unified trophy/achievement tracker across Steam (public XML + global rarity grades),
/// Xbox PC, RecompLauncher native ports (local trophies/achievements JSON), and Goldberg/GSE saves.
/// Stored per user profile in %APPDATA%\LumeConsole\profiles\<id>\trophies-cache.json.
/// </summary>
public sealed class TrophyService
{
    private static readonly HttpClient Http = CreateHttp();
    private static readonly JsonSerializerOptions JsonOpts = new()
    {
        WriteIndented = true,
        PropertyNamingPolicy = JsonNamingPolicy.CamelCase,
        PropertyNameCaseInsensitive = true
    };

    private readonly SettingsStore _store;
    private TrophiesSummaryDto _summary = new();

    public TrophyService(SettingsStore store)
    {
        _store = store;
        ReloadForActiveProfile();
    }

    private static HttpClient CreateHttp()
    {
        var c = new HttpClient { Timeout = TimeSpan.FromSeconds(10) };
        c.DefaultRequestHeaders.UserAgent.ParseAdd("LumeConsole/1.4");
        return c;
    }

    public void ReloadForActiveProfile()
    {
        try
        {
            if (File.Exists(_store.TrophiesCachePath))
            {
                _summary = JsonSerializer.Deserialize<TrophiesSummaryDto>(File.ReadAllText(_store.TrophiesCachePath), JsonOpts)
                    ?? new TrophiesSummaryDto();
                return;
            }
        }
        catch { }
        _summary = new TrophiesSummaryDto();
    }

    public TrophiesSummaryDto GetSummary() => _summary;

    public async Task<TrophiesSummaryDto> SyncAllAsync(
        IReadOnlyList<GameItem> library,
        StoreAccountsService accounts,
        Action<string, int>? onProgress = null)
    {
        var byGame = _summary.Games.ToDictionary(g => g.GameId, StringComparer.OrdinalIgnoreCase);

        // 1. Steam Achievements (for connected Steam account)
        var accSnap = accounts.GetAccountsSnapshot();
        string? steamId64 = accSnap.TryGetValue("steam", out var steamAcc) && steamAcc.Connected
            ? steamAcc.AccountId
            : null;

        var steamGames = library
            .Where(g => g.Platform == "steam" && !string.IsNullOrWhiteSpace(g.AppId))
            .OrderByDescending(g => g.Installed)
            .ThenByDescending(g => g.PlaytimeMinutes)
            .Take(24)
            .ToList();

        if (!string.IsNullOrWhiteSpace(steamId64) && steamGames.Count > 0)
        {
            for (int i = 0; i < steamGames.Count; i++)
            {
                var g = steamGames[i];
                int pct = (int)((i / (double)steamGames.Count) * 70);
                onProgress?.Invoke($"Sincronizando troféus Steam: {g.Name}...", pct);
                var fetched = await FetchSteamGameTrophiesAsync(steamId64, g);
                if (fetched != null && fetched.Total > 0)
                    byGame[g.Id] = fetched;
            }
        }

        // 2. Local Steam Emulator Saves (Goldberg / GSE)
        onProgress?.Invoke("Verificando conquistas locais (PC / Goldberg / GSE)...", 78);
        ScanLocalJsonAchievements(library, byGame);

        // 3. Recomps local trophy/achievement files
        onProgress?.Invoke("Verificando troféus de Recomps e Xbox PC...", 88);
        ScanRecompAndXboxTrophies(library, byGame);

        // Recompute totals
        var summary = new TrophiesSummaryDto
        {
            LastSyncAt = DateTimeOffset.UtcNow.ToUnixTimeMilliseconds(),
            Games = byGame.Values
                .OrderByDescending(g => g.Unlocked)
                .ThenByDescending(g => g.Percent)
                .ThenBy(g => g.GameName, StringComparer.OrdinalIgnoreCase)
                .ToList()
        };

        foreach (var g in summary.Games)
        {
            if (g.HasPlatinum) summary.TotalPlatinum++;
            summary.TotalGold += g.Gold;
            summary.TotalSilver += g.Silver;
            summary.TotalBronze += g.Bronze;
            summary.TotalUnlocked += g.Unlocked;
            summary.TotalAvailable += g.Total;
        }

        summary.CompletionPct = summary.TotalAvailable > 0
            ? (int)Math.Round(100.0 * summary.TotalUnlocked / summary.TotalAvailable)
            : 0;

        _summary = summary;
        Save();
        onProgress?.Invoke($"Troféus sincronizados ({summary.TotalUnlocked} desbloqueados).", 100);
        return _summary;
    }

    private static async Task<GameTrophiesDto?> FetchSteamGameTrophiesAsync(string steamId64, GameItem game)
    {
        try
        {
            var xmlText = await Http.GetStringAsync($"https://steamcommunity.com/profiles/{steamId64}/stats/{game.AppId}/?xml=1");
            if (!xmlText.Contains("<achievements", StringComparison.OrdinalIgnoreCase))
                return null;

            var rarityMap = await FetchSteamGlobalRarityAsync(game.AppId!);
            var doc = XDocument.Parse(xmlText);
            var nodes = doc.Descendants("achievement").ToList();
            if (nodes.Count == 0) return null;

            var items = new List<TrophyEntryDto>();
            int unlocked = 0, gold = 0, silver = 0, bronze = 0;

            foreach (var n in nodes)
            {
                bool isClosed = n.Attribute("closed")?.Value == "1";
                var apiName = n.Element("apiname")?.Value?.Trim() ?? "";
                var title = n.Element("name")?.Value?.Trim() ?? apiName;
                var desc = n.Element("description")?.Value?.Trim() ?? "";
                var icon = isClosed
                    ? n.Element("iconClosed")?.Value?.Trim()
                    : n.Element("iconOpen")?.Value?.Trim();
                long.TryParse(n.Element("unlockTimestamp")?.Value, out var ts);

                double rarity = rarityMap.TryGetValue(apiName, out var r) ? r : 45.0;
                string grade = ClassifyGrade(rarity);

                if (isClosed)
                {
                    unlocked++;
                    if (grade == "gold") gold++;
                    else if (grade == "silver") silver++;
                    else bronze++;
                }

                items.Add(new TrophyEntryDto
                {
                    Id = apiName,
                    Title = title,
                    Description = desc,
                    Unlocked = isClosed,
                    UnlockedAt = ts * 1000,
                    Grade = grade,
                    RarityPct = Math.Round(rarity, 1),
                    IconUrl = icon
                });
            }

            int total = items.Count;
            int pct = total > 0 ? (int)Math.Round(100.0 * unlocked / total) : 0;

            return new GameTrophiesDto
            {
                GameId = game.Id,
                GameName = game.Name,
                Platform = "steam",
                PlatformLabel = "Steam",
                CoverUrl = game.CoverUrl,
                Total = total,
                Unlocked = unlocked,
                Percent = pct,
                HasPlatinum = total > 0 && unlocked >= total,
                Gold = gold,
                Silver = silver,
                Bronze = bronze,
                Source = "Steam",
                UpdatedAt = DateTimeOffset.UtcNow.ToUnixTimeMilliseconds(),
                Items = items.OrderByDescending(i => i.Unlocked).ThenBy(i => i.RarityPct).ToList()
            };
        }
        catch
        {
            return null;
        }
    }

    private static async Task<Dictionary<string, double>> FetchSteamGlobalRarityAsync(string appId)
    {
        var map = new Dictionary<string, double>(StringComparer.OrdinalIgnoreCase);
        try
        {
            var json = await Http.GetStringAsync($"https://api.steampowered.com/ISteamUserStats/GetGlobalAchievementPercentagesForApp/v0002/?gameid={appId}&format=json");
            using var doc = JsonDocument.Parse(json);
            if (doc.RootElement.TryGetProperty("achievementpercentages", out var ap) &&
                ap.TryGetProperty("achievements", out var arr) &&
                arr.ValueKind == JsonValueKind.Array)
            {
                foreach (var el in arr.EnumerateArray())
                {
                    var name = el.TryGetProperty("name", out var n) ? n.GetString() : null;
                    double pct = 50;
                    if (el.TryGetProperty("percent", out var p))
                    {
                        if (p.ValueKind == JsonValueKind.Number) p.TryGetDouble(out pct);
                        else if (p.ValueKind == JsonValueKind.String) double.TryParse(p.GetString(), System.Globalization.NumberStyles.Any, System.Globalization.CultureInfo.InvariantCulture, out pct);
                    }
                    if (!string.IsNullOrWhiteSpace(name)) map[name] = pct;
                }
            }
        }
        catch { }
        return map;
    }

    private static void ScanLocalJsonAchievements(IReadOnlyList<GameItem> library, Dictionary<string, GameTrophiesDto> byGame)
    {
        var appData = Environment.GetFolderPath(Environment.SpecialFolder.ApplicationData);
        string[] emuRoots =
        [
            Path.Combine(appData, "Goldberg SteamEmu Saves"),
            Path.Combine(appData, "GSE Saves")
        ];

        var byAppId = library
            .Where(g => !string.IsNullOrWhiteSpace(g.AppId))
            .GroupBy(g => g.AppId!, StringComparer.OrdinalIgnoreCase)
            .ToDictionary(grp => grp.Key, grp => grp.First(), StringComparer.OrdinalIgnoreCase);

        foreach (var root in emuRoots)
        {
            if (!Directory.Exists(root)) continue;
            foreach (var dir in Directory.GetDirectories(root))
            {
                var appId = Path.GetFileName(dir);
                var achFile = Path.Combine(dir, "achievements.json");
                if (!File.Exists(achFile)) continue;
                try
                {
                    using var doc = JsonDocument.Parse(File.ReadAllText(achFile));
                    if (doc.RootElement.ValueKind != JsonValueKind.Object) continue;

                    var items = new List<TrophyEntryDto>();
                    int unlocked = 0;
                    foreach (var prop in doc.RootElement.EnumerateObject())
                    {
                        bool earned = prop.Value.TryGetProperty("earned", out var e) && e.GetBoolean();
                        long earnedAt = prop.Value.TryGetProperty("earned_time", out var t) && t.TryGetInt64(out var tv) ? tv * 1000 : 0;
                        if (earned) unlocked++;
                        items.Add(new TrophyEntryDto
                        {
                            Id = prop.Name,
                            Title = prop.Name.Replace('_', ' '),
                            Unlocked = earned,
                            UnlockedAt = earnedAt,
                            Grade = "bronze",
                            RarityPct = 45
                        });
                    }

                    if (items.Count == 0) continue;
                    var game = byAppId.TryGetValue(appId, out var g) ? g : null;
                    var gameId = game?.Id ?? $"local-ach:{appId}";
                    if (byGame.ContainsKey(gameId)) continue;

                    int total = items.Count;
                    byGame[gameId] = new GameTrophiesDto
                    {
                        GameId = gameId,
                        GameName = game?.Name ?? $"PC Game #{appId}",
                        Platform = game?.Platform ?? "custom",
                        PlatformLabel = game?.PlatformLabel ?? "PC Local",
                        CoverUrl = game?.CoverUrl,
                        Total = total,
                        Unlocked = unlocked,
                        Percent = (int)Math.Round(100.0 * unlocked / total),
                        HasPlatinum = total > 0 && unlocked >= total,
                        Bronze = unlocked,
                        Source = "PC Local",
                        UpdatedAt = DateTimeOffset.UtcNow.ToUnixTimeMilliseconds(),
                        Items = items
                    };
                }
                catch { }
            }
        }
    }

    private static void ScanRecompAndXboxTrophies(IReadOnlyList<GameItem> library, Dictionary<string, GameTrophiesDto> byGame)
    {
        foreach (var game in library.Where(g => g.Platform is "recomp" or "xbox" && !string.IsNullOrWhiteSpace(g.InstallDir)))
        {
            if (byGame.ContainsKey(game.Id)) continue;
            try
            {
                if (!Directory.Exists(game.InstallDir)) continue;
                string[] candidateFiles =
                [
                    Path.Combine(game.InstallDir!, "achievements.json"),
                    Path.Combine(game.InstallDir!, "trophies.json"),
                    Path.Combine(game.InstallDir!, "UserData", "trophies.json"),
                    Path.Combine(game.InstallDir!, "saves", "trophies.json")
                ];
                var found = candidateFiles.FirstOrDefault(File.Exists);
                if (found == null) continue;

                using var doc = JsonDocument.Parse(File.ReadAllText(found));
                var items = new List<TrophyEntryDto>();
                int unlocked = 0, gold = 0, silver = 0, bronze = 0;

                if (doc.RootElement.ValueKind == JsonValueKind.Array)
                {
                    foreach (var el in doc.RootElement.EnumerateArray())
                    {
                        var title = el.TryGetProperty("name", out var n) ? n.GetString() :
                                    el.TryGetProperty("title", out var t) ? t.GetString() : null;
                        if (string.IsNullOrWhiteSpace(title)) continue;
                        bool isUnlocked = (el.TryGetProperty("unlocked", out var u) && u.GetBoolean()) ||
                                          (el.TryGetProperty("earned", out var e) && e.GetBoolean());
                        var grade = el.TryGetProperty("grade", out var gr) ? gr.GetString()?.ToLowerInvariant() ?? "bronze" : "bronze";
                        if (isUnlocked)
                        {
                            unlocked++;
                            if (grade == "gold") gold++;
                            else if (grade == "silver") silver++;
                            else bronze++;
                        }
                        items.Add(new TrophyEntryDto
                        {
                            Id = title,
                            Title = title,
                            Description = el.TryGetProperty("description", out var d) ? d.GetString() ?? "" : "",
                            Unlocked = isUnlocked,
                            Grade = grade
                        });
                    }
                }

                if (items.Count > 0)
                {
                    int total = items.Count;
                    byGame[game.Id] = new GameTrophiesDto
                    {
                        GameId = game.Id,
                        GameName = game.Name,
                        Platform = game.Platform,
                        PlatformLabel = game.PlatformLabel,
                        CoverUrl = game.CoverUrl,
                        Total = total,
                        Unlocked = unlocked,
                        Percent = (int)Math.Round(100.0 * unlocked / total),
                        HasPlatinum = total > 0 && unlocked >= total,
                        Gold = gold,
                        Silver = silver,
                        Bronze = bronze,
                        Source = game.Platform == "recomp" ? "Recomp" : "Xbox PC",
                        UpdatedAt = DateTimeOffset.UtcNow.ToUnixTimeMilliseconds(),
                        Items = items
                    };
                }
            }
            catch { }
        }
    }

    private static string ClassifyGrade(double rarityPct)
    {
        if (rarityPct <= 10.0) return "gold";
        if (rarityPct <= 35.0) return "silver";
        return "bronze";
    }

    private void Save()
    {
        try
        {
            File.WriteAllText(_store.TrophiesCachePath, JsonSerializer.Serialize(_summary, JsonOpts));
        }
        catch { }
    }
}
