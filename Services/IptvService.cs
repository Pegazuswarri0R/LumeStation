using System.Text.Json;
using System.Text.RegularExpressions;

namespace LumeConsole.Services;

public sealed class IptvSourceConfig
{
    public string Id { get; set; } = "";
    public string Name { get; set; } = "";
    public string Type { get; set; } = "xtream"; // xtream | m3u
    public string ServerUrl { get; set; } = "";  // DNS/host for Xtream OR full M3U8 URL/local path
    public string Username { get; set; } = "";
    public string Password { get; set; } = "";
    public long AddedAt { get; set; }
}

public sealed class IptvMediaItem
{
    public string Id { get; set; } = "";
    public string SourceId { get; set; } = "";
    public string Kind { get; set; } = "live"; // live | movie | series
    public string Title { get; set; } = "";
    public string Category { get; set; } = "Geral";
    public string? PosterUrl { get; set; }
    public string? BackdropUrl { get; set; }
    public string? StreamUrl { get; set; }
    public string? StreamId { get; set; }
    public string? ContainerExt { get; set; }
    public string? Rating { get; set; }
    public string? Year { get; set; }
    public string? Plot { get; set; }
    public int SeasonCount { get; set; }
    public int EpisodeCount { get; set; }
}

public sealed class IptvEpisodeDto
{
    public string Id { get; set; } = "";
    public int Season { get; set; }
    public int EpisodeNum { get; set; }
    public string Title { get; set; } = "";
    public string StreamUrl { get; set; } = "";
    public string? ThumbUrl { get; set; }
    public string? Duration { get; set; }
}

public sealed class IptvWatchProgress
{
    public string ItemId { get; set; } = "";
    public string Title { get; set; } = "";
    public string SubTitle { get; set; } = "";
    public string Kind { get; set; } = "movie";
    public string? PosterUrl { get; set; }
    public string StreamUrl { get; set; } = "";
    public double PositionSec { get; set; }
    public double DurationSec { get; set; }
    public long UpdatedAt { get; set; }
}

public sealed class IptvProfileData
{
    public string ActiveSourceId { get; set; } = "";
    public List<IptvSourceConfig> Sources { get; set; } = new();
    public List<string> MyListIds { get; set; } = new();
    public List<IptvWatchProgress> ContinueWatching { get; set; } = new();
}

/// <summary>
/// Full-featured IPTV manager supporting Xtream Codes (DNS/URL + login + password)
/// and M3U/M3U8 playlists (URL or local file), with Watch History, My List, and fast paged querying.
/// </summary>
public sealed class IptvService
{
    private static readonly HttpClient Http = CreateHttp();
    private static readonly JsonSerializerOptions JsonOpts = new()
    {
        WriteIndented = true,
        PropertyNamingPolicy = JsonNamingPolicy.CamelCase,
        PropertyNameCaseInsensitive = true
    };

    private readonly SettingsStore _store;
    private IptvProfileData _data = new();
    private List<IptvMediaItem> _live = new();
    private List<IptvMediaItem> _movies = new();
    private List<IptvMediaItem> _series = new();
    private Dictionary<string, List<IptvEpisodeDto>> _m3uSeriesEpisodes = new(StringComparer.OrdinalIgnoreCase);
    private string _loadedSourceId = "";

    public IptvService(SettingsStore store)
    {
        _store = store;
        ReloadForActiveProfile();
    }

    private static HttpClient CreateHttp()
    {
        var handler = new HttpClientHandler
        {
            AutomaticDecompression = System.Net.DecompressionMethods.All,
            ServerCertificateCustomValidationCallback = (_, _, _, _) => true
        };
        var c = new HttpClient(handler) { Timeout = TimeSpan.FromSeconds(30) };
        c.DefaultRequestHeaders.UserAgent.ParseAdd("LumeConsole/2.0 IPTV");
        return c;
    }

    public void ReloadForActiveProfile()
    {
        _live.Clear();
        _movies.Clear();
        _series.Clear();
        _m3uSeriesEpisodes.Clear();
        _loadedSourceId = "";
        try
        {
            if (File.Exists(_store.IptvConfigPath))
                _data = JsonSerializer.Deserialize<IptvProfileData>(File.ReadAllText(_store.IptvConfigPath), JsonOpts) ?? new();
            else
                _data = new();
        }
        catch
        {
            _data = new();
        }
    }

