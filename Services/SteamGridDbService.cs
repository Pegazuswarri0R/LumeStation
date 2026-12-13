using System.Net.Http.Headers;
using System.Text.Json;
using System.Text.RegularExpressions;

namespace LumeConsole.Services;

public sealed class CoverSearchGameDto
{
    public string Id { get; set; } = "";
    public string Name { get; set; } = "";
    public string Source { get; set; } = "sgdb"; // sgdb | steam-public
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
/// Searches and downloads vertical covers (grids) and wide backgrounds (heroes)
/// using the official SteamGridDB API v2 (with automatic public Steam Store fallback when no API key is set).
/// </summary>
public sealed class SteamGridDbService
{
    private const string BaseUrl = "https://www.steamgriddb.com/api/v2";
    private static readonly HttpClient Http = CreateHttp();

    private readonly SettingsStore _store;
    private readonly ArtworkColorService _colors;
    private readonly object _overrideLock = new();

    public SteamGridDbService(SettingsStore store, ArtworkColorService colors)
    {
        _store = store;
        _colors = colors;
    }

    private static HttpClient CreateHttp()
    {
        var c = new HttpClient { Timeout = TimeSpan.FromSeconds(15) };
        c.DefaultRequestHeaders.UserAgent.ParseAdd("LumeConsole/1.2");
        return c;
    }

    public async Task<(bool Ok, string Source, List<CoverSearchGameDto> Games, string? Error)> SearchGamesAsync(string query, string? apiKey)
    {
        if (string.IsNullOrWhiteSpace(query))
            return (true, string.IsNullOrWhiteSpace(apiKey) ? "steam-public" : "sgdb", new(), null);

        var trimmedKey = apiKey?.Trim();
        if (!string.IsNullOrWhiteSpace(trimmedKey))
        {
            try
            {
                using var req = new HttpRequestMessage(HttpMethod.Get, $"{BaseUrl}/search/autocomplete/{Uri.EscapeDataString(query.Trim())}");
                req.Headers.Authorization = new AuthenticationHeaderValue("Bearer", trimmedKey);
                using var resp = await Http.SendAsync(req);

                if (resp.StatusCode == System.Net.HttpStatusCode.Unauthorized)
                    return (false, "sgdb", new(), "Chave API da SteamGridDB inválida. Verifique em steamgriddb.com/preferences/api.");

                resp.EnsureSuccessStatusCode();
                var json = await resp.Content.ReadAsStringAsync();
                using var doc = JsonDocument.Parse(json);

                var list = new List<CoverSearchGameDto>();
                if (doc.RootElement.TryGetProperty("data", out var data) && data.ValueKind == JsonValueKind.Array)
                {
                    foreach (var el in data.EnumerateArray().Take(12))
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

        // Public fallback via Steam Store Search API (works out-of-the-box with zero API key)
        try
        {
            var url = $"https://store.steampowered.com/api/storesearch/?term={Uri.EscapeDataString(query.Trim())}&l=portuguese&cc=br";
            var json = await Http.GetStringAsync(url);
            using var doc = JsonDocument.Parse(json);
            var list = new List<CoverSearchGameDto>();

            if (doc.RootElement.TryGetProperty("items", out var items) && items.ValueKind == JsonValueKind.Array)
            {
                foreach (var el in items.EnumerateArray().Take(12))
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
                        Thumb = tiny
                    });
                }
            }
            return (true, "steam-public", list, null);
        }
        catch (Exception ex)
        {
            return (false, "steam-public", new(), $"Erro na busca pública de capas: {ex.Message}");
        }
    }

