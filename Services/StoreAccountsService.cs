using System.Text.Json;
using System.Text.RegularExpressions;
using System.Xml.Linq;
using Microsoft.Win32;

namespace LumeConsole.Services;

public sealed class StoreAccountState
{
    public string Store { get; set; } = ""; // steam | xbox | epic | gog | prime
    public bool Connected { get; set; }
    public string DisplayName { get; set; } = "";
    public string? AccountId { get; set; }
    public long LastSyncAt { get; set; }
    public int OwnedCount { get; set; }
}

public sealed class OwnedGameRecord
{
    public string Id { get; set; } = "";
    public string Name { get; set; } = "";
    public string Platform { get; set; } = "";
    public string PlatformLabel { get; set; } = "";
    public string? AppId { get; set; }
    public string? InstallUri { get; set; }
    public string? CoverUrl { get; set; }
    public string? HeroUrl { get; set; }
    public int PlaytimeMinutes { get; set; }
    public long AcquiredAt { get; set; }
}

public sealed class StoreAccountsData
{
    public Dictionary<string, StoreAccountState> Accounts { get; set; } = new(StringComparer.OrdinalIgnoreCase);
    public Dictionary<string, List<OwnedGameRecord>> OwnedByStore { get; set; } = new(StringComparer.OrdinalIgnoreCase);
}

/// <summary>
/// Manages per-store login state, local account detection (Steam loginusers/localconfig, Epic catcache),
/// synced owned-game libraries (including GOG authenticated library & Steam XML/VDF),
/// and store-native install URIs.
/// </summary>
public sealed class StoreAccountsService
{
    private static readonly HttpClient Http = CreateHttp();
    private static readonly JsonSerializerOptions JsonOpts = new()
    {
        WriteIndented = true,
        PropertyNamingPolicy = JsonNamingPolicy.CamelCase,
        PropertyNameCaseInsensitive = true
    };

    private readonly SettingsStore _store;
    private readonly ProfileManager _profiles;
    private StoreAccountsData _data = new();

    public StoreAccountsService(SettingsStore store, ProfileManager profiles)
    {
        _store = store;
        _profiles = profiles;
        ReloadForActiveProfile();
    }

    public void ReloadForActiveProfile()
    {
        _data = new StoreAccountsData();
        Load();
        if (_profiles.ActiveProfile.Id == "default")
        {
            DetectLocalSteamAccountIfUnset();
            DetectLocalEpicAndGogCachesIfUnset();
        }
        MergeLegacyGamePassBackIntoXbox();
        NormalizeXboxLabelsAndAcquiredOrder();
    }

    private void NormalizeXboxLabelsAndAcquiredOrder()
    {
        bool changed = false;
        try
        {
            if (_data.OwnedByStore.TryGetValue("xbox", out var xList))
            {
                foreach (var g in xList)
                {
                    if (!string.Equals(g.PlatformLabel, "XBOX", StringComparison.Ordinal))
                    {
                        g.PlatformLabel = "XBOX";
                        changed = true;
                    }
                }
            }
            if (_data.Accounts.TryGetValue("xbox", out var xAcc) &&
                (string.Equals(xAcc.DisplayName, "Xbox Game Pass", StringComparison.OrdinalIgnoreCase) ||
                 string.Equals(xAcc.DisplayName, "Conta Xbox PC", StringComparison.OrdinalIgnoreCase)))
            {
                xAcc.DisplayName = "XBOX";
                changed = true;
            }
            // Backfill deterministic AcquiredAt order for previously synced stores (preserves Epic reverse-chronological order!)
            foreach (var kv in _data.OwnedByStore)
            {
                if (kv.Value == null || kv.Value.Count == 0) continue;
                long baseTs = _data.Accounts.TryGetValue(kv.Key, out var acc) && acc.LastSyncAt > 0
                    ? acc.LastSyncAt
                    : DateTimeOffset.UtcNow.ToUnixTimeMilliseconds() - 86_400_000L;
                for (int i = 0; i < kv.Value.Count; i++)
                {
                    if (kv.Value[i].AcquiredAt <= 0)
                    {
                        kv.Value[i].AcquiredAt = baseTs - (i * 1000L);
                        changed = true;
                    }
                }
            }
            if (changed) Save();
        }
        catch { }
    }

    private void MergeLegacyGamePassBackIntoXbox()
    {
        try
        {
            if (_data.OwnedByStore.TryGetValue("gamepass", out var gpList) && gpList.Count > 0)
            {
                var existingXbox = _data.OwnedByStore.TryGetValue("xbox", out var xList) ? xList : new List<OwnedGameRecord>();
                var byId = new Dictionary<string, OwnedGameRecord>(StringComparer.OrdinalIgnoreCase);

                foreach (var g in existingXbox)
                {
                    g.Platform = "xbox";
                    g.PlatformLabel = "Xbox Game Pass";
                    byId[g.AppId ?? g.Id] = g;
                }
                foreach (var g in gpList)
                {
                    var pid = g.AppId;
                    var key = pid ?? g.Id;
                    if (byId.ContainsKey(key)) continue;
                    byId[key] = new OwnedGameRecord
                    {
                        Id = !string.IsNullOrWhiteSpace(pid) ? $"xbox-store:{pid.ToLowerInvariant()}" : g.Id,
                        Name = g.Name,
                        Platform = "xbox",
                        PlatformLabel = "XBOX",
                        AppId = pid,
                        InstallUri = g.InstallUri,
                        CoverUrl = g.CoverUrl,
                        HeroUrl = g.HeroUrl,
                        PlaytimeMinutes = g.PlaytimeMinutes
                    };
                }

                var merged = byId.Values.OrderBy(x => x.Name, StringComparer.OrdinalIgnoreCase).ToList();
                _data.OwnedByStore["xbox"] = merged;
                _data.OwnedByStore.Remove("gamepass");
                _data.Accounts.Remove("gamepass");

                var prevName = _data.Accounts.TryGetValue("xbox", out var acc) && !string.IsNullOrWhiteSpace(acc.DisplayName)
                    ? acc.DisplayName
                    : "Xbox Game Pass";
                _data.Accounts["xbox"] = new StoreAccountState
                {
                    Store = "xbox",
                    Connected = true,
                    DisplayName = prevName,
                    LastSyncAt = DateTimeOffset.UtcNow.ToUnixTimeMilliseconds(),
                    OwnedCount = merged.Count
                };
                Save();
            }
        }
        catch { }
    }