    private void Save()
    {
        try { File.WriteAllText(_store.IptvConfigPath, JsonSerializer.Serialize(_data, JsonOpts)); }
        catch { }
    }

    public object GetOverviewPayload()
    {
        var active = _data.Sources.FirstOrDefault(s => s.Id == _data.ActiveSourceId) ?? _data.Sources.FirstOrDefault();
        var myListSet = new HashSet<string>(_data.MyListIds, StringComparer.OrdinalIgnoreCase);

        // Featured hero banners (top rated movies/series with poster/backdrop)
        var featured = _movies.Concat(_series)
            .Where(x => !string.IsNullOrWhiteSpace(x.PosterUrl) || !string.IsNullOrWhiteSpace(x.BackdropUrl))
            .OrderByDescending(x => ParseRating(x.Rating))
            .Take(8)
            .ToList();

        var topMovies = _movies
            .OrderByDescending(x => ParseRating(x.Rating))
            .Take(10)
            .ToList();

        var topSeries = _series
            .OrderByDescending(x => ParseRating(x.Rating))
            .Take(10)
            .ToList();

        var liveHighlights = _live.Take(18).ToList();

        var myListLive = _live.Where(x => myListSet.Contains(x.Id)).ToList();
        var myListMovies = _movies.Where(x => myListSet.Contains(x.Id)).ToList();
        var myListSeries = _series.Where(x => myListSet.Contains(x.Id)).ToList();
        var myList = myListLive.Concat(myListMovies).Concat(myListSeries).ToList();

        static List<object> BuildAllCategories(List<IptvMediaItem> items) =>
            items
                .GroupBy(x => string.IsNullOrWhiteSpace(x.Category) ? "Geral" : x.Category.Trim(), StringComparer.OrdinalIgnoreCase)
                .Select(g => (object)new { name = g.First().Category, count = g.Count() })
                .ToList();

        var contList = _data.ContinueWatching.OrderByDescending(c => c.UpdatedAt).Take(20).ToList();

        return new
        {
            sources = _data.Sources,
            activeSourceId = active?.Id ?? "",
            loaded = !string.IsNullOrEmpty(_loadedSourceId) && _loadedSourceId == (active?.Id ?? ""),
            counts = new { live = _live.Count, movies = _movies.Count, series = _series.Count },
            favCounts = new { live = myListLive.Count, movie = myListMovies.Count, series = myListSeries.Count },
            recentCounts = new
            {
                live = contList.Count(c => string.Equals(c.Kind, "live", StringComparison.OrdinalIgnoreCase)),
                movie = contList.Count(c => string.Equals(c.Kind, "movie", StringComparison.OrdinalIgnoreCase)),
                series = contList.Count(c => string.Equals(c.Kind, "series", StringComparison.OrdinalIgnoreCase))
            },
            featured,
            continueWatching = contList,
            topMovies,
            topSeries,
            liveHighlights,
            myList,
            myListGrouped = new { live = myListLive, movie = myListMovies, series = myListSeries },
            myListIds = _data.MyListIds,
            categories = new
            {
                live = BuildAllCategories(_live),
                movie = BuildAllCategories(_movies),
                series = BuildAllCategories(_series)
            }
        };
    }

    public object QueryItems(string kind, string? category, string? search, int limit = 160)
    {
        var k = (kind ?? "all").ToLowerInvariant();
        var mySet = new HashSet<string>(_data.MyListIds, StringComparer.OrdinalIgnoreCase);

        List<IptvMediaItem> pool = k switch
        {
            "live" => _live,
            "movie" => _movies,
            "series" => _series,
            "mylist" => _live.Where(x => mySet.Contains(x.Id))
                .Concat(_movies.Where(x => mySet.Contains(x.Id)))
                .Concat(_series.Where(x => mySet.Contains(x.Id)))
                .ToList(),
            _ => _live.Concat(_movies).Concat(_series).ToList()
        };

