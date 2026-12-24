using System.Collections.Concurrent;
using System.Net.Http.Headers;
using System.Text.Json;
using System.Text.RegularExpressions;

namespace LumeConsole.Services;

public sealed class CoverSearchGameDto
{
    public string Id { get; set; } = "";
    public string Name { get; set; } = "";
    public string Source { get; set; } = "sgdb"; // sgdb | steam-public | gog | xbox | libretro | rawg
    public string SourceLabel { get; set; } = "SteamGridDB";
    public string? Thumb { get; set; }
    public List<string> Types { get; set; } = new();
}

public sealed class CoverAssetDto
{
    public string Url { get; set; } = "";
    public string Thumb { get; set; } = "";
    public int Width { get; set; }
    public int Height { get; set; }
    public string Style { get; set; } = "";
    public string Author { get; set; } = "";
}

/// <summary>
/// Multi-source Cover & Hero Artwork Engine:
///  1. SteamGridDB API v2 (API key — highest variety of custom grids & heroes)
///  2. Libretro Thumbnails CDN (zero API key — official boxarts & titles for PS1/PS2/PS3/PSP/N64/SNES/GC/Wii/GBA/NDS/3DS/Xbox/etc.)
///  3. GOG Catalog Public API (zero API key — HD vertical boxarts & widescreen backgrounds)
///  4. Microsoft / Xbox DisplayCatalog (zero API key — official 2:3 Posters & 16:9 SuperHeroArt)
///  5. Steam Store Public CDN (zero API key — official Steam posters & heroes)
///  6. RAWG.io API (optional free API key — widescreen backgrounds & screenshots for PC/Console)
/// </summary>
public sealed class SteamGridDbService
{
    private const string BaseUrl = "https://www.steamgriddb.com/api/v2";
    private static readonly HttpClient Http = CreateHttpClient();

    private readonly SettingsStore _store;
    private readonly ArtworkColorService _colors;
    private readonly object _overrideLock = new();
    private readonly ConcurrentDictionary<string, (List<CoverAssetDto> Grids, List<CoverAssetDto> Heroes)> _preloadedAssets = new(StringComparer.OrdinalIgnoreCase);

    private static readonly Dictionary<string, string[]> LibretroSystemsByHint = new(StringComparer.OrdinalIgnoreCase)
    {
        ["ps2"] = ["Sony - PlayStation 2"],
        ["pcsx2"] = ["Sony - PlayStation 2"],
        ["ps1"] = ["Sony - PlayStation"],
        ["psx"] = ["Sony - PlayStation"],
        ["duckstation"] = ["Sony - PlayStation"],
        ["ps3"] = ["Sony - PlayStation 3"],
        ["rpcs3"] = ["Sony - PlayStation 3"],
        ["psp"] = ["Sony - PlayStation Portable"],
        ["ppsspp"] = ["Sony - PlayStation Portable"],
        ["vita"] = ["Sony - PlayStation Vita"],
        ["vita3k"] = ["Sony - PlayStation Vita"],
        ["gc"] = ["Nintendo - GameCube", "Nintendo - Wii"],
        ["wii"] = ["Nintendo - Wii", "Nintendo - GameCube"],
        ["dolphin"] = ["Nintendo - GameCube", "Nintendo - Wii"],
        ["wiiu"] = ["Nintendo - Wii U"],
        ["cemu"] = ["Nintendo - Wii U"],
        ["n64"] = ["Nintendo - Nintendo 64"],
        ["snes"] = ["Nintendo - Super Nintendo Entertainment System"],
        ["nes"] = ["Nintendo - Nintendo Entertainment System"],
        ["gba"] = ["Nintendo - Game Boy Advance"],
        ["nds"] = ["Nintendo - Nintendo DS"],
        ["melonds"] = ["Nintendo - Nintendo DS"],
        ["3ds"] = ["Nintendo - Nintendo 3DS"],
        ["azahar"] = ["Nintendo - Nintendo 3DS"],
        ["xbox 360"] = ["Microsoft - Xbox 360"],
        ["xenia"] = ["Microsoft - Xbox 360"],
        ["xemu"] = ["Microsoft - Xbox"],
        ["retro"] = ["Nintendo - Super Nintendo Entertainment System", "Nintendo - Nintendo 64", "Nintendo - Game Boy Advance", "Sega - Mega Drive - Genesis"],
        ["recomp"] = ["Nintendo - Nintendo 64", "Nintendo - GameCube", "Sony - PlayStation 2", "Microsoft - Xbox 360"]
    };

    private static readonly string[] DefaultLibretroSystems =
    [
        "Sony - PlayStation 2",
        "Sony - PlayStation",
        "Nintendo - Nintendo 64",
        "Nintendo - Super Nintendo Entertainment System",
        "Nintendo - GameCube",
        "Sony - PlayStation Portable",
        "Nintendo - Game Boy Advance",
        "Nintendo - Wii",
        "Sony - PlayStation 3",
        "Microsoft - Xbox 360"
    ];

    public SteamGridDbService(SettingsStore store, ArtworkColorService colors)
    {
        _store = store;
        _colors = colors;
    }

    private static HttpClient CreateHttpClient()
    {
        var c = new HttpClient { Timeout = TimeSpan.FromSeconds(15) };
        c.DefaultRequestHeaders.UserAgent.ParseAdd("LumeStation/4.0.2");
        return c;
    }

