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
            DetectLocalSteamAccountIfUnset();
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
        "xbox" => ("https://www.xbox.com/pt-BR/play", "Login — Xbox PC / Microsoft"),
        "epic" => ("https://accounts.epicgames.com/account/transactions/purchases?lang=pt-BR", "Login — Epic Games"),
        "gog" => ("https://auth.gog.com/auth?client_id=46899977096215655&redirect_uri=https%3A%2F%2Fembed.gog.com%2Fon_login_success%3Forigin%3Dclient&response_type=code&layout=client2", "Login — GOG Galaxy"),
        "prime" => ("https://gaming.amazon.com/home", "Login — Prime Gaming / Amazon Luna"),
        "ea" => ("https://myaccount.ea.com/cp-ui/aboutme/index", "Login — EA App"),
        _ => ("https://steamcommunity.com/login/home/?goto=my/games/?tab=all", "Login")
    };

    public void SaveAccountSync(string store, string displayName, string? accountId, List<OwnedGameRecord> ownedGames)
    {
        var key = store.ToLowerInvariant();
        _data.Accounts[key] = new StoreAccountState
        {
            Store = key,
            Connected = true,
            DisplayName = string.IsNullOrWhiteSpace(displayName) ? $"Conta {key.ToUpperInvariant()}" : displayName.Trim(),
            AccountId = accountId,
            LastSyncAt = DateTimeOffset.UtcNow.ToUnixTimeMilliseconds(),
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
        return (true, $"Epic Games sincronizada ({list.Count} jogos na conta).", list.Count);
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