        IEnumerable<IptvMediaItem> q = pool;
        if (!string.IsNullOrWhiteSpace(category))
        {
            if (category.Equals("__favorites__", StringComparison.OrdinalIgnoreCase))
            {
                q = q.Where(x => mySet.Contains(x.Id));
            }
            else if (category.Equals("__recent__", StringComparison.OrdinalIgnoreCase))
            {
                var recentIds = _data.ContinueWatching
                    .OrderByDescending(c => c.UpdatedAt)
                    .Select(c => c.ItemId)
                    .ToList();
                var byId = pool.ToDictionary(x => x.Id, StringComparer.OrdinalIgnoreCase);
                var matched = new List<IptvMediaItem>();
                foreach (var rid in recentIds)
                {
                    if (byId.TryGetValue(rid, out var item)) matched.Add(item);
                }
                q = matched;
            }
            else if (!category.Equals("all", StringComparison.OrdinalIgnoreCase))
            {
                q = q.Where(x => x.Category.Equals(category, StringComparison.OrdinalIgnoreCase));
            }
        }

        if (!string.IsNullOrWhiteSpace(search))
        {
            var term = search.Trim();
            q = q.Where(x => x.Title.Contains(term, StringComparison.OrdinalIgnoreCase) ||
                             x.Category.Contains(term, StringComparison.OrdinalIgnoreCase));
        }

        var list = q.Take(Math.Clamp(limit, 20, 400)).ToList();
        return new { ok = true, items = list, total = pool.Count };
    }

    public async Task<(bool Ok, string Message, IptvSourceConfig? Source)> AddAndLoadSourceAsync(
        string name, string type, string serverUrl, string username, string password)
    {
        var cleanUrl = (serverUrl ?? "").Trim();
        if (string.IsNullOrWhiteSpace(cleanUrl))
            return (false, "Informe o endereço/DNS ou URL da lista M3U8.", null);

        var kind = (type ?? "xtream").ToLowerInvariant() == "m3u" ? "m3u" : "xtream";
        if (kind == "xtream")
        {
            if (!cleanUrl.StartsWith("http://", StringComparison.OrdinalIgnoreCase) &&
                !cleanUrl.StartsWith("https://", StringComparison.OrdinalIgnoreCase))
                cleanUrl = "http://" + cleanUrl;
            cleanUrl = cleanUrl.TrimEnd('/');
            if (string.IsNullOrWhiteSpace(username) || string.IsNullOrWhiteSpace(password))
                return (false, "Informe login e senha da conta IPTV (Xtream Codes).", null);
        }

        var src = new IptvSourceConfig
        {
            Id = $"iptv:{Guid.NewGuid():N}",
            Name = string.IsNullOrWhiteSpace(name) ? (kind == "xtream" ? "Lista Xtream IPTV" : "Lista M3U8") : name.Trim(),
            Type = kind,
            ServerUrl = cleanUrl,
            Username = (username ?? "").Trim(),
            Password = (password ?? "").Trim(),
            AddedAt = DateTimeOffset.UtcNow.ToUnixTimeMilliseconds()
        };

        var (ok, msg) = await LoadSourceInternalAsync(src);
        if (!ok) return (false, msg, null);

        _data.Sources.Add(src);
        _data.ActiveSourceId = src.Id;
        Save();
        return (true, msg, src);
    }

    public async Task<(bool Ok, string Message)> LoadActiveSourceAsync(string? sourceIdOverride = null)
    {
        if (!string.IsNullOrWhiteSpace(sourceIdOverride))
            _data.ActiveSourceId = sourceIdOverride;

        var src = _data.Sources.FirstOrDefault(s => s.Id == _data.ActiveSourceId) ?? _data.Sources.FirstOrDefault();
        if (src == null) return (false, "Nenhuma lista IPTV cadastrada.");

        _data.ActiveSourceId = src.Id;
        Save();
        return await LoadSourceInternalAsync(src);
    }

    public bool RemoveSource(string sourceId)
    {
        int removed = _data.Sources.RemoveAll(s => s.Id == sourceId);
        if (removed == 0) return false;
        if (_data.ActiveSourceId == sourceId)
        {
            _data.ActiveSourceId = _data.Sources.FirstOrDefault()?.Id ?? "";
            _live.Clear(); _movies.Clear(); _series.Clear();
            _loadedSourceId = "";
        }
        Save();
        return true;
    }