    public async Task<(bool Ok, string Source, List<CoverSearchGameDto> Games, string? Error)> SearchGamesAsync(
        string query,
        string? apiKey,
        string? preferredSource = "all",
        string? rawgApiKey = null,
        string? platformHint = null)
    {
        var q = (query ?? "").Trim();
        var pref = string.IsNullOrWhiteSpace(preferredSource) ? "all" : preferredSource.Trim().ToLowerInvariant();
        if (string.IsNullOrWhiteSpace(q))
            return (true, pref, new(), null);

        var hasSgdb = !string.IsNullOrWhiteSpace(apiKey);
        var hasRawg = !string.IsNullOrWhiteSpace(rawgApiKey);

        if (pref == "sgdb")
        {
            if (!hasSgdb) return (false, "sgdb", new(), "Informe sua chave API gratuita da SteamGridDB acima ou selecione 'Todas as Fontes'.");
            return await SearchSgdbAsync(q, apiKey!.Trim());
        }
        if (pref == "steam-public") return await SearchSteamPublicAsync(q);
        if (pref == "gog") return await SearchGogCatalogAsync(q);
        if (pref == "xbox") return await SearchXboxCatalogAsync(q);
        if (pref == "libretro") return await SearchLibretroAsync(q, platformHint);
        if (pref == "rawg")
        {
            if (!hasRawg) return (false, "rawg", new(), "Informe sua chave API gratuita da RAWG.io em Configurações ou selecione 'Todas as Fontes'.");
            return await SearchRawgAsync(q, rawgApiKey!.Trim());
        }

        // Unified multi-source parallel search ("all")
        var tasks = new List<Task<(bool Ok, string Source, List<CoverSearchGameDto> Games, string? Error)>>();
        if (hasSgdb) tasks.Add(SearchSgdbAsync(q, apiKey!.Trim()));
        tasks.Add(SearchSteamPublicAsync(q));
        tasks.Add(SearchGogCatalogAsync(q));
        tasks.Add(SearchXboxCatalogAsync(q));
        tasks.Add(SearchLibretroAsync(q, platformHint));
        if (hasRawg) tasks.Add(SearchRawgAsync(q, rawgApiKey!.Trim()));

        var results = await Task.WhenAll(tasks);
        var merged = new List<CoverSearchGameDto>();

        // Interleave top results from each provider cleanly so user sees SteamGridDB + Libretro + GOG + Steam + XBOX + RAWG!
        var buckets = results.Where(r => r.Ok && r.Games.Count > 0).Select(r => r.Games).ToList();
        int maxLen = buckets.Count > 0 ? buckets.Max(b => b.Count) : 0;
        for (int i = 0; i < maxLen && merged.Count < 24; i++)
        {
            foreach (var b in buckets)
            {
                if (i < b.Count && merged.Count < 24)
                    merged.Add(b[i]);
            }
        }

        var primarySrc = merged.FirstOrDefault()?.Source ?? (hasSgdb ? "sgdb" : "multi");
        return (true, primarySrc, merged, null);
    }

    private async Task<(bool Ok, string Source, List<CoverSearchGameDto> Games, string? Error)> SearchSgdbAsync(string query, string apiKey)
    {
        try
        {
            using var req = new HttpRequestMessage(HttpMethod.Get, $"{BaseUrl}/search/autocomplete/{Uri.EscapeDataString(query)}");
            req.Headers.Authorization = new AuthenticationHeaderValue("Bearer", apiKey);
            using var resp = await Http.SendAsync(req);

            if (resp.StatusCode == System.Net.HttpStatusCode.Unauthorized)
                return (false, "sgdb", new(), "Chave API da SteamGridDB inválida. Verifique em steamgriddb.com/preferences/api.");

            resp.EnsureSuccessStatusCode();
            var json = await resp.Content.ReadAsStringAsync();
            using var doc = JsonDocument.Parse(json);

            var list = new List<CoverSearchGameDto>();
            if (doc.RootElement.TryGetProperty("data", out var data) && data.ValueKind == JsonValueKind.Array)
            {
                foreach (var el in data.EnumerateArray().Take(10))
                {
                    var id = el.TryGetProperty("id", out var idEl) ? idEl.ToString() : "";
                    var name = el.TryGetProperty("name", out var nEl) ? nEl.GetString() ?? "" : "";
                    if (string.IsNullOrWhiteSpace(id) || string.IsNullOrWhiteSpace(name)) continue;

                    var types = new List<string>();
                    if (el.TryGetProperty("types", out var tEl) && tEl.ValueKind == JsonValueKind.Array)
                        foreach (var t in tEl.EnumerateArray())
                            if (t.GetString() is { Length: > 0 } ts) types.Add(ts);

                    list.Add(new CoverSearchGameDto
                    {
                        Id = id,
                        Name = name,
                        Source = "sgdb",
                        SourceLabel = "SteamGridDB",
                        Types = types
                    });
                }
            }
            return (true, "sgdb", list, null);
        }
        catch (Exception ex)
        {
            return (false, "sgdb", new(), $"Erro ao consultar SteamGridDB: {ex.Message}");
        }
    }

    private async Task<(bool Ok, string Source, List<CoverSearchGameDto> Games, string? Error)> SearchSteamPublicAsync(string query)
    {
        try
        {
            var url = $"https://store.steampowered.com/api/storesearch/?term={Uri.EscapeDataString(query)}&l=portuguese&cc=br";
            var json = await Http.GetStringAsync(url);
            using var doc = JsonDocument.Parse(json);
            var list = new List<CoverSearchGameDto>();

            if (doc.RootElement.TryGetProperty("items", out var items) && items.ValueKind == JsonValueKind.Array)
            {
                foreach (var el in items.EnumerateArray().Take(8))
                {
                    var id = el.TryGetProperty("id", out var idEl) ? idEl.ToString() : "";
                    var name = el.TryGetProperty("name", out var nEl) ? nEl.GetString() ?? "" : "";
                    var tiny = el.TryGetProperty("tiny_image", out var ti) ? ti.GetString() : null;
                    if (string.IsNullOrWhiteSpace(id) || string.IsNullOrWhiteSpace(name)) continue;

                    list.Add(new CoverSearchGameDto
                    {
                        Id = id,
                        Name = name,
                        Source = "steam-public",
                        SourceLabel = "Steam",
                        Thumb = tiny
                    });
                }
            }
            return (true, "steam-public", list, null);
        }
        catch (Exception ex)
        {
            return (false, "steam-public", new(), $"Erro Steam: {ex.Message}");
        }
    }