    private static HttpClient CreateHttp()
    {
        var c = new HttpClient { Timeout = TimeSpan.FromSeconds(15) };
        c.DefaultRequestHeaders.UserAgent.ParseAdd("LumeConsole/1.3");
        return c;
    }

    public Dictionary<string, StoreAccountState> GetAccountsSnapshot()
    {
        string[] stores = ["steam", "xbox", "epic", "gog", "prime", "ea"];
        var map = new Dictionary<string, StoreAccountState>(StringComparer.OrdinalIgnoreCase);
        foreach (var s in stores)
        {
            if (_data.Accounts.TryGetValue(s, out var acc))
            {
                acc.OwnedCount = _data.OwnedByStore.TryGetValue(s, out var list) ? list.Count : 0;
                map[s] = acc;
            }
            else
            {
                map[s] = new StoreAccountState { Store = s, Connected = false };
            }
        }
        return map;
    }

    public List<OwnedGameRecord> GetAllOwnedGames()
    {
        var all = new List<OwnedGameRecord>();
        foreach (var kv in _data.OwnedByStore)
            if (_data.Accounts.TryGetValue(kv.Key, out var acc) && acc.Connected)
                all.AddRange(kv.Value);
        return all;
    }

    public static (string LoginUrl, string Title) GetLoginInfo(string store) => store.ToLowerInvariant() switch
    {
        "steam" => ("https://steamcommunity.com/login/home/?goto=my/games/?tab=all", "Login — Steam"),
        "xbox" => ("https://www.xbox.com/pt-BR/play", "Login — XBOX"),
        "epic" => ("https://accounts.epicgames.com/account/transactions/purchases?lang=pt-BR", "Login — Epic Games"),
        "gog" => ("https://auth.gog.com/auth?client_id=46899977096215655&redirect_uri=https%3A%2F%2Fembed.gog.com%2Fon_login_success%3Forigin%3Dclient&response_type=code&layout=client2", "Login — GOG Galaxy"),
        "prime" => ("https://gaming.amazon.com/home", "Login — Prime Gaming / Amazon Luna"),
        "ea" => ("https://myaccount.ea.com/cp-ui/aboutme/index", "Login — EA App"),
        _ => ("https://steamcommunity.com/login/home/?goto=my/games/?tab=all", "Login")
    };

    public void SaveAccountSync(string store, string displayName, string? accountId, List<OwnedGameRecord> ownedGames)
    {
        var key = store.ToLowerInvariant();
        var now = DateTimeOffset.UtcNow.ToUnixTimeMilliseconds();

        // Preserve existing AcquiredAt timestamps so newly acquired/redeemed games ALWAYS rise to the top!
        var prevTsById = new Dictionary<string, long>(StringComparer.OrdinalIgnoreCase);
        if (_data.OwnedByStore.TryGetValue(key, out var prevList))
        {
            foreach (var p in prevList)
            {
                if (p.AcquiredAt > 0 && !string.IsNullOrWhiteSpace(p.Id))
                    prevTsById[p.Id] = p.AcquiredAt;
            }
        }
        for (int i = 0; i < ownedGames.Count; i++)
        {
            var g = ownedGames[i];
            if (g.AcquiredAt <= 0)
            {
                if (!string.IsNullOrWhiteSpace(g.Id) && prevTsById.TryGetValue(g.Id, out var oldTs))
                    g.AcquiredAt = oldTs;
                else
                    g.AcquiredAt = now - (i * 1000L);
            }
        }

        _data.Accounts[key] = new StoreAccountState
        {
            Store = key,
            Connected = true,
            DisplayName = string.IsNullOrWhiteSpace(displayName) ? $"Conta {key.ToUpperInvariant()}" : displayName.Trim(),
            AccountId = accountId,
            LastSyncAt = now,
            OwnedCount = ownedGames.Count
        };
        _data.OwnedByStore[key] = ownedGames;
        Save();
    }

    public void Disconnect(string store)
    {
        var key = store.ToLowerInvariant();
        _data.Accounts[key] = new StoreAccountState { Store = key, Connected = false };
        _data.OwnedByStore.Remove(key);
        Save();
    }

    /// <summary>
    /// Syncs owned Steam games from: (1) Steam Community public XML profile (if SteamID64 is known),
    /// (2) previously synced web-session Steam games (never wiped on offline refresh),
    /// and (3) local Steam userdata/*/config/localconfig.vdf ("apps" block) + appcache/librarycache.
    /// </summary>
    public async Task<(bool Ok, string Message, int Count)> SyncSteamOwnedAsync(string? steamId64Override = null, string? displayNameOverride = null)
    {
        var (detectedId, detectedName) = ReadLocalSteamUser();
        var steamId64 = !string.IsNullOrWhiteSpace(steamId64Override) ? steamId64Override : detectedId;
        var persona = !string.IsNullOrWhiteSpace(displayNameOverride) ? displayNameOverride : detectedName;

        var ownedMap = new Dictionary<string, OwnedGameRecord>(StringComparer.OrdinalIgnoreCase);

        // Preserve any previously synced Steam web-session games so clicking ↻ never shrinks the library
        if (_data.OwnedByStore.TryGetValue("steam", out var prevSteam))
        {
            foreach (var g in prevSteam)
                if (!string.IsNullOrWhiteSpace(g.AppId))
                    ownedMap[g.AppId] = g;
        }

        // 1. Try Steam Community XML games feed (gives full titles + playtime + owned non-installed games when public)
        if (!string.IsNullOrWhiteSpace(steamId64))
        {
            try
            {
                var xmlText = await Http.GetStringAsync($"https://steamcommunity.com/profiles/{steamId64}/games/?tab=all&xml=1");
                if (xmlText.Contains("<gamesList", StringComparison.OrdinalIgnoreCase))
                {
                    var doc = XDocument.Parse(xmlText);
                    var xmlPersona = doc.Root?.Element("steamID")?.Value?.Trim();
                    if (!string.IsNullOrWhiteSpace(xmlPersona)) persona = xmlPersona;

                    foreach (var g in doc.Descendants("game"))
                    {
                        var appId = g.Element("appID")?.Value?.Trim();
                        var name = g.Element("name")?.Value?.Trim();
                        if (string.IsNullOrWhiteSpace(appId) || string.IsNullOrWhiteSpace(name)) continue;

                        int mins = 0;
                        var hrsStr = g.Element("hoursOnRecord")?.Value?.Replace(",", "");
                        if (double.TryParse(hrsStr, System.Globalization.NumberStyles.Any, System.Globalization.CultureInfo.InvariantCulture, out var hrs))
                            mins = (int)Math.Round(hrs * 60);

                        ownedMap[appId] = BuildSteamOwnedRecord(appId, name, mins);
                    }
                }
            }
            catch { }
        }

        // 2. Read ALL local Steam AppIDs (localconfig.vdf "apps" section + appcache/librarycache) — NO 80-game cap!
        var localAppIds = ReadLocalSteamOwnedAppIds();
        var missingIds = localAppIds
            .Where(x => !ownedMap.ContainsKey(x.AppId))
            .OrderByDescending(x => x.Playtime)
            .ToList();

        if (missingIds.Count > 0)
        {
            var resolved = await ResolveSteamAppIdsAsync(missingIds.Select(x => x.AppId).ToList());
            foreach (var (appId, playtime) in missingIds)
            {
                if (!resolved.TryGetValue(appId, out var info)) continue;
                if (!info.IsGame) continue;
                ownedMap[appId] = BuildSteamOwnedRecord(appId, info.Name, playtime);
            }
        }

        if (string.IsNullOrWhiteSpace(persona) && string.IsNullOrWhiteSpace(steamId64) && ownedMap.Count == 0)
            return (false, "Nenhuma conta Steam detectada. Faça login na janela da Steam.", 0);

        var list = ownedMap.Values.OrderBy(x => x.Name, StringComparer.OrdinalIgnoreCase).ToList();
        SaveAccountSync("steam", persona ?? "Conta Steam", steamId64, list);
        return (true, $"Steam sincronizada ({list.Count} jogos na conta).", list.Count);
    }