    public bool ToggleMyList(string itemId)
    {
        if (string.IsNullOrWhiteSpace(itemId)) return false;
        int idx = _data.MyListIds.FindIndex(x => x.Equals(itemId, StringComparison.OrdinalIgnoreCase));
        bool added;
        if (idx >= 0) { _data.MyListIds.RemoveAt(idx); added = false; }
        else { _data.MyListIds.Insert(0, itemId); added = true; }
        Save();
        return added;
    }

    public void SaveWatchProgress(IptvWatchProgress prog)
    {
        if (string.IsNullOrWhiteSpace(prog.ItemId) || string.IsNullOrWhiteSpace(prog.StreamUrl)) return;
        prog.UpdatedAt = DateTimeOffset.UtcNow.ToUnixTimeMilliseconds();
        _data.ContinueWatching.RemoveAll(c => c.ItemId.Equals(prog.ItemId, StringComparison.OrdinalIgnoreCase));
        _data.ContinueWatching.Insert(0, prog);
        if (_data.ContinueWatching.Count > 24)
            _data.ContinueWatching.RemoveRange(24, _data.ContinueWatching.Count - 24);
        Save();
    }

    public async Task<(bool Ok, List<IptvEpisodeDto> Episodes, string? Plot, string? Backdrop, string? Error)> GetSeriesEpisodesAsync(string seriesStreamId)
    {
        // Fast path: M3U grouped series episodes (instant, 0ms!)
        if (!string.IsNullOrWhiteSpace(seriesStreamId) &&
            _m3uSeriesEpisodes.TryGetValue(seriesStreamId, out var m3uEps) && m3uEps.Count > 0)
        {
            var parent = _series.FirstOrDefault(s => string.Equals(s.StreamId, seriesStreamId, StringComparison.OrdinalIgnoreCase));
            var seasons = m3uEps.Select(e => e.Season).Distinct().Count();
            var infoTxt = $"{seasons} temporada{(seasons == 1 ? "" : "s")} · {m3uEps.Count} episódio{(m3uEps.Count == 1 ? "" : "s")} disponíveis nesta lista.";
            return (true, m3uEps, parent?.Plot ?? infoTxt, parent?.BackdropUrl ?? parent?.PosterUrl, null);
        }

        var src = _data.Sources.FirstOrDefault(s => s.Id == _data.ActiveSourceId);
        if (src == null || src.Type != "xtream")
            return (false, new(), null, null, "Episódios sob demanda disponíveis para listas Xtream Codes.");

        try
        {
            var baseApi = $"{src.ServerUrl}/player_api.php?username={Uri.EscapeDataString(src.Username)}&password={Uri.EscapeDataString(src.Password)}";
            var json = await Http.GetStringAsync($"{baseApi}&action=get_series_info&series_id={Uri.EscapeDataString(seriesStreamId)}");
            using var doc = JsonDocument.Parse(json);
            var root = doc.RootElement;

            string? plot = null;
            string? backdrop = null;
            if (root.TryGetProperty("info", out var info) && info.ValueKind == JsonValueKind.Object)
            {
                if (info.TryGetProperty("plot", out var pl)) plot = pl.GetString();
                if (info.TryGetProperty("backdrop_path", out var bp) && bp.ValueKind == JsonValueKind.Array && bp.GetArrayLength() > 0)
                    backdrop = bp[0].GetString();
            }

            var list = new List<IptvEpisodeDto>();
            if (root.TryGetProperty("episodes", out var epsObj) && epsObj.ValueKind == JsonValueKind.Object)
            {
                foreach (var seasonProp in epsObj.EnumerateObject())
                {
                    int.TryParse(seasonProp.Name, out int seasonNum);
                    if (seasonProp.Value.ValueKind != JsonValueKind.Array) continue;
                    foreach (var ep in seasonProp.Value.EnumerateArray())
                    {
                        var eid = ep.TryGetProperty("id", out var idEl) ? idEl.ToString() : "";
                        var title = ep.TryGetProperty("title", out var tEl) ? tEl.GetString() ?? $"Episódio" : "Episódio";
                        var ext = ep.TryGetProperty("container_extension", out var exEl) ? exEl.GetString() ?? "mp4" : "mp4";
                        int epNum = ep.TryGetProperty("episode_num", out var enEl) && int.TryParse(enEl.ToString(), out var n) ? n : 0;
                        string? thumb = null;
                        string? dur = null;
                        if (ep.TryGetProperty("info", out var ei) && ei.ValueKind == JsonValueKind.Object)
                        {
                            if (ei.TryGetProperty("movie_image", out var mi)) thumb = mi.GetString();
                            if (ei.TryGetProperty("duration", out var du)) dur = du.GetString();
                        }
                        if (string.IsNullOrWhiteSpace(eid)) continue;

                        list.Add(new IptvEpisodeDto
                        {
                            Id = $"{src.Id}:ep:{eid}",
                            Season = seasonNum > 0 ? seasonNum : 1,
                            EpisodeNum = epNum,
                            Title = title,
                            ThumbUrl = thumb,
                            Duration = dur,
                            StreamUrl = $"{src.ServerUrl}/series/{Uri.EscapeDataString(src.Username)}/{Uri.EscapeDataString(src.Password)}/{eid}.{ext}"
                        });
                    }
                }
            }

            return (true, list.OrderBy(e => e.Season).ThenBy(e => e.EpisodeNum).ToList(), plot, backdrop, null);
        }
        catch (Exception ex)
        {
            return (false, new(), null, null, ex.Message);
        }
    }