    private async Task<(bool Ok, string Source, List<CoverSearchGameDto> Games, string? Error)> SearchGogCatalogAsync(string query)
    {
        try
        {
            var url = $"https://catalog.gog.com/v1/catalog?limit=8&order=desc:score&productType=in:game,pack&query=like:{Uri.EscapeDataString(query)}";
            var json = await Http.GetStringAsync(url);
            using var doc = JsonDocument.Parse(json);
            var list = new List<CoverSearchGameDto>();

            if (doc.RootElement.TryGetProperty("products", out var prods) && prods.ValueKind == JsonValueKind.Array)
            {
                foreach (var el in prods.EnumerateArray().Take(8))
                {
                    var id = el.TryGetProperty("id", out var idEl) ? idEl.ToString() : "";
                    var title = el.TryGetProperty("title", out var tEl) ? tEl.GetString() ?? "" : "";
                    if (string.IsNullOrWhiteSpace(id) || string.IsNullOrWhiteSpace(title)) continue;

                    var grids = new List<CoverAssetDto>();
                    var heroes = new List<CoverAssetDto>();

                    var cv = el.TryGetProperty("coverVertical", out var cvEl) ? cvEl.GetString() : null;
                    var ch = el.TryGetProperty("coverHorizontal", out var chEl) ? chEl.GetString() : null;
                    if (!string.IsNullOrWhiteSpace(cv))
                        grids.Add(new CoverAssetDto { Url = cv, Thumb = cv, Width = 600, Height = 857, Style = "GOG Boxart", Author = "GOG" });
                    if (!string.IsNullOrWhiteSpace(ch))
                    {
                        heroes.Add(new CoverAssetDto { Url = ch, Thumb = ch, Width = 1280, Height = 720, Style = "GOG Hero", Author = "GOG" });
                        grids.Add(new CoverAssetDto { Url = ch, Thumb = ch, Width = 1280, Height = 720, Style = "GOG Wide", Author = "GOG" });
                    }
                    if (el.TryGetProperty("screenshots", out var shots) && shots.ValueKind == JsonValueKind.Array)
                    {
                        foreach (var s in shots.EnumerateArray().Take(4))
                        {
                            var su = s.GetString()?.Replace("{formatter}", "ggvgm_2x");
                            if (!string.IsNullOrWhiteSpace(su))
                                heroes.Add(new CoverAssetDto { Url = su, Thumb = su, Width = 1600, Height = 900, Style = "GOG Screenshot", Author = "GOG" });
                        }
                    }

                    if (grids.Count == 0 && heroes.Count == 0) continue;
                    _preloadedAssets[$"gog:{id}"] = (grids, heroes.Count > 0 ? heroes : grids);
                    list.Add(new CoverSearchGameDto
                    {
                        Id = id,
                        Name = title,
                        Source = "gog",
                        SourceLabel = "GOG",
                        Thumb = cv ?? ch
                    });
                }
            }
            return (true, "gog", list, null);
        }
        catch (Exception ex)
        {
            return (false, "gog", new(), $"Erro GOG Catalog: {ex.Message}");
        }
    }

    private async Task<(bool Ok, string Source, List<CoverSearchGameDto> Games, string? Error)> SearchXboxCatalogAsync(string query)
    {
        try
        {
            var sugUrl = $"https://www.microsoft.com/services/api/v3/suggest?market=pt-br&clientId=7F27B536-CF6B-4C65-8638-A0F8CBDFCA65&sources=Iris-Products,DCatAll-Products&filter=%2BClientType%3AStoreWeb&counts=1,8&query={Uri.EscapeDataString(query)}";
            var sugJson = await Http.GetStringAsync(sugUrl);
            using var sugDoc = JsonDocument.Parse(sugJson);
            var ids = new List<string>();
            if (sugDoc.RootElement.TryGetProperty("ResultSets", out var rs) && rs.ValueKind == JsonValueKind.Array)
            {
                foreach (var set in rs.EnumerateArray())
                {
                    if (!set.TryGetProperty("Suggests", out var sugs) || sugs.ValueKind != JsonValueKind.Array) continue;
                    foreach (var s in sugs.EnumerateArray())
                    {
                        if (s.TryGetProperty("Metas", out var metas) && metas.ValueKind == JsonValueKind.Array)
                        {
                            foreach (var m in metas.EnumerateArray())
                            {
                                var k = m.TryGetProperty("Key", out var ke) ? ke.GetString() : "";
                                var v = m.TryGetProperty("Value", out var ve) ? ve.GetString() : "";
                                if (k == "BigCatalogId" && !string.IsNullOrWhiteSpace(v) && Regex.IsMatch(v, @"^[A-Z0-9]{12}$", RegexOptions.IgnoreCase))
                                    if (!ids.Contains(v, StringComparer.OrdinalIgnoreCase)) ids.Add(v);
                            }
                        }
                    }
                }
            }

            if (ids.Count == 0) return (true, "xbox", new(), null);

            var batch = string.Join(",", ids.Take(6));
            var catUrl = $"https://displaycatalog.mp.microsoft.com/v7.0/products?bigIds={Uri.EscapeDataString(batch)}&market=BR&languages=pt-BR&MS-CV=DGU1mcuYo0WMMp+F.1";
            var catJson = await Http.GetStringAsync(catUrl);
            using var catDoc = JsonDocument.Parse(catJson);
            var list = new List<CoverSearchGameDto>();

            if (catDoc.RootElement.TryGetProperty("Products", out var products) && products.ValueKind == JsonValueKind.Array)
            {
                foreach (var p in products.EnumerateArray())
                {
                    var pid = p.TryGetProperty("ProductId", out var pe) ? pe.GetString() ?? "" : "";
                    if (string.IsNullOrWhiteSpace(pid)) continue;
                    if (!p.TryGetProperty("LocalizedProperties", out var lps) || lps.ValueKind != JsonValueKind.Array || lps.GetArrayLength() == 0) continue;
                    var lp = lps[0];
                    var title = lp.TryGetProperty("ProductTitle", out var te) ? te.GetString() ?? "" : "";
                    if (string.IsNullOrWhiteSpace(title)) continue;

                    var grids = new List<CoverAssetDto>();
                    var heroes = new List<CoverAssetDto>();
                    if (lp.TryGetProperty("Images", out var imgs) && imgs.ValueKind == JsonValueKind.Array)
                    {
                        foreach (var img in imgs.EnumerateArray())
                        {
                            var purpose = img.TryGetProperty("ImagePurpose", out var pur) ? pur.GetString() ?? "" : "";
                            var uri = img.TryGetProperty("Uri", out var ue) ? ue.GetString() ?? "" : "";
                            if (string.IsNullOrWhiteSpace(uri)) continue;
                            if (uri.StartsWith("//")) uri = "https:" + uri;
                            int w = img.TryGetProperty("Width", out var we) && we.TryGetInt32(out var wi) ? wi : 0;
                            int h = img.TryGetProperty("Height", out var he) && he.TryGetInt32(out var hi) ? hi : 0;

                            if (purpose is "Poster" or "BoxArt" or "BrandedKeyArt")
                                grids.Add(new CoverAssetDto { Url = uri, Thumb = uri, Width = w, Height = h, Style = $"XBOX {purpose}", Author = "Microsoft" });
                            else if (purpose is "SuperHeroArt" or "TitledHeroArt" or "FeaturePromotionalSquareArt" or "Screenshot")
                                heroes.Add(new CoverAssetDto { Url = uri, Thumb = uri, Width = w, Height = h, Style = $"XBOX {purpose}", Author = "Microsoft" });
                        }
                    }

                    if (grids.Count == 0 && heroes.Count == 0) continue;
                    _preloadedAssets[$"xbox:{pid}"] = (grids.Count > 0 ? grids : heroes, heroes.Count > 0 ? heroes : grids);
                    list.Add(new CoverSearchGameDto
                    {
                        Id = pid,
                        Name = title,
                        Source = "xbox",
                        SourceLabel = "XBOX",
                        Thumb = grids.FirstOrDefault()?.Url ?? heroes.FirstOrDefault()?.Url
                    });
                }
            }
            return (true, "xbox", list, null);
        }
        catch (Exception ex)
        {
            return (false, "xbox", new(), $"Erro XBOX Catalog: {ex.Message}");
        }
    }