    public async Task<(bool Ok, List<CoverAssetDto> Assets, string? Error)> GetAssetsAsync(
        string providerGameId,
        string source,
        string kind,
        string? apiKey)
    {
        var isHero = string.Equals(kind, "hero", StringComparison.OrdinalIgnoreCase);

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
                            Height = el.TryGetProperty("height", out var h) && h.TryGetInt32(out var hi) ? hi : 0,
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
    /// (preserving 100% of working & manual covers!), and downloads valid replacements.
    /// </summary>
    public async Task<AutoCoversResult> AutoFetchMissingCoversAsync(
        List<GameItem> games,
        string? apiKey,
        string? steamCacheDir,
        Action<int, int, int, string>? onProgress,
        CancellationToken ct)
    {
        var overrides = _store.LoadArtOverrides();
        var targets = new List<(GameItem Game, bool NeedCover, bool NeedHero)>();
        var targetLock = new object();

        // Phase 1: Fast parallel audit (HTTP HEAD) to catch empty OR broken/404 remote covers (e.g. older Steam games lacking library_600x900.jpg)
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
                            finally
                            {
                                checkSem.Release();
                            }
                        }
                    }
                }

                bool needHero = !hasManualHero && string.IsNullOrWhiteSpace(g.HeroUrl);

                if (needCover || needHero)
                {
                    lock (targetLock)
                        targets.Add((g, needCover, needHero));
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

        // Phase 2: Download valid replacements for every truly missing / 404 cover & missing hero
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

                // Fast path for Steam games with known AppID (handles older Steam titles missing library_600x900.jpg)
                if (game.Platform.Equals("steam", StringComparison.OrdinalIgnoreCase) &&
                    !string.IsNullOrWhiteSpace(game.AppId))
                {
                    var appId = Uri.EscapeDataString(game.AppId);
                    if (needCover)
                    {
                        // If SteamGridDB key is present, try official SteamGridDB vertical cover by Steam AppID first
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

                // General title search path (Epic, GOG, Xbox, Prime, EA, Recomps, Emulators, PC Local, or Steam fallback)
                if ((needCover && savedCoverUrl == null) || (needHero && savedHeroUrl == null))
                {
                    var cleanQuery = CleanTitleForSearch(game.Name);
                    if (!string.IsNullOrWhiteSpace(cleanQuery))
                    {
                        var (ok, source, found, _) = await SearchGamesAsync(cleanQuery, apiKey);
                        if (!ok || found.Count == 0)
                        {
                            var shortQ = Regex.Split(cleanQuery, @"[:\-–—]")[0].Trim();
                            if (shortQ.Length >= 3 && !shortQ.Equals(cleanQuery, StringComparison.OrdinalIgnoreCase))
                                (ok, source, found, _) = await SearchGamesAsync(shortQ, apiKey);
                        }

                        if (ok && found.Count > 0 && !ct.IsCancellationRequested)
                        {
                            var best = PickBestMatch(cleanQuery, found);

                            if (needCover && savedCoverUrl == null)
                            {
                                var (aOk, assets, _) = await GetAssetsAsync(best.Id, source, "grid", apiKey);
                                if (aOk && assets.Count > 0)
                                {
                                    foreach (var asset in assets.Take(4))
                                    {
                                        savedCoverUrl = await DownloadArtFileOnlyAsync(game.Id, false, asset.Url, ct);
                                        if (savedCoverUrl != null) break;
                                    }
                                }
                                if (savedCoverUrl == null && source == "steam-public")
                                {
                                    savedCoverUrl = await DownloadArtFileOnlyAsync(
                                        game.Id, false,
                                        $"https://shared.fastly.steamstatic.com/store_item_assets/steam/apps/{Uri.EscapeDataString(best.Id)}/capsule_616x353.jpg",
                                        ct) ?? await DownloadArtFileOnlyAsync(
                                        game.Id, false,
                                        $"https://shared.fastly.steamstatic.com/store_item_assets/steam/apps/{Uri.EscapeDataString(best.Id)}/header.jpg",
                                        ct);
                                }
                            }

                            if (needHero && savedHeroUrl == null && !ct.IsCancellationRequested)
                            {
                                var (hOk, hAssets, _) = await GetAssetsAsync(best.Id, source, "hero", apiKey);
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

        try
        {
            await Task.WhenAll(tasks);
        }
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
        catch
        {
            return false;
        }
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
        catch
        {
            return null;
        }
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

            // Penalize soundtracks / demos / artbooks / DLC bundles when searching base game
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