    private async Task<(bool Ok, string Message)> LoadSourceInternalAsync(IptvSourceConfig src)
    {
        if (src.Type == "m3u")
            return await LoadM3uSourceAsync(src);
        return await LoadXtreamSourceAsync(src);
    }

    private async Task<(bool Ok, string Message)> LoadXtreamSourceAsync(IptvSourceConfig src)
    {
        try
        {
            var baseApi = $"{src.ServerUrl}/player_api.php?username={Uri.EscapeDataString(src.Username)}&password={Uri.EscapeDataString(src.Password)}";
            var authJson = await Http.GetStringAsync(baseApi);
            using (var authDoc = JsonDocument.Parse(authJson))
            {
                if (authDoc.RootElement.TryGetProperty("user_info", out var ui) &&
                    ui.TryGetProperty("auth", out var authVal) && authVal.ToString() == "0")
                {
                    return (false, "Login ou senha IPTV recusados pelo servidor.");
                }
            }

            // Fetch categories + streams in parallel
            var tLiveCats = FetchCategoryMapAsync($"{baseApi}&action=get_live_categories");
            var tVodCats = FetchCategoryMapAsync($"{baseApi}&action=get_vod_categories");
            var tSerCats = FetchCategoryMapAsync($"{baseApi}&action=get_series_categories");
            var tLive = TryGetStringAsync($"{baseApi}&action=get_live_streams");
            var tVod = TryGetStringAsync($"{baseApi}&action=get_vod_streams");
            var tSer = TryGetStringAsync($"{baseApi}&action=get_series");

            await Task.WhenAll(tLiveCats, tVodCats, tSerCats, tLive, tVod, tSer);

            var liveCats = tLiveCats.Result;
            var vodCats = tVodCats.Result;
            var serCats = tSerCats.Result;

            var newLive = ParseXtreamStreams(src, tLive.Result, "live", liveCats);
            var newMovies = ParseXtreamStreams(src, tVod.Result, "movie", vodCats);
            var newSeries = ParseXtreamStreams(src, tSer.Result, "series", serCats);

            _live = newLive;
            _movies = newMovies;
            _series = newSeries;
            _loadedSourceId = src.Id;

            return (true, $"Xtream conectado! {_live.Count} canais, {_movies.Count} filmes e {_series.Count} séries.");
        }
        catch (Exception ex)
        {
            return (false, $"Erro ao conectar no servidor IPTV: {ex.Message}");
        }
    }