    private async Task<(bool Ok, string Source, List<CoverSearchGameDto> Games, string? Error)> SearchLibretroAsync(string query, string? platformHint)
    {
        try
        {
            // Sanitize query into Libretro filename format (&*/:`<>?\|" replaced by _)
            var clean = CleanTitleForSearch(query);
            var safeBase = Regex.Replace(clean, @"[&*/:`<>?\\|""]", "_").Trim();
            if (safeBase.Length < 2) return (true, "libretro", new(), null);

            string[] systems = DefaultLibretroSystems;
            if (!string.IsNullOrWhiteSpace(platformHint))
            {
                foreach (var kv in LibretroSystemsByHint)
                {
                    if (platformHint.Contains(kv.Key, StringComparison.OrdinalIgnoreCase))
                    {
                        systems = kv.Value;
                        break;
                    }
                }
            }

            string[] regions = ["(USA)", "(World)", "(Europe)", "(USA, Europe)", "(Japan)"];
            var found = new ConcurrentBag<CoverSearchGameDto>();
            using var sem = new SemaphoreSlim(10);
            var probeTasks = new List<Task>();

            foreach (var sys in systems.Take(6))
            {
                foreach (var reg in regions)
                {
                    probeTasks.Add(Task.Run(async () =>
                    {
                        await sem.WaitAsync();
                        try
                        {
                            var file = $"{safeBase} {reg}.png";
                            var repo = sys.Replace(' ', '_');
                            var boxUrl = $"https://raw.githubusercontent.com/libretro-thumbnails/{repo}/master/Named_Boxarts/{Uri.EscapeDataString(file)}";
                            if (await IsRemoteImageAliveAsync(boxUrl, CancellationToken.None))
                            {
                                var titleUrl = $"https://raw.githubusercontent.com/libretro-thumbnails/{repo}/master/Named_Titles/{Uri.EscapeDataString(file)}";
                                var snapUrl = $"https://raw.githubusercontent.com/libretro-thumbnails/{repo}/master/Named_Snaps/{Uri.EscapeDataString(file)}";
                                var keyId = $"{sys}|{file}";
                                var grids = new List<CoverAssetDto>
                                {
                                    new() { Url = boxUrl, Thumb = boxUrl, Width = 512, Height = 720, Style = $"Boxart {reg}", Author = "Libretro" }
                                };
                                var heroes = new List<CoverAssetDto>
                                {
                                    new() { Url = snapUrl, Thumb = snapUrl, Width = 640, Height = 480, Style = "Gameplay Snap", Author = "Libretro" },
                                    new() { Url = titleUrl, Thumb = titleUrl, Width = 640, Height = 480, Style = "Title Screen", Author = "Libretro" },
                                    new() { Url = boxUrl, Thumb = boxUrl, Width = 512, Height = 720, Style = "Boxart", Author = "Libretro" }
                                };
                                _preloadedAssets[$"libretro:{keyId}"] = (grids, heroes);
                                var shortSys = sys.Contains(" - ") ? sys.Split(" - ", 2)[1] : sys;
                                found.Add(new CoverSearchGameDto
                                {
                                    Id = keyId,
                                    Name = $"{clean} ({shortSys} {reg.Trim('(', ')')})",
                                    Source = "libretro",
                                    SourceLabel = "Libretro",
                                    Thumb = boxUrl
                                });
                            }
                        }
                        finally { sem.Release(); }
                    }));
                }
            }

            await Task.WhenAll(probeTasks);
            var list = found
                .GroupBy(x => x.Name, StringComparer.OrdinalIgnoreCase)
                .Select(g => g.First())
                .Take(6)
                .ToList();
            return (true, "libretro", list, null);
        }
        catch (Exception ex)
        {
            return (false, "libretro", new(), $"Erro Libretro: {ex.Message}");
        }
    }