    public static OwnedGameRecord BuildSteamOwnedRecord(string appId, string name, int playtimeMinutes = 0) => new()
    {
        Id = $"steam:{appId}",
        Name = name,
        Platform = "steam",
        PlatformLabel = "Steam",
        AppId = appId,
        InstallUri = $"steam://install/{appId}",
        CoverUrl = $"https://shared.fastly.steamstatic.com/store_item_assets/steam/apps/{appId}/library_600x900.jpg",
        HeroUrl = $"https://shared.fastly.steamstatic.com/store_item_assets/steam/apps/{appId}/library_hero.jpg",
        PlaytimeMinutes = playtimeMinutes
    };

    public sealed class SteamAppMeta
    {
        public string Name { get; set; } = "";
        public bool IsGame { get; set; } = true;
    }

    /// <summary>
    /// Resolves Steam AppIDs -> (Name, IsGame) using a persistent disk cache + parallel store API lookups
    /// so 400+ games resolve cleanly once and are instant afterwards.
    /// </summary>
    public async Task<Dictionary<string, SteamAppMeta>> ResolveSteamAppIdsAsync(List<string> appIds, Action<int, int>? onProgress = null)
    {
        var cachePath = Path.Combine(_store.DataDir, "steam-appnames-cache.json");
        var cache = new Dictionary<string, SteamAppMeta>(StringComparer.OrdinalIgnoreCase);
        try
        {
            if (File.Exists(cachePath))
                cache = JsonSerializer.Deserialize<Dictionary<string, SteamAppMeta>>(File.ReadAllText(cachePath), JsonOpts) ?? cache;
        }
        catch { }

        var toFetch = appIds.Where(id => !string.IsNullOrWhiteSpace(id) && !cache.ContainsKey(id)).Distinct().ToList();
        if (toFetch.Count > 0)
        {
            using var sem = new SemaphoreSlim(6);
            int done = 0;
            bool dirty = false;
            var cacheLock = new object();

            var tasks = toFetch.Select(async appId =>
            {
                await sem.WaitAsync();
                try
                {
                    var meta = await FetchSteamAppMetaAsync(appId);
                    if (meta != null)
                    {
                        lock (cacheLock)
                        {
                            cache[appId] = meta;
                            dirty = true;
                        }
                    }
                }
                finally
                {
                    var cur = Interlocked.Increment(ref done);
                    onProgress?.Invoke(cur, toFetch.Count);
                    sem.Release();
                }
            });

            await Task.WhenAll(tasks);

            if (dirty)
            {
                try { File.WriteAllText(cachePath, JsonSerializer.Serialize(cache, JsonOpts)); } catch { }
            }
        }

        var result = new Dictionary<string, SteamAppMeta>(StringComparer.OrdinalIgnoreCase);
        foreach (var id in appIds)
        {
            if (cache.TryGetValue(id, out var m) && !string.IsNullOrWhiteSpace(m.Name))
                result[id] = m;
        }
        return result;
    }

