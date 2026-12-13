using System.Net;
using System.Net.Http.Headers;
using System.Text.Json;
using System.Text.RegularExpressions;

namespace LumeConsole.Services;

public sealed class GameSynopsisDto
{
    public string GameId { get; set; } = "";
    public string Summary { get; set; } = "";
    public string Source { get; set; } = ""; // "Steam Store BR" | "Resumo IA" | "Wikipedia PT" | "Catálogo Recomp"
    public string Genres { get; set; } = "";
    public string Developer { get; set; } = "";
    public string ReleaseDate { get; set; } = "";
    public long CachedAt { get; set; }
}

/// <summary>
/// Fetches and caches concise Portuguese game synopses for the Details modal (triggered by X button on gamepad / keyboard):
///  - Steam games (and PC games present on Steam): fetches official Portuguese description from Steam Store BR API.
///  - Recomp / Emulator / Manual titles: uses AI-generated Portuguese summary (Pollinations text API + Wikipedia PT-BR fallback + smart local fallback).
/// </summary>
public sealed class GameSynopsisService
{
    private static readonly JsonSerializerOptions JsonOpts = new()
    {
        PropertyNamingPolicy = JsonNamingPolicy.CamelCase,
        PropertyNameCaseInsensitive = true,
        WriteIndented = true
    };

    private static readonly HttpClient Http = CreateHttpClient();
    private readonly string _cachePath;
    private Dictionary<string, GameSynopsisDto> _cache = new(StringComparer.OrdinalIgnoreCase);
    private readonly object _lock = new();

    public GameSynopsisService(SettingsStore store)
    {
        _cachePath = Path.Combine(store.DataDir, "game-synopsis-cache.json");
        LoadCache();
    }

    private static HttpClient CreateHttpClient()
    {
        var h = new HttpClient { Timeout = TimeSpan.FromSeconds(10) };
        h.DefaultRequestHeaders.UserAgent.Add(new ProductInfoHeaderValue("LumeStation", "2.7.02"));
        h.DefaultRequestHeaders.AcceptLanguage.ParseAdd("pt-BR,pt;q=0.9,en;q=0.5");
        return h;
    }

    private void LoadCache()
    {
        try
        {
            if (File.Exists(_cachePath))
            {
                var loaded = JsonSerializer.Deserialize<Dictionary<string, GameSynopsisDto>>(File.ReadAllText(_cachePath), JsonOpts);
                if (loaded != null) _cache = new Dictionary<string, GameSynopsisDto>(loaded, StringComparer.OrdinalIgnoreCase);
            }
        }
        catch { }
    }

    private void SaveCache()
    {
        try
        {
            lock (_lock)
            {
                File.WriteAllText(_cachePath, JsonSerializer.Serialize(_cache, JsonOpts));
            }
        }
        catch { }
    }

    public async Task<GameSynopsisDto> GetSynopsisAsync(GameItem game, CancellationToken ct = default)
    {
        lock (_lock)
        {
            if (_cache.TryGetValue(game.Id, out var hit) && !string.IsNullOrWhiteSpace(hit.Summary))
                return hit;
        }

        GameSynopsisDto? fetched = null;
        var plat = (game.Platform ?? "").ToLowerInvariant();
        bool isRecompOrEmu = plat is "recomp" or "emulator" || game.Id.StartsWith("recomp:", StringComparison.OrdinalIgnoreCase) || game.Id.StartsWith("emu:", StringComparison.OrdinalIgnoreCase);

        // 1. Direct Steam AppId -> official Steam Store BR summary!
        if (plat == "steam" && !string.IsNullOrWhiteSpace(game.AppId))
        {
            fetched = await FetchFromSteamAppIdAsync(game.Id, game.AppId, ct);
        }

        // 2. Non-Steam store games (Xbox, Epic, GOG, Prime, EA, custom PC) -> try Steam Store BR search first for official Portuguese store synopsis
        if (fetched == null && !isRecompOrEmu)
        {
            var matchedAppId = await SearchSteamAppIdAsync(game.Name, ct);
            if (!string.IsNullOrWhiteSpace(matchedAppId))
                fetched = await FetchFromSteamAppIdAsync(game.Id, matchedAppId, ct);
        }

        // 3. Recomp / Emulator / Titles not on Steam -> AI summary in Portuguese (with Wikipedia PT-BR fallback!)
        if (fetched == null)
        {
            fetched = await FetchAiSummaryAsync(game, isRecompOrEmu, ct);
        }

        if (fetched == null)
        {
            fetched = await FetchWikipediaPtSummaryAsync(game, ct);
        }

        fetched ??= BuildFallbackSynopsis(game, isRecompOrEmu);

        lock (_lock)
        {
            _cache[game.Id] = fetched;
        }
        SaveCache();
        return fetched;
    }