    private async Task<(bool Ok, string Source, List<CoverSearchGameDto> Games, string? Error)> SearchRawgAsync(string query, string rawgApiKey)
    {
        try
        {
            var url = $"https://api.rawg.io/api/games?key={Uri.EscapeDataString(rawgApiKey)}&search={Uri.EscapeDataString(query)}&page_size=6";
            var json = await Http.GetStringAsync(url);
            using var doc = JsonDocument.Parse(json);
            var list = new List<CoverSearchGameDto>();

            if (doc.RootElement.TryGetProperty("results", out var res) && res.ValueKind == JsonValueKind.Array)
            {
                foreach (var el in res.EnumerateArray())
                {
                    var id = el.TryGetProperty("id", out var idEl) ? idEl.ToString() : "";
                    var name = el.TryGetProperty("name", out var nEl) ? nEl.GetString() ?? "" : "";
                    var bg = el.TryGetProperty("background_image", out var bgEl) ? bgEl.GetString() : null;
                    if (string.IsNullOrWhiteSpace(id) || string.IsNullOrWhiteSpace(name)) continue;

                    var assets = new List<CoverAssetDto>();
                    if (!string.IsNullOrWhiteSpace(bg))
                        assets.Add(new CoverAssetDto { Url = bg, Thumb = bg, Width = 1920, Height = 1080, Style = "RAWG HD", Author = "RAWG.io" });
                    if (el.TryGetProperty("short_screenshots", out var ss) && ss.ValueKind == JsonValueKind.Array)
                    {
                        foreach (var s in ss.EnumerateArray().Take(5))
                        {
                            var iu = s.TryGetProperty("image", out var iEl) ? iEl.GetString() : null;
                            if (!string.IsNullOrWhiteSpace(iu) && iu != bg)
                                assets.Add(new CoverAssetDto { Url = iu, Thumb = iu, Width = 1280, Height = 720, Style = "RAWG Screen", Author = "RAWG.io" });
                        }
                    }

                    if (assets.Count == 0) continue;
                    _preloadedAssets[$"rawg:{id}"] = (assets, assets);
                    list.Add(new CoverSearchGameDto
                    {
                        Id = id,
                        Name = name,
                        Source = "rawg",
                        SourceLabel = "RAWG",
                        Thumb = bg
                    });
                }
            }
            return (true, "rawg", list, null);
        }
        catch (Exception ex)
        {
            return (false, "rawg", new(), $"Erro RAWG.io: {ex.Message}");
        }
    }

    public async Task<(bool Ok, List<CoverAssetDto> Assets, string? Error)> GetAssetsAsync(
        string providerGameId,
        string source,
        string kind,
        string? apiKey)
    {
        var isHero = string.Equals(kind, "hero", StringComparison.OrdinalIgnoreCase);

        if (_preloadedAssets.TryGetValue($"{source}:{providerGameId}", out var pre))
            return (true, isHero ? pre.Heroes : pre.Grids, null);

        if (source == "sgdb" && !string.IsNullOrWhiteSpace(apiKey))
        {
            try
            {
                var endpoint = isHero
                    ? $"{BaseUrl}/heroes/game/{Uri.EscapeDataString(providerGameId)}?nsfw=false&humor=false"
                    : $"{BaseUrl}/grids/game/{Uri.EscapeDataString(providerGameId)}?dimensions=600x900,342x482,660x930,512x512,920x430&nsfw=false&humor=false";

                using var req = new HttpRequestMessage(HttpMethod.Get, endpoint);
                req.Headers.Authorization = new AuthenticationHeaderValue("Bearer", apiKey.Trim());
                using var resp = await Http.SendAsync(req);
                resp.EnsureSuccessStatusCode();

                var json = await resp.Content.ReadAsStringAsync();
                using var doc = JsonDocument.Parse(json);
                var list = new List<CoverAssetDto>();

                if (doc.RootElement.TryGetProperty("data", out var data) && data.ValueKind == JsonValueKind.Array)
                {
                    foreach (var el in data.EnumerateArray().Take(24))
                    {
                        var url = el.TryGetProperty("url", out var u) ? u.GetString() : null;
                        var thumb = el.TryGetProperty("thumb", out var t) ? t.GetString() : url;
                        if (string.IsNullOrWhiteSpace(url)) continue;

                        string author = "";
                        if (el.TryGetProperty("author", out var a) && a.ValueKind == JsonValueKind.Object &&
                            a.TryGetProperty("name", out var an))
                            author = an.GetString() ?? "";

                        list.Add(new CoverAssetDto
                        {
                            Url = url,
                            Thumb = thumb ?? url,
                            Width = el.TryGetProperty("width", out var w) && w.TryGetInt32(out var wi) ? wi : 0,
                            Height = el.TryGetProperty("height", out var h) && el.TryGetInt32(out var hi) ? hi : 0,
                            Style = el.TryGetProperty("style", out var s) ? s.GetString() ?? "" : "",
                            Author = author
                        });
                    }
                }
                return (true, list, null);
            }
            catch (Exception ex)
            {
                return (false, new(), $"Erro ao carregar artes da SteamGridDB: {ex.Message}");
            }
        }

        // Steam Public CDN assets
        var appId = Uri.EscapeDataString(providerGameId);
        var assets = isHero
            ? new List<CoverAssetDto>
            {
                new() { Url = $"https://shared.fastly.steamstatic.com/store_item_assets/steam/apps/{appId}/library_hero.jpg", Thumb = $"https://shared.fastly.steamstatic.com/store_item_assets/steam/apps/{appId}/library_hero.jpg", Width = 1920, Height = 620, Style = "Steam Hero" },
                new() { Url = $"https://shared.fastly.steamstatic.com/store_item_assets/steam/apps/{appId}/page_bg_generated_v6b.jpg", Thumb = $"https://shared.fastly.steamstatic.com/store_item_assets/steam/apps/{appId}/page_bg_generated_v6b.jpg", Width = 1438, Height = 810, Style = "Steam Page BG" },
                new() { Url = $"https://shared.fastly.steamstatic.com/store_item_assets/steam/apps/{appId}/header.jpg", Thumb = $"https://shared.fastly.steamstatic.com/store_item_assets/steam/apps/{appId}/header.jpg", Width = 460, Height = 215, Style = "Steam Header" }
            }
            : new List<CoverAssetDto>
            {
                new() { Url = $"https://shared.fastly.steamstatic.com/store_item_assets/steam/apps/{appId}/library_600x900_2x.jpg", Thumb = $"https://shared.fastly.steamstatic.com/store_item_assets/steam/apps/{appId}/library_600x900.jpg", Width = 600, Height = 900, Style = "Steam Poster HD" },
                new() { Url = $"https://shared.fastly.steamstatic.com/store_item_assets/steam/apps/{appId}/library_600x900.jpg", Thumb = $"https://shared.fastly.steamstatic.com/store_item_assets/steam/apps/{appId}/library_600x900.jpg", Width = 600, Height = 900, Style = "Steam Poster" },
                new() { Url = $"https://shared.fastly.steamstatic.com/store_item_assets/steam/apps/{appId}/header.jpg", Thumb = $"https://shared.fastly.steamstatic.com/store_item_assets/steam/apps/{appId}/header.jpg", Width = 460, Height = 215, Style = "Steam Wide" }
            };

        return (true, assets, null);
    }