    private static async Task<Dictionary<string, string>> FetchCategoryMapAsync(string url)
    {
        var map = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);
        var json = await TryGetStringAsync(url);
        if (string.IsNullOrWhiteSpace(json)) return map;
        try
        {
            using var doc = JsonDocument.Parse(json);
            if (doc.RootElement.ValueKind != JsonValueKind.Array) return map;
            foreach (var el in doc.RootElement.EnumerateArray())
            {
                var id = el.TryGetProperty("category_id", out var c) ? c.ToString() : "";
                var name = el.TryGetProperty("category_name", out var n) ? n.GetString() ?? "" : "";
                if (!string.IsNullOrWhiteSpace(id) && !string.IsNullOrWhiteSpace(name))
                    map[id] = name.Trim();
            }
        }
        catch { }
        return map;
    }

    private static List<IptvMediaItem> ParseXtreamStreams(
        IptvSourceConfig src, string? json, string kind, Dictionary<string, string> catMap)
    {
        var list = new List<IptvMediaItem>();
        if (string.IsNullOrWhiteSpace(json)) return list;
        try
        {
            using var doc = JsonDocument.Parse(json);
            if (doc.RootElement.ValueKind != JsonValueKind.Array) return list;

            var u = Uri.EscapeDataString(src.Username);
            var p = Uri.EscapeDataString(src.Password);

            foreach (var el in doc.RootElement.EnumerateArray())
            {
                var name = el.TryGetProperty("name", out var n) ? n.GetString()?.Trim() : null;
                if (string.IsNullOrWhiteSpace(name)) continue;

                var streamId = kind == "series"
                    ? (el.TryGetProperty("series_id", out var sid) ? sid.ToString() : "")
                    : (el.TryGetProperty("stream_id", out var idEl) ? idEl.ToString() : "");
                if (string.IsNullOrWhiteSpace(streamId)) continue;

                var catId = el.TryGetProperty("category_id", out var cid) ? cid.ToString() : "";
                var catName = catMap.TryGetValue(catId, out var cn) ? cn : "Geral";

                var ext = el.TryGetProperty("container_extension", out var ex) ? (ex.GetString() ?? "mp4") : "mp4";
                var icon = kind == "series"
                    ? (el.TryGetProperty("cover", out var cv) ? cv.GetString() : null)
                    : (el.TryGetProperty("stream_icon", out var si) ? si.GetString() : null);
                var rating = el.TryGetProperty("rating", out var rt) ? rt.ToString() : null;
                var plot = el.TryGetProperty("plot", out var pl) ? pl.GetString() : null;
                string? backdrop = null;
                if (el.TryGetProperty("backdrop_path", out var bp) && bp.ValueKind == JsonValueKind.Array && bp.GetArrayLength() > 0)
                    backdrop = bp[0].GetString();

                var yearMatch = Regex.Match(name, @"\((\d{4})\)");
                string? year = yearMatch.Success ? yearMatch.Groups[1].Value : null;

                string? streamUrl = kind switch
                {
                    "live" => $"{src.ServerUrl}/live/{u}/{p}/{streamId}.m3u8",
                    "movie" => $"{src.ServerUrl}/movie/{u}/{p}/{streamId}.{ext}",
                    _ => null
                };

                list.Add(new IptvMediaItem
                {
                    Id = $"{src.Id}:{kind}:{streamId}",
                    SourceId = src.Id,
                    Kind = kind,
                    Title = name,
                    Category = catName,
                    PosterUrl = string.IsNullOrWhiteSpace(icon) ? null : icon,
                    BackdropUrl = string.IsNullOrWhiteSpace(backdrop) ? icon : backdrop,
                    StreamUrl = streamUrl,
                    StreamId = streamId,
                    ContainerExt = ext,
                    Rating = rating,
                    Year = year,
                    Plot = plot
                });
            }
        }
        catch { }
        return list;
    }

    private async Task<(bool Ok, string Message)> LoadM3uSourceAsync(IptvSourceConfig src)
    {
        try
        {
            string text;
            if (File.Exists(src.ServerUrl))
                text = await File.ReadAllTextAsync(src.ServerUrl);
            else
                text = await Http.GetStringAsync(src.ServerUrl);

            if (string.IsNullOrWhiteSpace(text) || !text.Contains("#EXTINF", StringComparison.OrdinalIgnoreCase))
                return (false, "Arquivo ou URL não parece ser uma lista M3U/M3U8 válida (#EXTINF não encontrado).");

            var newLive = new List<IptvMediaItem>();
            var newMovies = new List<IptvMediaItem>();
            var newSeries = new List<IptvMediaItem>();
            var seriesByKey = new Dictionary<string, IptvMediaItem>(StringComparer.OrdinalIgnoreCase);
            var episodesByKey = new Dictionary<string, List<IptvEpisodeDto>>(StringComparer.OrdinalIgnoreCase);

            var lines = text.Split(['\r', '\n'], StringSplitOptions.RemoveEmptyEntries);
            string? pendingExtInf = null;
            int seq = 0;

            foreach (var raw in lines)
            {
                var line = raw.Trim();
                if (line.StartsWith("#EXTINF", StringComparison.OrdinalIgnoreCase))
                {
                    pendingExtInf = line;
                }
                else if (!line.StartsWith("#") && pendingExtInf != null &&
                         (line.StartsWith("http://", StringComparison.OrdinalIgnoreCase) ||
                          line.StartsWith("https://", StringComparison.OrdinalIgnoreCase)))
                {
                    var logo = MatchAttr(pendingExtInf, "tvg-logo");
                    var group = MatchAttr(pendingExtInf, "group-title") ?? "Geral";
                    var commaIdx = pendingExtInf.LastIndexOf(',');
                    var title = commaIdx >= 0 ? pendingExtInf[(commaIdx + 1)..].Trim() : $"Canal #{seq + 1}";
                    pendingExtInf = null;

                    string kind = ClassifyM3uItem(group, title, line);
                    ++seq;

                    if (kind == "series")
                    {
                        var (showTitle, seasonNum, epNum) = ParseM3uEpisodeTitle(title);
                        var showKey = $"m3useries:{NormalizeSeriesKey(showTitle)}";

                        if (!seriesByKey.TryGetValue(showKey, out var showItem))
                        {
                            showItem = new IptvMediaItem
                            {
                                Id = $"{src.Id}:{showKey}",
                                SourceId = src.Id,
                                Kind = "series",
                                Title = showTitle,
                                Category = group,
                                PosterUrl = logo,
                                BackdropUrl = logo,
                                StreamUrl = null, // Opens Seasons & Episodes modal!
                                StreamId = showKey
                            };
                            seriesByKey[showKey] = showItem;
                            episodesByKey[showKey] = new List<IptvEpisodeDto>();
                            newSeries.Add(showItem);
                        }
                        else if (string.IsNullOrWhiteSpace(showItem.PosterUrl) && !string.IsNullOrWhiteSpace(logo))
                        {
                            showItem.PosterUrl = logo;
                            showItem.BackdropUrl = logo;
                        }

                        var epList = episodesByKey[showKey];
                        int finalEp = epNum > 0 ? epNum : (epList.Count(e => e.Season == seasonNum) + 1);
                        epList.Add(new IptvEpisodeDto
                        {
                            Id = $"{src.Id}:m3uep:{seq}",
                            Season = seasonNum,
                            EpisodeNum = finalEp,
                            Title = title,
                            StreamUrl = line,
                            ThumbUrl = logo,
                            Duration = $"T{seasonNum}:E{finalEp:00}"
                        });
                        continue;
                    }

                    var item = new IptvMediaItem
                    {
                        Id = $"{src.Id}:m3u:{seq}",
                        SourceId = src.Id,
                        Kind = kind,
                        Title = title,
                        Category = group,
                        PosterUrl = logo,
                        BackdropUrl = logo,
                        StreamUrl = line
                    };

                    if (kind == "movie") newMovies.Add(item);
                    else newLive.Add(item);
                }
            }

            // Sort grouped episodes by Season -> Episode and attach Season/Episode counts to each show card
            foreach (var kv in episodesByKey)
            {
                kv.Value.Sort((a, b) =>
                {
                    int cmp = a.Season.CompareTo(b.Season);
                    return cmp != 0 ? cmp : a.EpisodeNum.CompareTo(b.EpisodeNum);
                });
                if (seriesByKey.TryGetValue(kv.Key, out var show))
                {
                    show.SeasonCount = kv.Value.Select(e => e.Season).Distinct().Count();
                    show.EpisodeCount = kv.Value.Count;
                }
            }

            _live = newLive;
            _movies = newMovies;
            _series = newSeries;
            _m3uSeriesEpisodes = episodesByKey;
            _loadedSourceId = src.Id;

            return (true, $"Lista M3U8 carregada! {_live.Count} canais, {_movies.Count} filmes e {_series.Count} séries agrupadas.");
        }
        catch (Exception ex)
        {
            return (false, $"Erro ao carregar lista M3U8: {ex.Message}");
        }
    }

    private static (string ShowTitle, int Season, int Episode) ParseM3uEpisodeTitle(string rawTitle)
    {
        var t = (rawTitle ?? "").Trim();
        var m = Regex.Match(t, @"(?:^|\s|[-|:])(?:[ST]\s*(\d{1,2})\s*[-_.\s]*E[P]?\s*(\d{1,3})|(\d{1,2})x(\d{1,3})|Temporada\s*(\d{1,2})\s*(?:[-|,\s]*Ep(?:is[oó]dio)?\.?\s*(\d{1,3}))?)", RegexOptions.IgnoreCase);
        if (m.Success)
        {
            int s = 1, e = 0;
            if (m.Groups[1].Success) { int.TryParse(m.Groups[1].Value, out s); int.TryParse(m.Groups[2].Value, out e); }
            else if (m.Groups[3].Success) { int.TryParse(m.Groups[3].Value, out s); int.TryParse(m.Groups[4].Value, out e); }
            else if (m.Groups[5].Success) { int.TryParse(m.Groups[5].Value, out s); if (m.Groups[6].Success) int.TryParse(m.Groups[6].Value, out e); }

            var baseName = t[..m.Index].Trim(' ', '-', '|', ':', '–', '—');
            if (string.IsNullOrWhiteSpace(baseName)) baseName = t;
            return (baseName, Math.Max(1, s), Math.Max(0, e));
        }

        var mEp = Regex.Match(t, @"(?:\s|[-|:])Ep(?:is[oó]dio)?\.?\s*(\d{1,4})\b", RegexOptions.IgnoreCase);
        if (mEp.Success)
        {
            int.TryParse(mEp.Groups[1].Value, out int e);
            var baseName = t[..mEp.Index].Trim(' ', '-', '|', ':', '–', '—');
            if (!string.IsNullOrWhiteSpace(baseName))
                return (baseName, 1, Math.Max(0, e));
        }

        return (t, 1, 0);
    }

    private static string NormalizeSeriesKey(string title)
    {
        var clean = Regex.Replace((title ?? "").ToLowerInvariant(), @"[^a-z0-9]+", " ").Trim();
        return string.IsNullOrWhiteSpace(clean) ? "serie" : clean;
    }

    private static string? MatchAttr(string line, string attr)
    {
        var m = Regex.Match(line, attr + @"=""([^""]*)""", RegexOptions.IgnoreCase);
        return m.Success && !string.IsNullOrWhiteSpace(m.Groups[1].Value) ? m.Groups[1].Value.Trim() : null;
    }

    private static string ClassifyM3uItem(string group, string title, string url)
    {
        var g = (group ?? "").ToLowerInvariant();
        var t = (title ?? "").ToLowerInvariant();
        var u = (url ?? "").ToLowerInvariant();
        if (u.Contains("/series/") || g.Contains("série") || g.Contains("serie") || g.Contains("novela") || g.Contains("anime") || Regex.IsMatch(t, @"\b[st]\s*\d{1,2}\s*e[p]?\s*\d{1,3}\b|\b\d{1,2}x\d{2,3}\b"))
            return "series";
        if (u.Contains("/movie/") || u.EndsWith(".mp4") || u.EndsWith(".mkv") || g.Contains("filme") || g.Contains("movie") || g.Contains("vod") || g.Contains("cinema"))
            return "movie";
        return "live";
    }

    private static double ParseRating(string? r)
    {
        if (string.IsNullOrWhiteSpace(r)) return 0;
        return double.TryParse(r.Replace(',', '.'), System.Globalization.NumberStyles.Any, System.Globalization.CultureInfo.InvariantCulture, out var v) ? v : 0;
    }

    private static async Task<string?> TryGetStringAsync(string url)
    {
        try { return await Http.GetStringAsync(url); }
        catch { return null; }
    }
}