    private static async Task<string?> SearchSteamAppIdAsync(string title, CancellationToken ct)
    {
        try
        {
            var clean = CleanGameTitle(title);
            if (string.IsNullOrWhiteSpace(clean)) return null;
            var url = $"https://store.steampowered.com/api/storesearch/?term={Uri.EscapeDataString(clean)}&l=portuguese&cc=br";
            using var resp = await Http.GetAsync(url, ct);
            if (!resp.IsSuccessStatusCode) return null;
            using var doc = JsonDocument.Parse(await resp.Content.ReadAsStringAsync(ct));
            if (doc.RootElement.TryGetProperty("items", out var items) && items.ValueKind == JsonValueKind.Array)
            {
                foreach (var it in items.EnumerateArray())
                {
                    var name = it.TryGetProperty("name", out var n) ? n.GetString() ?? "" : "";
                    if (it.TryGetProperty("id", out var idEl) && idEl.TryGetInt32(out var appId))
                    {
                        if (TitleLooselyMatches(clean, name))
                            return appId.ToString();
                    }
                }
            }
        }
        catch { }
        return null;
    }

    private static async Task<GameSynopsisDto?> FetchFromSteamAppIdAsync(string gameId, string appId, CancellationToken ct)
    {
        try
        {
            var url = $"https://store.steampowered.com/api/appdetails?appids={Uri.EscapeDataString(appId)}&l=portuguese&cc=br";
            using var resp = await Http.GetAsync(url, ct);
            if (!resp.IsSuccessStatusCode) return null;
            using var doc = JsonDocument.Parse(await resp.Content.ReadAsStringAsync(ct));
            if (!doc.RootElement.TryGetProperty(appId, out var entry)) return null;
            if (!entry.TryGetProperty("success", out var suc) || !suc.GetBoolean()) return null;
            if (!entry.TryGetProperty("data", out var data)) return null;

            var shortDesc = data.TryGetProperty("short_description", out var sd) ? StripHtml(sd.GetString()) : "";
            if (string.IsNullOrWhiteSpace(shortDesc)) return null;

            string genres = "";
            if (data.TryGetProperty("genres", out var gArr) && gArr.ValueKind == JsonValueKind.Array)
            {
                var gList = new List<string>();
                foreach (var g in gArr.EnumerateArray())
                {
                    if (g.TryGetProperty("description", out var d) && d.GetString() is { Length: > 0 } ds)
                        gList.Add(ds);
                }
                genres = string.Join(" · ", gList.Take(3));
            }

            string dev = "";
            if (data.TryGetProperty("developers", out var dArr) && dArr.ValueKind == JsonValueKind.Array)
            {
                foreach (var d in dArr.EnumerateArray())
                {
                    if (d.GetString() is { Length: > 0 } ds) { dev = ds; break; }
                }
            }

            string rel = "";
            if (data.TryGetProperty("release_date", out var rd) && rd.TryGetProperty("date", out var dt))
                rel = dt.GetString() ?? "";

            return new GameSynopsisDto
            {
                GameId = gameId,
                Summary = shortDesc,
                Source = "Steam Store BR",
                Genres = genres,
                Developer = dev,
                ReleaseDate = rel,
                CachedAt = DateTimeOffset.UtcNow.ToUnixTimeMilliseconds()
            };
        }
        catch { return null; }
    }