    public async Task<(bool Ok, string? LocalUrl, string? Error)> ApplyArtworkAsync(
        string gameId,
        string kind,
        string? remoteUrl,
        string? localFilePath = null)
    {
        if (string.IsNullOrWhiteSpace(gameId))
            return (false, null, "ID de jogo inválido.");

        var isHero = string.Equals(kind, "hero", StringComparison.OrdinalIgnoreCase);
        var safeId = Regex.Replace(gameId, @"[^a-zA-Z0-9_-]", "_");

        try
        {
            byte[] bytes;
            string ext = ".jpg";

            if (!string.IsNullOrWhiteSpace(localFilePath) && File.Exists(localFilePath))
            {
                bytes = await File.ReadAllBytesAsync(localFilePath);
                ext = Path.GetExtension(localFilePath);
                if (string.IsNullOrWhiteSpace(ext)) ext = ".png";
            }
            else if (!string.IsNullOrWhiteSpace(remoteUrl))
            {
                using var resp = await Http.GetAsync(remoteUrl);
                resp.EnsureSuccessStatusCode();
                bytes = await resp.Content.ReadAsByteArrayAsync();
                var ct = resp.Content.Headers.ContentType?.MediaType ?? "";
                if (ct.Contains("png", StringComparison.OrdinalIgnoreCase)) ext = ".png";
                else if (ct.Contains("webp", StringComparison.OrdinalIgnoreCase)) ext = ".webp";
            }
            else
            {
                return (false, null, "Nenhuma imagem informada.");
            }

            var fileName = $"{safeId}-{(isHero ? "hero" : "cover")}{ext}";
            var destPath = Path.Combine(_store.CustomArtDir, fileName);
            await File.WriteAllBytesAsync(destPath, bytes);

            var ts = DateTimeOffset.UtcNow.ToUnixTimeMilliseconds();
            var virtualUrl = $"https://lume-art.local/{Uri.EscapeDataString(fileName)}?v={ts}";

            lock (_overrideLock)
            {
                var overrides = _store.LoadArtOverrides();
                if (!overrides.TryGetValue(gameId, out var entry))
                    entry = new ArtOverrideEntry();

                if (isHero) entry.HeroUrl = virtualUrl;
                else entry.CoverUrl = virtualUrl;
                entry.UpdatedAt = ts;

                overrides[gameId] = entry;
                _store.SaveArtOverrides(overrides);
            }

            if (!isHero) _colors.Invalidate(gameId);

            return (true, virtualUrl, null);
        }
        catch (Exception ex)
        {
            return (false, null, $"Não foi possível salvar a arte: {ex.Message}");
        }
    }

    public sealed class AutoCoversResult
    {
        public int TotalCandidates { get; set; }
        public int UpdatedCount { get; set; }
        public int SkippedCount { get; set; }
        public bool Cancelled { get; set; }
    }