    /// <summary>
    /// Reads locally cached Epic Games owned catalog from catcache.bin (base64 JSON) when available,
    /// and merges any owned titles discovered from the authenticated Epic web session.
    /// </summary>
    public (bool Ok, string Message, int Count) SyncEpicLocalCatalog(string? displayName = null, List<OwnedGameRecord>? extraSessionGames = null)
    {
        var list = new List<OwnedGameRecord>();
        var seenTitles = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        var catPath = @"C:\ProgramData\Epic\EpicGamesLauncher\Data\Catalog\catcache.bin";
        if (File.Exists(catPath))
        {
            try
            {
                var raw = File.ReadAllText(catPath).Trim();
                var jsonBytes = Convert.FromBase64String(raw);
                using var doc = JsonDocument.Parse(jsonBytes);
                if (doc.RootElement.ValueKind == JsonValueKind.Array)
                {
                    var seen = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
                    foreach (var el in doc.RootElement.EnumerateArray())
                    {
                        var title = el.TryGetProperty("title", out var t) ? t.GetString() : null;
                        var appName = el.TryGetProperty("appName", out var a) ? a.GetString() : null;
                        if (string.IsNullOrWhiteSpace(appName) &&
                            el.TryGetProperty("releaseInfo", out var ri) &&
                            ri.ValueKind == JsonValueKind.Array && ri.GetArrayLength() > 0 &&
                            ri[0].TryGetProperty("appId", out var aid))
                        {
                            appName = aid.GetString();
                        }

                        var ns = el.TryGetProperty("namespace", out var nEl) ? nEl.GetString() : null;
                        var itemId = el.TryGetProperty("id", out var idEl) ? idEl.GetString() : null;
                        if (string.IsNullOrWhiteSpace(title) || string.IsNullOrWhiteSpace(appName)) continue;

                        // Filter out DLC/addons
                        bool isGame = true;
                        if (el.TryGetProperty("categories", out var cats) && cats.ValueKind == JsonValueKind.Array)
                        {
                            isGame = cats.EnumerateArray().Any(c =>
                                c.TryGetProperty("path", out var p) &&
                                string.Equals(p.GetString(), "games", StringComparison.OrdinalIgnoreCase));
                        }
                        if (!isGame || !seen.Add(appName)) continue;

                        string? cover = null;
                        string? hero = null;
                        if (el.TryGetProperty("keyImages", out var imgs) && imgs.ValueKind == JsonValueKind.Array)
                        {
                            foreach (var img in imgs.EnumerateArray())
                            {
                                var type = img.TryGetProperty("type", out var tp) ? tp.GetString() ?? "" : "";
                                var url = img.TryGetProperty("url", out var u) ? u.GetString() : null;
                                if (string.IsNullOrWhiteSpace(url)) continue;
                                if (cover == null && (type.Contains("Tall", StringComparison.OrdinalIgnoreCase) || type.Contains("Box", StringComparison.OrdinalIgnoreCase)))
                                    cover = url;
                                if (hero == null && (type.Contains("Wide", StringComparison.OrdinalIgnoreCase) || type.Contains("Landscape", StringComparison.OrdinalIgnoreCase)))
                                    hero = url;
                            }
                        }

                        var installUri = !string.IsNullOrWhiteSpace(ns) && !string.IsNullOrWhiteSpace(itemId)
                            ? $"com.epicgames.launcher://apps/{ns}%3A{itemId}%3A{appName}?action=install"
                            : $"com.epicgames.launcher://apps/{appName}?action=install";

                        seenTitles.Add(title.Trim());
                        list.Add(new OwnedGameRecord
                        {
                            Id = $"epic:{appName}",
                            Name = title.Trim(),
                            Platform = "epic",
                            PlatformLabel = "Epic Games",
                            AppId = appName,
                            InstallUri = installUri,
                            CoverUrl = cover ?? hero,
                            HeroUrl = hero ?? cover
                        });
                    }
                }
            }
            catch { }
        }

        // Also check Heroic Games Launcher / Legendary local Epic library cache
        string[] heroicEpicCaches =
        {
            Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.ApplicationData), "heroic", "store_cache", "legendary_library.json")
        };
        foreach (var hc in heroicEpicCaches)
        {
            if (!File.Exists(hc)) continue;
            try
            {
                using var doc = JsonDocument.Parse(File.ReadAllText(hc));
                if (doc.RootElement.TryGetProperty("library", out var arr) && arr.ValueKind == JsonValueKind.Array)
                {
                    foreach (var el in arr.EnumerateArray())
                    {
                        var title = el.TryGetProperty("title", out var t) ? t.GetString()?.Trim() : null;
                        var appName = el.TryGetProperty("app_name", out var an) ? an.GetString()?.Trim() : null;
                        var cover = el.TryGetProperty("art_square", out var asq) ? asq.GetString() : (el.TryGetProperty("art_cover", out var ac) ? ac.GetString() : null);
                        var hero = el.TryGetProperty("art_cover", out var ah) ? ah.GetString() : cover;
                        if (string.IsNullOrWhiteSpace(title) || string.IsNullOrWhiteSpace(appName)) continue;
                        if (!seenTitles.Add(title)) continue;
                        list.Add(new OwnedGameRecord
                        {
                            Id = $"epic:{appName}",
                            Name = title,
                            Platform = "epic",
                            PlatformLabel = "Epic Games",
                            AppId = appName,
                            InstallUri = $"com.epicgames.launcher://apps/{appName}?action=install",
                            CoverUrl = cover,
                            HeroUrl = hero
                        });
                    }
                }
            }
            catch { }
        }

        if (extraSessionGames != null)
        {
            foreach (var g in extraSessionGames)
            {
                if (!string.IsNullOrWhiteSpace(g.Name) && seenTitles.Add(g.Name.Trim()))
                    list.Add(g);
            }
        }
        else if (list.Count == 0 && _data.OwnedByStore.TryGetValue("epic", out var prevOwned) && prevOwned.Count > 0)
        {
            // Never wipe previously synced Epic web-session games when local catcache.bin is absent
            list.AddRange(prevOwned);
        }

        var existingName = _data.Accounts.TryGetValue("epic", out var prev) ? prev.DisplayName : null;
        SaveAccountSync("epic", displayName ?? existingName ?? "Conta Epic Games", null, list);
        return (list.Count > 0, list.Count > 0
            ? $"Epic Games sincronizada ({list.Count} jogos na conta)."
            : "Nenhum cache local da Epic encontrado. Clique em 'Conta / Sincronizar' para conectar sua conta Epic.", list.Count);
    }

    /// <summary>
    /// Reads locally cached GOG Galaxy library from Heroic (gog_library.json) or GOG Galaxy 2.0 SQLite DB
    /// (safe read-shared binary JSON piece scan — works even while GOG Galaxy is open, zero native DLL needed!).
    /// </summary>
    public (bool Ok, string Message, int Count) SyncGogLocalCatalog(string? displayName = null, List<OwnedGameRecord>? extraSessionGames = null)
    {
        var list = new List<OwnedGameRecord>();
        var seenIds = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        var seenTitles = new HashSet<string>(StringComparer.OrdinalIgnoreCase);

        void AddGog(string id, string title, string? cover, string? hero)
        {
            var clean = (title ?? "").Trim();
            if (clean.Length < 2 || clean.Length > 110) return;
            if (!seenIds.Add(id) || !seenTitles.Add(clean)) return;
            list.Add(new OwnedGameRecord
            {
                Id = $"gog:{id}",
                Name = clean,
                Platform = "gog",
                PlatformLabel = "GOG Galaxy",
                AppId = id,
                InstallUri = $"goggalaxy://openGameView/{id}",
                CoverUrl = string.IsNullOrWhiteSpace(cover) ? null : cover,
                HeroUrl = string.IsNullOrWhiteSpace(hero) ? (string.IsNullOrWhiteSpace(cover) ? null : cover) : hero
            });
        }

        // 1. Heroic GOG store_cache/gog_library.json
        var heroicGogCache = Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.ApplicationData), "heroic", "store_cache", "gog_library.json");
        if (File.Exists(heroicGogCache))
        {
            try
            {
                using var doc = JsonDocument.Parse(File.ReadAllText(heroicGogCache));
                if (doc.RootElement.TryGetProperty("games", out var arr) && arr.ValueKind == JsonValueKind.Array)
                {
                    foreach (var el in arr.EnumerateArray())
                    {
                        var id = el.TryGetProperty("app_name", out var a) ? a.GetString() : null;
                        var title = el.TryGetProperty("title", out var t) ? t.GetString() : null;
                        var cover = el.TryGetProperty("art_square", out var asq) ? asq.GetString() : (el.TryGetProperty("art_cover", out var ac) ? ac.GetString() : null);
                        var hero = el.TryGetProperty("art_cover", out var ah) ? ah.GetString() : cover;
                        if (!string.IsNullOrWhiteSpace(id) && !string.IsNullOrWhiteSpace(title))
                            AddGog(id, title, cover, hero);
                    }
                }
            }
            catch { }
        }

        // 2. GOG Galaxy 2.0 local DB (C:\ProgramData\GOG.com\Galaxy\storage\galaxy-2.0.db)
        // Extracts owned gog_<id> JSON title pieces cleanly via FileShare.ReadWrite without locking Galaxy!
        var galaxyDb = @"C:\ProgramData\GOG.com\Galaxy\storage\galaxy-2.0.db";
        if (File.Exists(galaxyDb))
        {
            try
            {
                using var fs = new FileStream(galaxyDb, FileMode.Open, FileAccess.Read, FileShare.ReadWrite);
                var len = (int)Math.Min(fs.Length, 48 * 1024 * 1024);
                var bytes = new byte[len];
                int read = fs.Read(bytes, 0, len);
                var text = System.Text.Encoding.UTF8.GetString(bytes, 0, read);

                // Match GOG Galaxy 2.0 GamePieces rows containing gog_<numericId> near {"title":"..."}
                foreach (Match m in Regex.Matches(text, @"gog_(\d{8,12})[^\r\n\{\}]{0,120}\{""title"":""([^""\\]{2,95})"""))
                {
                    var gid = m.Groups[1].Value;
                    var title = m.Groups[2].Value;
                    if (Regex.IsMatch(title, @"^(soundtrack|wallpaper|avatar|manual|artbook|bonus content|dlc)\b", RegexOptions.IgnoreCase))
                        continue;
                    AddGog(gid, title, null, null);
                }
            }
            catch { }
        }

        if (extraSessionGames != null)
        {
            foreach (var g in extraSessionGames)
                AddGog(g.AppId ?? g.Id.Replace("gog:", ""), g.Name, g.CoverUrl, g.HeroUrl);
        }
        else if (list.Count == 0 && _data.OwnedByStore.TryGetValue("gog", out var prevOwned) && prevOwned.Count > 0)
        {
            list.AddRange(prevOwned);
        }

        if (list.Count == 0)
            return (false, "Nenhum cache local do GOG Galaxy encontrado. Clique em 'Conta / Sincronizar' para conectar sua conta GOG.", 0);

        var existingName = _data.Accounts.TryGetValue("gog", out var prev) ? prev.DisplayName : null;
        SaveAccountSync("gog", displayName ?? existingName ?? "Conta GOG", null, list);
        return (true, $"GOG Galaxy sincronizada ({list.Count} jogos na conta).", list.Count);
    }

    private void DetectLocalEpicAndGogCachesIfUnset()
    {
        try
        {
            bool hasEpicOwned = _data.OwnedByStore.TryGetValue("epic", out var el) && el.Count > 0;
            if (!hasEpicOwned &&
                (File.Exists(@"C:\ProgramData\Epic\EpicGamesLauncher\Data\Catalog\catcache.bin") ||
                 File.Exists(Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.ApplicationData), "heroic", "store_cache", "legendary_library.json"))))
            {
                SyncEpicLocalCatalog();
            }
        }
        catch { }

        try
        {
            bool hasGogOwned = _data.OwnedByStore.TryGetValue("gog", out var gl) && gl.Count > 0;
            if (!hasGogOwned &&
                (File.Exists(@"C:\ProgramData\GOG.com\Galaxy\storage\galaxy-2.0.db") ||
                 File.Exists(Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.ApplicationData), "heroic", "store_cache", "gog_library.json"))))
            {
                SyncGogLocalCatalog();
            }
        }
        catch { }
    }

    // ─────────────────────────── XBOX PC / GAME PASS + MICROSOFT DISPLAYCATALOG SYNC ───────────────────────────

    private const string XboxPcGamePassSigl = "fdd9e2a7-0fee-49f6-ad69-4354098401ff";
    private const string XboxEaPlayPcSigl = "b8900d09-a491-44cc-916e-32b5acae621b";

    public sealed class XboxCatalogMeta
    {
        public string ProductId { get; set; } = "";
        public string Title { get; set; } = "";
        public string? CoverUrl { get; set; }
        public string? HeroUrl { get; set; }
    }

    /// <summary>
    /// Syncs the user's Xbox PC / Game Pass library by combining:
    /// (1) games & ProductIds passively/actively captured from the authenticated xbox.com/play session (owned + Game Pass),
    /// (2) previously synced Xbox games (preserved on quick ↻ refresh),
    /// (3) official Microsoft PC Game Pass + EA Play PC SIGL catalogs hydrated via displaycatalog.mp.microsoft.com with disk cache.
    /// <summary>
    /// Syncs the unified Xbox Game Pass library (captured session titles + official Microsoft PC Game Pass & EA Play PC catalog).
    /// </summary>
    public async Task<(bool Ok, string Message, int Count)> SyncXboxCatalogAsync(
        string? displayNameOverride = null,
        List<OwnedGameRecord>? extraSessionGames = null,
        bool includePcGamePass = true,
        Action<int, int>? onProgress = null)
    {
        var byProductId = new Dictionary<string, OwnedGameRecord>(StringComparer.OrdinalIgnoreCase);
        var byNormTitle = new Dictionary<string, OwnedGameRecord>(StringComparer.OrdinalIgnoreCase);
        var idsToHydrate = new HashSet<string>(StringComparer.OrdinalIgnoreCase);

        static string NormXboxTitle(string s) =>
            Regex.Replace((s ?? "").ToLowerInvariant(), @"[^a-z0-9]+", "");

        void MergeGame(OwnedGameRecord g)
        {
            if (string.IsNullOrWhiteSpace(g.Name) && string.IsNullOrWhiteSpace(g.AppId)) return;
            var pid = !string.IsNullOrWhiteSpace(g.AppId) && Regex.IsMatch(g.AppId.Trim(), @"^[A-Z0-9]{12}$", RegexOptions.IgnoreCase)
                ? g.AppId.Trim().ToUpperInvariant()
                : null;

            g.Platform = "xbox";
            g.PlatformLabel = "XBOX";

            if (pid != null)
            {
                g.AppId = pid;
                g.Id = $"xbox-store:{pid.ToLowerInvariant()}";
                if (string.IsNullOrWhiteSpace(g.InstallUri) || g.InstallUri.Equals("xbox://", StringComparison.OrdinalIgnoreCase))
                    g.InstallUri = $"msxbox://game/?productId={pid}";
                if (string.IsNullOrWhiteSpace(g.Name) || string.IsNullOrWhiteSpace(g.CoverUrl))
                    idsToHydrate.Add(pid);

                if (byProductId.TryGetValue(pid, out var ex))
                {
                    if (string.IsNullOrWhiteSpace(ex.Name) && !string.IsNullOrWhiteSpace(g.Name)) ex.Name = g.Name;
                    if (string.IsNullOrWhiteSpace(ex.CoverUrl) && !string.IsNullOrWhiteSpace(g.CoverUrl)) ex.CoverUrl = g.CoverUrl;
                    if (string.IsNullOrWhiteSpace(ex.HeroUrl) && !string.IsNullOrWhiteSpace(g.HeroUrl)) ex.HeroUrl = g.HeroUrl;
                    return;
                }
                byProductId[pid] = g;
                if (!string.IsNullOrWhiteSpace(g.Name))
                    byNormTitle[NormXboxTitle(g.Name)] = g;
                return;
            }

            var norm = NormXboxTitle(g.Name);
            if (string.IsNullOrWhiteSpace(norm)) return;
            if (!byNormTitle.ContainsKey(norm))
                byNormTitle[norm] = g;
        }

        if (_data.OwnedByStore.TryGetValue("xbox", out var prevXbox))
            foreach (var g in prevXbox) MergeGame(g);

        if (extraSessionGames != null)
            foreach (var g in extraSessionGames) MergeGame(g);

        if (includePcGamePass)
        {
            var siglIds = await FetchXboxSiglProductIdsAsync([XboxPcGamePassSigl, XboxEaPlayPcSigl]);
            foreach (var pid in siglIds) idsToHydrate.Add(pid);
        }

        if (idsToHydrate.Count > 0)
        {
            var hydrated = await ResolveXboxProductIdsAsync(idsToHydrate.ToList(), onProgress);
            foreach (var meta in hydrated.Values)
            {
                if (string.IsNullOrWhiteSpace(meta.Title)) continue;
                var rec = new OwnedGameRecord
                {
                    Id = $"xbox-store:{meta.ProductId.ToLowerInvariant()}",
                    Name = meta.Title.Trim(),
                    Platform = "xbox",
                    PlatformLabel = "XBOX",
                    AppId = meta.ProductId,
                    InstallUri = $"msxbox://game/?productId={meta.ProductId}",
                    CoverUrl = meta.CoverUrl ?? meta.HeroUrl,
                    HeroUrl = meta.HeroUrl ?? meta.CoverUrl
                };
                var norm = NormXboxTitle(rec.Name);
                byProductId[meta.ProductId] = rec;
                if (!string.IsNullOrWhiteSpace(norm)) byNormTitle[norm] = rec;
            }
        }

        var finalByNorm = new Dictionary<string, OwnedGameRecord>(StringComparer.OrdinalIgnoreCase);
        foreach (var g in byProductId.Values)
            if (!string.IsNullOrWhiteSpace(g.Name)) finalByNorm[NormXboxTitle(g.Name)] = g;
        foreach (var g in byNormTitle.Values)
            if (!string.IsNullOrWhiteSpace(g.Name) && !finalByNorm.ContainsKey(NormXboxTitle(g.Name)))
                finalByNorm[NormXboxTitle(g.Name)] = g;

        var finalList = finalByNorm.Values.OrderBy(x => x.Name, StringComparer.OrdinalIgnoreCase).ToList();
        var existingName = _data.Accounts.TryGetValue("xbox", out var prevAcc) ? prevAcc.DisplayName : null;
        var chosenName = !string.IsNullOrWhiteSpace(displayNameOverride) &&
                         !displayNameOverride.Equals("Conta Xbox PC", StringComparison.OrdinalIgnoreCase)
            ? displayNameOverride.Trim()
            : (!string.IsNullOrWhiteSpace(existingName) ? existingName : "XBOX");

        SaveAccountSync("xbox", chosenName, null, finalList);
        return (finalList.Count > 0, $"XBOX sincronizado como {chosenName} ({finalList.Count} jogos prontos para instalar)!", finalList.Count);
    }

    private static async Task<List<string>> FetchXboxSiglProductIdsAsync(string[] siglIds)
    {
        var all = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        foreach (var sigl in siglIds)
        {
            try
            {
                var url = $"https://catalog.gamepass.com/sigls/v2?id={sigl}&language=pt-br&market=BR";
                var json = await Http.GetStringAsync(url);
                using var doc = JsonDocument.Parse(json);
                if (doc.RootElement.ValueKind != JsonValueKind.Array) continue;
                foreach (var el in doc.RootElement.EnumerateArray())
                {
                    if (el.TryGetProperty("id", out var idEl))
                    {
                        var id = idEl.GetString()?.Trim();
                        if (!string.IsNullOrWhiteSpace(id) && Regex.IsMatch(id, @"^[A-Z0-9]{12}$", RegexOptions.IgnoreCase))
                            all.Add(id.ToUpperInvariant());
                    }
                }
            }
            catch { }
        }
        return all.ToList();
    }

    public async Task<Dictionary<string, XboxCatalogMeta>> ResolveXboxProductIdsAsync(
        List<string> productIds,
        Action<int, int>? onProgress = null)
    {
        var cachePath = Path.Combine(_store.DataDir, "xbox-catalog-cache.json");
        var cache = new Dictionary<string, XboxCatalogMeta>(StringComparer.OrdinalIgnoreCase);
        try
        {
            if (File.Exists(cachePath))
                cache = JsonSerializer.Deserialize<Dictionary<string, XboxCatalogMeta>>(File.ReadAllText(cachePath), JsonOpts) ?? cache;
        }
        catch { }

        var toFetch = productIds
            .Where(id => !string.IsNullOrWhiteSpace(id) && !cache.ContainsKey(id))
            .Distinct(StringComparer.OrdinalIgnoreCase)
            .ToList();

        if (toFetch.Count > 0)
        {
            // Batch 20 ProductIds per DisplayCatalog call (5 concurrent requests -> ~550 games in ~2.5s!)
            var batches = new List<List<string>>();
            for (int i = 0; i < toFetch.Count; i += 20)
                batches.Add(toFetch.Skip(i).Take(20).ToList());

            using var sem = new SemaphoreSlim(5);
            int done = 0;
            bool dirty = false;
            var cacheLock = new object();

            var tasks = batches.Select(async batch =>
            {
                await sem.WaitAsync();
                try
                {
                    var fetched = await FetchDisplayCatalogBatchAsync(batch);
                    if (fetched.Count > 0)
                    {
                        lock (cacheLock)
                        {
                            foreach (var kv in fetched)
                            {
                                cache[kv.Key] = kv.Value;
                                dirty = true;
                            }
                        }
                    }
                }
                finally
                {
                    var cur = Interlocked.Add(ref done, batch.Count);
                    onProgress?.Invoke(Math.Min(cur, toFetch.Count), toFetch.Count);
                    sem.Release();
                }
            });

            await Task.WhenAll(tasks);

            if (dirty)
            {
                try { File.WriteAllText(cachePath, JsonSerializer.Serialize(cache, JsonOpts)); } catch { }
            }
        }

        var result = new Dictionary<string, XboxCatalogMeta>(StringComparer.OrdinalIgnoreCase);
        foreach (var id in productIds)
        {
            if (cache.TryGetValue(id, out var meta) && !string.IsNullOrWhiteSpace(meta.Title))
                result[id] = meta;
        }
        return result;
    }

    private static string? NormalizeMicrosoftImg(string? uri)
    {
        if (string.IsNullOrWhiteSpace(uri)) return null;
        var u = uri.Trim();
        if (u.StartsWith("//")) u = "https:" + u;
        return u;
    }

    private static async Task<Dictionary<string, XboxCatalogMeta>> FetchDisplayCatalogBatchAsync(List<string> batch)
    {
        var map = new Dictionary<string, XboxCatalogMeta>(StringComparer.OrdinalIgnoreCase);
        try
        {
            var bigIds = string.Join(",", batch);
            var url = $"https://displaycatalog.mp.microsoft.com/v7.0/products?bigIds={Uri.EscapeDataString(bigIds)}&market=BR&languages=pt-br,en-us&MS-CV=DGU1mcuYo0WMMp+F.1";
            var json = await Http.GetStringAsync(url);
            using var doc = JsonDocument.Parse(json);
            if (!doc.RootElement.TryGetProperty("Products", out var prods) || prods.ValueKind != JsonValueKind.Array)
                return map;

            foreach (var prod in prods.EnumerateArray())
            {
                var pid = prod.TryGetProperty("ProductId", out var pidEl) ? pidEl.GetString()?.Trim().ToUpperInvariant() : null;
                if (string.IsNullOrWhiteSpace(pid)) continue;
                if (!prod.TryGetProperty("LocalizedProperties", out var lps) || lps.ValueKind != JsonValueKind.Array || lps.GetArrayLength() == 0)
                    continue;

                var lp = lps[0];
                var title = lp.TryGetProperty("ProductTitle", out var tEl) ? tEl.GetString()?.Trim() : null;
                if (string.IsNullOrWhiteSpace(title)) continue;

                string? poster = null, boxArt = null, tile = null, superHero = null, titledHero = null, brandedKey = null;
                if (lp.TryGetProperty("Images", out var imgs) && imgs.ValueKind == JsonValueKind.Array)
                {
                    foreach (var img in imgs.EnumerateArray())
                    {
                        var purpose = img.TryGetProperty("ImagePurpose", out var pEl) ? pEl.GetString() ?? "" : "";
                        var uri = img.TryGetProperty("Uri", out var uEl) ? NormalizeMicrosoftImg(uEl.GetString()) : null;
                        if (string.IsNullOrWhiteSpace(uri)) continue;

                        if (purpose.Equals("Poster", StringComparison.OrdinalIgnoreCase)) poster ??= uri;
                        else if (purpose.Equals("BoxArt", StringComparison.OrdinalIgnoreCase)) boxArt ??= uri;
                        else if (purpose.Equals("Tile", StringComparison.OrdinalIgnoreCase)) tile ??= uri;
                        else if (purpose.Equals("SuperHeroArt", StringComparison.OrdinalIgnoreCase)) superHero ??= uri;
                        else if (purpose.Equals("TitledHeroArt", StringComparison.OrdinalIgnoreCase)) titledHero ??= uri;
                        else if (purpose.Equals("BrandedKeyArt", StringComparison.OrdinalIgnoreCase)) brandedKey ??= uri;
                    }
                }

                map[pid] = new XboxCatalogMeta
                {
                    ProductId = pid,
                    Title = title,
                    CoverUrl = poster ?? boxArt ?? tile ?? brandedKey,
                    HeroUrl = superHero ?? titledHero ?? brandedKey ?? boxArt ?? poster
                };
            }
        }
        catch { }
        return map;
    }

    private void DetectLocalSteamAccountIfUnset()
    {
        if (_data.Accounts.TryGetValue("steam", out var acc) && acc.Connected) return;
        var (id, name) = ReadLocalSteamUser();
        if (!string.IsNullOrWhiteSpace(id) && !string.IsNullOrWhiteSpace(name))
        {
            _data.Accounts["steam"] = new StoreAccountState
            {
                Store = "steam",
                Connected = true,
                DisplayName = name,
                AccountId = id,
                LastSyncAt = 0
            };
        }
    }

    private static string? GetSteamPath()
    {
        try
        {
            using var key = Registry.CurrentUser.OpenSubKey(@"Software\Valve\Steam");
            var val = key?.GetValue("SteamPath") as string;
            if (!string.IsNullOrWhiteSpace(val)) return Path.GetFullPath(val.Replace('/', '\\'));
        }
        catch { }
        string[] fallbacks = [@"C:\Program Files (x86)\Steam", @"C:\Program Files\Steam"];
        return fallbacks.FirstOrDefault(Directory.Exists);
    }

    private static (string? SteamId64, string? PersonaName) ReadLocalSteamUser()
    {
        var steamPath = GetSteamPath();
        if (string.IsNullOrWhiteSpace(steamPath)) return (null, null);
        var loginUsers = Path.Combine(steamPath, "config", "loginusers.vdf");
        if (!File.Exists(loginUsers)) return (null, null);

        try
        {
            var text = File.ReadAllText(loginUsers);
            var blocks = Regex.Matches(text, @"""(7656\d{13})""\s*\{([^}]*)\}");
            string? fallbackId = null, fallbackName = null;

            foreach (Match m in blocks)
            {
                var id = m.Groups[1].Value;
                var body = m.Groups[2].Value;
                var nameM = Regex.Match(body, @"""PersonaName""\s+""([^""]+)""", RegexOptions.IgnoreCase);
                var recentM = Regex.Match(body, @"""MostRecent""\s+""1""", RegexOptions.IgnoreCase);
                var name = nameM.Success ? nameM.Groups[1].Value : id;
                if (recentM.Success) return (id, name);
                fallbackId ??= id;
                fallbackName ??= name;
            }
            return (fallbackId, fallbackName);
        }
        catch
        {
            return (null, null);
        }
    }

    private static readonly HashSet<string> IgnoredSteamUtilityApps = new(StringComparer.OrdinalIgnoreCase)
    {
        "7", "228980", "250820", "1070560", "1391110", "1493710", "1628350", "1826330", "2180100", "2348590"
    };

    private static List<(string AppId, int Playtime)> ReadLocalSteamOwnedAppIds()
    {
        var result = new Dictionary<string, int>(StringComparer.OrdinalIgnoreCase);
        var steamPath = GetSteamPath();
        if (string.IsNullOrWhiteSpace(steamPath)) return new();

        // 1. Brace-aware parser for EVERY app block inside userdata/*/config/localconfig.vdf -> "apps"
        var userData = Path.Combine(steamPath, "userdata");
        if (Directory.Exists(userData))
        {
            foreach (var dir in Directory.GetDirectories(userData))
            {
                var cfg = Path.Combine(dir, "config", "localconfig.vdf");
                if (!File.Exists(cfg)) continue;
                try
                {
                    var lines = File.ReadAllLines(cfg);
                    bool inApps = false;
                    int appsDepth = 0;
                    int depth = 0;
                    string? currentAppId = null;
                    int appDepth = 0;
                    int currentPlaytime = 0;

                    foreach (var rawLine in lines)
                    {
                        var line = rawLine.Trim();
                        if (line == "{") { depth++; continue; }
                        if (line == "}")
                        {
                            if (currentAppId != null && depth == appDepth)
                            {
                                if (!IgnoredSteamUtilityApps.Contains(currentAppId))
                                {
                                    if (!result.TryGetValue(currentAppId, out var prev) || currentPlaytime > prev)
                                        result[currentAppId] = currentPlaytime;
                                }
                                currentAppId = null;
                                currentPlaytime = 0;
                            }
                            depth--;
                            if (inApps && depth < appsDepth) inApps = false;
                            continue;
                        }

                        if (!inApps && line.Equals("\"apps\"", StringComparison.OrdinalIgnoreCase))
                        {
                            inApps = true;
                            appsDepth = depth + 1;
                            continue;
                        }

                        if (inApps)
                        {
                            if (currentAppId == null && depth == appsDepth)
                            {
                                var mApp = Regex.Match(line, @"^""(\d{2,8})""$");
                                if (mApp.Success)
                                {
                                    currentAppId = mApp.Groups[1].Value;
                                    appDepth = depth + 1;
                                    currentPlaytime = 0;
                                }
                            }
                            else if (currentAppId != null)
                            {
                                var mPt = Regex.Match(line, @"^""Playtime""\s+""(\d+)""", RegexOptions.IgnoreCase);
                                if (mPt.Success && int.TryParse(mPt.Groups[1].Value, out var mins))
                                    currentPlaytime = mins;
                            }
                        }
                    }
                }
                catch { }
            }
        }

        // 2. Also scan appcache/librarycache (Steam caches cover folders/art for every owned game in library!)
        var libCache = Path.Combine(steamPath, "appcache", "librarycache");
        if (Directory.Exists(libCache))
        {
            try
            {
                foreach (var sub in Directory.GetDirectories(libCache))
                {
                    var name = Path.GetFileName(sub);
                    if (Regex.IsMatch(name, @"^\d{2,8}$") && !IgnoredSteamUtilityApps.Contains(name))
                        result.TryAdd(name, 0);
                }
                foreach (var f in Directory.GetFiles(libCache, "*_library_600x900.jpg"))
                {
                    var m = Regex.Match(Path.GetFileName(f), @"^(\d{2,8})_");
                    if (m.Success && !IgnoredSteamUtilityApps.Contains(m.Groups[1].Value))
                        result.TryAdd(m.Groups[1].Value, 0);
                }
            }
            catch { }
        }

        return result.Select(kv => (kv.Key, kv.Value)).ToList();
    }

    private static async Task<SteamAppMeta?> FetchSteamAppMetaAsync(string appId)
    {
        try
        {
            var json = await Http.GetStringAsync($"https://store.steampowered.com/api/appdetails?appids={appId}&filters=basic");
            using var doc = JsonDocument.Parse(json);
            if (doc.RootElement.TryGetProperty(appId, out var appEl) &&
                appEl.TryGetProperty("success", out var ok) && ok.GetBoolean() &&
                appEl.TryGetProperty("data", out var data) &&
                data.TryGetProperty("name", out var n))
            {
                var name = n.GetString()?.Trim() ?? "";
                var type = data.TryGetProperty("type", out var t) ? (t.GetString() ?? "game") : "game";
                bool isGame = type.Equals("game", StringComparison.OrdinalIgnoreCase) ||
                              type.Equals("demo", StringComparison.OrdinalIgnoreCase) ||
                              type.Equals("mod", StringComparison.OrdinalIgnoreCase);
                return new SteamAppMeta { Name = name, IsGame = isGame };
            }
        }
        catch { }
        return null;
    }

    private void Load()
    {
        try
        {
            if (File.Exists(_store.StoreAccountsPath))
            {
                _data = JsonSerializer.Deserialize<StoreAccountsData>(File.ReadAllText(_store.StoreAccountsPath), JsonOpts)
                    ?? new StoreAccountsData();
            }
        }
        catch
        {
            _data = new StoreAccountsData();
        }
    }

    private void Save()
    {
        try
        {
            File.WriteAllText(_store.StoreAccountsPath, JsonSerializer.Serialize(_data, JsonOpts));
        }
        catch { }
    }
}