    private static async Task<GameSynopsisDto?> FetchAiSummaryAsync(GameItem game, bool isRecompOrEmu, CancellationToken ct)
    {
        try
        {
            var clean = CleanGameTitle(game.Name);
            var context = isRecompOrEmu
                ? $"Este título está rodando no PC via {(game.PlatformLabel ?? "Recomp / Emulador")}."
                : $"Plataforma: {game.PlatformLabel ?? "PC"}.";
            var prompt = $"Escreva um resumo curto e envolvente em português do Brasil (2 a 3 frases, máximo 360 caracteres, sem markdown e sem título) sobre o videogame \"{clean}\". {context} Destaque gênero, estilo de gameplay e o que torna o jogo marcante.";
            var url = $"https://text.pollinations.ai/{Uri.EscapeDataString(prompt)}?model=openai&seed=42";

            using var quick = new HttpClient { Timeout = TimeSpan.FromSeconds(8) };
            quick.DefaultRequestHeaders.UserAgent.Add(new ProductInfoHeaderValue("LumeStation", "2.7.02"));
            using var resp = await quick.GetAsync(url, ct);
            if (!resp.IsSuccessStatusCode) return null;
            var txt = (await resp.Content.ReadAsStringAsync(ct)).Trim();
            txt = Regex.Replace(txt, @"\s+", " ").Trim('"', ' ');
            if (txt.Length < 40 || txt.Contains("<html", StringComparison.OrdinalIgnoreCase) || txt.Contains("502 Bad Gateway", StringComparison.OrdinalIgnoreCase))
                return null;
            if (txt.Length > 480) txt = txt[..477].TrimEnd() + "...";

            return new GameSynopsisDto
            {
                GameId = game.Id,
                Summary = txt,
                Source = isRecompOrEmu ? "Resumo IA (Recomp / Emulador)" : "Resumo IA",
                Genres = game.PlatformLabel ?? "PC",
                CachedAt = DateTimeOffset.UtcNow.ToUnixTimeMilliseconds()
            };
        }
        catch { return null; }
    }

    private static async Task<GameSynopsisDto?> FetchWikipediaPtSummaryAsync(GameItem game, CancellationToken ct)
    {
        try
        {
            var clean = CleanGameTitle(game.Name);
            var url = $"https://pt.wikipedia.org/api/rest_v1/page/summary/{Uri.EscapeDataString(clean.Replace(' ', '_'))}";
            using var resp = await Http.GetAsync(url, ct);
            if (!resp.IsSuccessStatusCode) return null;
            using var doc = JsonDocument.Parse(await resp.Content.ReadAsStringAsync(ct));
            var extract = doc.RootElement.TryGetProperty("extract", out var ex) ? ex.GetString() ?? "" : "";
            extract = Regex.Replace(extract, @"\s+", " ").Trim();
            if (extract.Length < 35) return null;
            if (extract.Length > 440) extract = extract[..437].TrimEnd() + "...";

            return new GameSynopsisDto
            {
                GameId = game.Id,
                Summary = extract,
                Source = "Wikipedia PT-BR",
                Genres = game.PlatformLabel ?? "Clássico",
                CachedAt = DateTimeOffset.UtcNow.ToUnixTimeMilliseconds()
            };
        }
        catch { return null; }
    }

    private static GameSynopsisDto BuildFallbackSynopsis(GameItem game, bool isRecompOrEmu)
    {
        var label = game.PlatformLabel ?? "PC";
        var summary = isRecompOrEmu
            ? $"{game.Name} — clássico rodando no LumeStation via {label}, com suporte completo a controle XInput, capas personalizadas e execução direta em modo console."
            : $"{game.Name} — disponível na sua biblioteca {label} integrada ao LumeStation, pronto para jogar com controle ou teclado.";

        return new GameSynopsisDto
        {
            GameId = game.Id,
            Summary = summary,
            Source = label,
            Genres = label,
            CachedAt = DateTimeOffset.UtcNow.ToUnixTimeMilliseconds()
        };
    }

    private static string CleanGameTitle(string raw)
    {
        var s = raw ?? "";
        s = Regex.Replace(s, @"\s*[\(\[].*?[\)\]]", "");
        s = Regex.Replace(s, @"[™®©]", "");
        s = Regex.Replace(s, @"\b(recomp|recompile|recompiled|port|pc port|hd|remastered)\b", "", RegexOptions.IgnoreCase);
        return Regex.Replace(s, @"\s+", " ").Trim();
    }

    private static bool TitleLooselyMatches(string query, string candidate)
    {
        var a = Regex.Replace(query.ToLowerInvariant(), @"[^a-z0-9]", "");
        var b = Regex.Replace(candidate.ToLowerInvariant(), @"[^a-z0-9]", "");
        if (string.IsNullOrEmpty(a) || string.IsNullOrEmpty(b)) return false;
        return b.Contains(a) || a.Contains(b);
    }

    private static string StripHtml(string? html)
    {
        if (string.IsNullOrWhiteSpace(html)) return "";
        var plain = Regex.Replace(html, "<.*?>", " ");
        plain = WebUtility.HtmlDecode(plain);
        return Regex.Replace(plain, @"\s+", " ").Trim();
    }
}