    /// <summary>
    /// Automatically detects truly missing OR broken (HTTP 404) covers/heroes across the entire library
    /// and downloads replacements via the multi-source cascade:
    /// SteamGridDB -> Libretro (Emulators/Recomps) -> Steam -> GOG -> XBOX DisplayCatalog -> RAWG.
    /// </summary>
    public async Task<AutoCoversResult> AutoFetchMissingCoversAsync(
        List<GameItem> games,
        string? apiKey,
        string? steamCacheDir,
        Action<int, int, int, string>? onProgress,
        CancellationToken ct,
        string? rawgApiKey = null)
    {
        var overrides = _store.LoadArtOverrides();
        var targets = new List<(GameItem Game, bool NeedCover, bool NeedHero)>();
        var targetLock = new object();

        int checkedCount = 0;
        using (var checkSem = new SemaphoreSlim(16))
        {
            var auditTasks = games.Select(async g =>
            {
                if (ct.IsCancellationRequested || string.IsNullOrWhiteSpace(g.Id) || string.IsNullOrWhiteSpace(g.Name))
                    return;

                overrides.TryGetValue(g.Id, out var existingOv);
                bool hasManualCover = !string.IsNullOrWhiteSpace(existingOv?.CoverUrl);
                bool hasManualHero = !string.IsNullOrWhiteSpace(existingOv?.HeroUrl);

                bool needCover = false;
                if (!hasManualCover)
                {
                    if (string.IsNullOrWhiteSpace(g.CoverUrl))
                    {
                        needCover = true;
                    }
                    else if (g.CoverUrl.StartsWith("http://", StringComparison.OrdinalIgnoreCase) ||
                             g.CoverUrl.StartsWith("https://", StringComparison.OrdinalIgnoreCase))
                    {
                        if (!g.CoverUrl.StartsWith("https://lume-", StringComparison.OrdinalIgnoreCase))
                        {
                            await checkSem.WaitAsync(ct);
                            try
                            {
                                bool alive = await IsRemoteImageAliveAsync(g.CoverUrl, ct);
                                if (!alive) needCover = true;
                            }
                            finally { checkSem.Release(); }
                        }
                    }
                }

                bool needHero = !hasManualHero && string.IsNullOrWhiteSpace(g.HeroUrl);
                if (needCover || needHero)
                {
                    lock (targetLock) targets.Add((g, needCover, needHero));
                }

                var c = Interlocked.Increment(ref checkedCount);
                if (c % 12 == 0 || c == games.Count)
                    onProgress?.Invoke(c, games.Count, 0, $"Verificando capas quebradas/ausentes ({c}/{games.Count})...");
            });

            try { await Task.WhenAll(auditTasks); }
            catch (OperationCanceledException) { }
        }

        var result = new AutoCoversResult { TotalCandidates = targets.Count };
        if (targets.Count == 0 || ct.IsCancellationRequested)
        {
            result.Cancelled = ct.IsCancellationRequested;
            onProgress?.Invoke(games.Count, games.Count, 0, "Todas as capas já estão válidas e organizadas!");
            return result;
        }

        int processed = 0;
        int updated = 0;
        int unsaved = 0;
        using var sem = new SemaphoreSlim(4);

        var tasks = targets.Select(async item =>
        {
            if (ct.IsCancellationRequested) return;
            await sem.WaitAsync(ct);
            try
            {
                if (ct.IsCancellationRequested) return;
                var (game, needCover, needHero) = item;
                string? savedCoverUrl = null;
                string? savedHeroUrl = null;

                // Fast path for Steam games with known AppID
                if (game.Platform.Equals("steam", StringComparison.OrdinalIgnoreCase) &&
                    !string.IsNullOrWhiteSpace(game.AppId))
                {
                    var appId = Uri.EscapeDataString(game.AppId);
                    if (needCover)
                    {
                        if (!string.IsNullOrWhiteSpace(apiKey))
                        {
                            var sgUrl = await FetchSgdbFirstBySteamAppIdAsync(appId, false, apiKey.Trim(), ct);
                            if (sgUrl != null)
                                savedCoverUrl = await DownloadArtFileOnlyAsync(game.Id, false, sgUrl, ct);
                        }
                        if (savedCoverUrl == null)
                        {
                            string[] steamFallbacks =
                            [
                                $"https://shared.fastly.steamstatic.com/store_item_assets/steam/apps/{appId}/library_600x900_2x.jpg",
                                $"https://shared.fastly.steamstatic.com/store_item_assets/steam/apps/{appId}/capsule_616x353.jpg",
                                $"https://shared.fastly.steamstatic.com/store_item_assets/steam/apps/{appId}/header.jpg"
                            ];
                            foreach (var u in steamFallbacks)
                            {
                                savedCoverUrl = await DownloadArtFileOnlyAsync(game.Id, false, u, ct);
                                if (savedCoverUrl != null) break;
                            }
                        }
                    }
                    if (needHero && !ct.IsCancellationRequested)
                    {
                        string[] heroFallbacks =
                        [
                            $"https://shared.fastly.steamstatic.com/store_item_assets/steam/apps/{appId}/library_hero.jpg",
                            $"https://shared.fastly.steamstatic.com/store_item_assets/steam/apps/{appId}/page_bg_generated_v6b.jpg",
                            $"https://shared.fastly.steamstatic.com/store_item_assets/steam/apps/{appId}/header.jpg"
                        ];
                        foreach (var u in heroFallbacks)
                        {
                            savedHeroUrl = await DownloadArtFileOnlyAsync(game.Id, true, u, ct);
                            if (savedHeroUrl != null) break;
                        }
                    }
                }

                // Multi-source cascade path (SteamGridDB -> Libretro -> Steam -> GOG -> XBOX -> RAWG)
                if ((needCover && savedCoverUrl == null) || (needHero && savedHeroUrl == null))
                {
                    var cleanQuery = CleanTitleForSearch(game.Name);
                    if (!string.IsNullOrWhiteSpace(cleanQuery))
                    {
                        var hint = game.Platform is "emulator" or "recomp" ? (game.AppId ?? game.PlatformLabel ?? game.Platform) : null;
                        var (ok, _, found, _) = await SearchGamesAsync(cleanQuery, apiKey, "all", rawgApiKey, hint);
                        if ((!ok || found.Count == 0) && !ct.IsCancellationRequested)
                        {
                            var shortQ = Regex.Split(cleanQuery, @"[:\-–—]")[0].Trim();
                            if (shortQ.Length >= 3 && !shortQ.Equals(cleanQuery, StringComparison.OrdinalIgnoreCase))
                                (ok, _, found, _) = await SearchGamesAsync(shortQ, apiKey, "all", rawgApiKey, hint);
                        }

                        if (ok && found.Count > 0 && !ct.IsCancellationRequested)
                        {
                            var best = PickBestMatch(cleanQuery, found);

                            if (needCover && savedCoverUrl == null)
                            {
                                var (aOk, assets, _) = await GetAssetsAsync(best.Id, best.Source, "grid", apiKey);
                                if (aOk && assets.Count > 0)
                                {
                                    foreach (var asset in assets.Take(4))
                                    {
                                        savedCoverUrl = await DownloadArtFileOnlyAsync(game.Id, false, asset.Url, ct);
                                        if (savedCoverUrl != null) break;
                                    }
                                }
                            }

                            if (needHero && savedHeroUrl == null && !ct.IsCancellationRequested)
                            {
                                var (hOk, hAssets, _) = await GetAssetsAsync(best.Id, best.Source, "hero", apiKey);
                                if (hOk && hAssets.Count > 0)
                                {
                                    foreach (var asset in hAssets.Take(3))
                                    {
                                        savedHeroUrl = await DownloadArtFileOnlyAsync(game.Id, true, asset.Url, ct);
                                        if (savedHeroUrl != null) break;
                                    }
                                }
                            }
                        }
                    }
                }

                if (savedCoverUrl != null || savedHeroUrl != null)
                {
                    var ts = DateTimeOffset.UtcNow.ToUnixTimeMilliseconds();
                    lock (_overrideLock)
                    {
                        if (!overrides.TryGetValue(game.Id, out var entry))
                            entry = new ArtOverrideEntry();
                        if (savedCoverUrl != null) entry.CoverUrl = savedCoverUrl;
                        if (savedHeroUrl != null) entry.HeroUrl = savedHeroUrl;
                        entry.UpdatedAt = ts;
                        overrides[game.Id] = entry;
                        unsaved++;
                        if (unsaved >= 5)
                        {
                            _store.SaveArtOverrides(overrides);
                            unsaved = 0;
                        }
                    }

                    if (savedCoverUrl != null)
                    {
                        _colors.Invalidate(game.Id);
                        _ = await _colors.GetOrExtractAsync(game.Id, savedCoverUrl, steamCacheDir);
                    }
                    Interlocked.Increment(ref updated);
                }
            }
            catch (OperationCanceledException) { }
            catch { }
            finally
            {
                var cur = Interlocked.Increment(ref processed);
                onProgress?.Invoke(cur, targets.Count, Volatile.Read(ref updated), item.Game.Name);
                sem.Release();
            }
        });

        try { await Task.WhenAll(tasks); }
        catch (OperationCanceledException) { }

        lock (_overrideLock)
        {
            if (unsaved > 0) _store.SaveArtOverrides(overrides);
        }

        result.UpdatedCount = updated;
        result.SkippedCount = Math.Max(0, targets.Count - updated);
        result.Cancelled = ct.IsCancellationRequested;
        return result;
    }

    private static async Task<bool> IsRemoteImageAliveAsync(string url, CancellationToken ct)
    {
        try
        {
            using var cts = CancellationTokenSource.CreateLinkedTokenSource(ct);
            cts.CancelAfter(TimeSpan.FromSeconds(4));
            using var req = new HttpRequestMessage(HttpMethod.Head, url);
            using var resp = await Http.SendAsync(req, HttpCompletionOption.ResponseHeadersRead, cts.Token);
            if (!resp.IsSuccessStatusCode) return false;
            var media = resp.Content.Headers.ContentType?.MediaType ?? "";
            return string.IsNullOrEmpty(media) || media.StartsWith("image/", StringComparison.OrdinalIgnoreCase);
        }
        catch { return false; }
    }

    private static async Task<string?> FetchSgdbFirstBySteamAppIdAsync(string steamAppId, bool isHero, string apiKey, CancellationToken ct)
    {
        try
        {
            var ep = isHero
                ? $"{BaseUrl}/heroes/steam/{steamAppId}?nsfw=false&humor=false"
                : $"{BaseUrl}/grids/steam/{steamAppId}?dimensions=600x900,342x482,660x930&nsfw=false&humor=false";
            using var req = new HttpRequestMessage(HttpMethod.Get, ep);
            req.Headers.Authorization = new AuthenticationHeaderValue("Bearer", apiKey);
            using var resp = await Http.SendAsync(req, ct);
            if (!resp.IsSuccessStatusCode) return null;
            var json = await resp.Content.ReadAsStringAsync(ct);
            using var doc = JsonDocument.Parse(json);
            if (doc.RootElement.TryGetProperty("data", out var arr) && arr.ValueKind == JsonValueKind.Array && arr.GetArrayLength() > 0)
                return arr[0].TryGetProperty("url", out var u) ? u.GetString() : null;
        }
        catch { }
        return null;
    }

    private async Task<string?> DownloadArtFileOnlyAsync(string gameId, bool isHero, string remoteUrl, CancellationToken ct)
    {
        if (string.IsNullOrWhiteSpace(remoteUrl)) return null;
        try
        {
            using var resp = await Http.GetAsync(remoteUrl, ct);
            if (!resp.IsSuccessStatusCode) return null;

            var ctHeader = resp.Content.Headers.ContentType?.MediaType ?? "";
            if (!ctHeader.StartsWith("image/", StringComparison.OrdinalIgnoreCase)) return null;

            var bytes = await resp.Content.ReadAsByteArrayAsync(ct);
            if (bytes.Length < 2048) return null;

            string ext = ".jpg";
            if (ctHeader.Contains("png", StringComparison.OrdinalIgnoreCase)) ext = ".png";
            else if (ctHeader.Contains("webp", StringComparison.OrdinalIgnoreCase)) ext = ".webp";

            var safeId = Regex.Replace(gameId, @"[^a-zA-Z0-9_-]", "_");
            var fileName = $"{safeId}-{(isHero ? "hero" : "cover")}{ext}";
            var destPath = Path.Combine(_store.CustomArtDir, fileName);
            await File.WriteAllBytesAsync(destPath, bytes, ct);

            var ts = DateTimeOffset.UtcNow.ToUnixTimeMilliseconds();
            return $"https://lume-art.local/{Uri.EscapeDataString(fileName)}?v={ts}";
        }
        catch { return null; }
    }

    private static string CleanTitleForSearch(string raw)
    {
        var s = raw ?? "";
        s = Regex.Replace(s, @"[®™©]", "");
        s = Regex.Replace(s, @"\.(iso|chd|rvz|nsp|xci|bin|cue|gba|nds|z64|n64|gcm|cso|zip|7z|exe)$", "", RegexOptions.IgnoreCase);
        s = Regex.Replace(s, @"\s*[\(\[][^)\]]*[\)\]]", " ");
        s = Regex.Replace(s, @"\b(Standard|Digital|Deluxe|Definitive|Complete|Game of the Year|GOTY|PC|Windows)\s+Edition\b", "", RegexOptions.IgnoreCase);
        s = Regex.Replace(s, @"\s+-\s+(Windows|PC|Standard)$", "", RegexOptions.IgnoreCase);
        s = Regex.Replace(s, @"\s+", " ").Trim();
        return s;
    }

    private static CoverSearchGameDto PickBestMatch(string query, List<CoverSearchGameDto> candidates)
    {
        var qNorm = NormalizeWords(query);
        var qTokens = qNorm.Split(' ', StringSplitOptions.RemoveEmptyEntries);

        CoverSearchGameDto best = candidates[0];
        double bestScore = -999;

        foreach (var c in candidates)
        {
            var cNorm = NormalizeWords(c.Name);
            double score = 0;

            if (cNorm == qNorm) score += 100;
            else if (cNorm.StartsWith(qNorm)) score += 60;
            else if (cNorm.Contains(qNorm)) score += 40;

            foreach (var tok in qTokens)
                if (cNorm.Contains(tok)) score += 12;

            // Small bonus for SteamGridDB / Libretro when quality matches
            if (c.Source == "sgdb") score += 10;
            else if (c.Source == "libretro") score += 6;

            if (Regex.IsMatch(c.Name, @"\b(soundtrack|ost|artbook|art book|demo|beta|test server|dlc|pack|upgrade|season pass)\b", RegexOptions.IgnoreCase) &&
                !Regex.IsMatch(query, @"\b(soundtrack|ost|demo|dlc)\b", RegexOptions.IgnoreCase))
                score -= 55;

            score -= Math.Abs(cNorm.Length - qNorm.Length) * 0.35;

            if (score > bestScore)
            {
                bestScore = score;
                best = c;
            }
        }
        return best;
    }

    private static string NormalizeWords(string s)
    {
        var clean = Regex.Replace((s ?? "").ToLowerInvariant(), @"[^a-z0-9\s]", " ");
        return Regex.Replace(clean, @"\s+", " ").Trim();
    }
}
