using System.Collections.Concurrent;
using System.Globalization;
using System.Text.Json;

namespace LumeConsole.Services;

public sealed class StoreDealItem
{
    public string DealId { get; set; } = "";
    public string GameId { get; set; } = "";
    public string Title { get; set; } = "";
    public string StoreId { get; set; } = "";
    public string StoreName { get; set; } = "";
    public string StoreTab { get; set; } = "steam";
    public string SalePrice { get; set; } = "";
    public string NormalPrice { get; set; } = "";
    public int SavingsPct { get; set; }
    public string Metacritic { get; set; } = "";
    public string? SteamAppId { get; set; }
    public string ThumbUrl { get; set; } = "";
    public string BuyUrl { get; set; } = "";
    public bool ExactBrl { get; set; }
}

public sealed class StoreDealOffer
{
    public string StoreId { get; set; } = "";
    public string StoreName { get; set; } = "";
    public string StoreTab { get; set; } = "steam";
    public string Price { get; set; } = "";
    public string RetailPrice { get; set; } = "";
    public int SavingsPct { get; set; }
    public string BuyUrl { get; set; } = "";
}

/// <summary>
/// Live PC game deals &amp; multi-store price comparator in Brazilian Reais (R$):
///  - Official regional BRL prices from Steam Brazil (cc=br) for Steam titles &amp; featured specials
///  - Live USD->BRL exchange rate (open.er-api.com, cached 6h) for multi-store deals (Epic, GOG, GMG, Humble, Fanatical).
/// </summary>
public sealed class StoreDealsService
{
    private static readonly HttpClient Http = CreateHttp();
    private static readonly CultureInfo PtBr = CultureInfo.GetCultureInfo("pt-BR");

    private static readonly Dictionary<string, (string Name, string Tab)> KnownStores = new()
    {
        ["1"] = ("Steam", "steam"),
        ["2"] = ("GamersGate", "steam"),
        ["3"] = ("GreenManGaming", "steam"),
        ["7"] = ("GOG", "gog"),
        ["8"] = ("EA / Origin", "ea"),
        ["11"] = ("Humble Store", "steam"),
        ["13"] = ("Ubisoft Store", "steam"),
        ["15"] = ("Fanatical", "steam"),
        ["21"] = ("WinGameStore", "steam"),
        ["23"] = ("GameBillet", "steam"),
        ["24"] = ("Voidu", "steam"),
        ["25"] = ("Epic Games", "epic"),
        ["27"] = ("Gamesplanet", "steam"),
        ["28"] = ("Gamesload", "steam"),
        ["29"] = ("2Game", "steam"),
        ["30"] = ("IndieGala", "steam"),
        ["31"] = ("Blizzard", "steam"),
        ["33"] = ("DLGamer", "steam"),
        ["34"] = ("Noctre", "steam"),
        ["35"] = ("DreamGame", "steam")
    };

    private readonly ConcurrentDictionary<string, (long CachedAt, List<StoreDealItem> Items)> _dealsCache = new();
    private (long CachedAt, List<StoreDealItem> Items) _brFeaturedCache;
    private double _usdToBrl = 5.70;
    private long _fxCachedAt;

    private const long CacheTtlMs = 15 * 60_000L;
    private const long FxTtlMs = 6 * 3600_000L;

    private static HttpClient CreateHttp()
    {
        var c = new HttpClient { Timeout = TimeSpan.FromSeconds(14) };
        c.DefaultRequestHeaders.UserAgent.ParseAdd("LumeStation/2.5");
        return c;
    }

    private async Task<double> GetUsdToBrlRateAsync()
    {
        var now = DateTimeOffset.UtcNow.ToUnixTimeMilliseconds();
        if (_fxCachedAt > 0 && (now - _fxCachedAt) < FxTtlMs)
            return _usdToBrl;

        try
        {
            var json = await Http.GetStringAsync("https://open.er-api.com/v6/latest/USD");
            using var doc = JsonDocument.Parse(json);
            if (doc.RootElement.TryGetProperty("rates", out var rates) &&
                rates.TryGetProperty("BRL", out var brl) &&
                brl.TryGetDouble(out var val) && val > 2.0 && val < 20.0)
            {
                _usdToBrl = val;
                _fxCachedAt = now;
            }
        }
        catch { }
        return _usdToBrl;
    }

    /// <summary>
    /// Batch-fetches official Brazilian Real regional prices from Steam Brazil (cc=br) for a list of Steam AppIDs.
    /// </summary>
    private static async Task<Dictionary<string, (string FinalBrl, string InitialBrl, int DiscountPct)>> FetchSteamBrPricesBatchAsync(IEnumerable<string> appIds)
    {
        var result = new Dictionary<string, (string, string, int)>(StringComparer.OrdinalIgnoreCase);
        var distinct = appIds.Where(a => !string.IsNullOrWhiteSpace(a)).Distinct().Take(32).ToList();
        if (distinct.Count == 0) return result;

        try
        {
            var joined = string.Join(',', distinct);
            var json = await Http.GetStringAsync($"https://store.steampowered.com/api/appdetails?appids={joined}&cc=br&filters=price_overview");
            using var doc = JsonDocument.Parse(json);
            foreach (var prop in doc.RootElement.EnumerateObject())
            {
                if (!prop.Value.TryGetProperty("success", out var suc) || suc.ValueKind != JsonValueKind.True) continue;
                if (!prop.Value.TryGetProperty("data", out var data) || data.ValueKind != JsonValueKind.Object) continue;
                if (!data.TryGetProperty("price_overview", out var po) || po.ValueKind != JsonValueKind.Object) continue;

                var finalFmt = GetStr(po, "final_formatted");
                var initFmt = GetStr(po, "initial_formatted");
                int disc = po.TryGetProperty("discount_percent", out var dp) && dp.TryGetInt32(out var dv) ? dv : 0;
                if (!string.IsNullOrWhiteSpace(finalFmt))
                    result[prop.Name] = (finalFmt, string.IsNullOrWhiteSpace(initFmt) ? finalFmt : initFmt, disc);
            }
        }
        catch { }
        return result;
    }

    /// <summary>
    /// Official Steam Brazil Featured Specials &amp; Top Sellers on Sale (100% official R$ regional prices).
    /// </summary>
    public async Task<(bool Ok, List<StoreDealItem> Items, double RateBrl, string? Error)> GetBrazilFeaturedDealsAsync()
    {
        var now = DateTimeOffset.UtcNow.ToUnixTimeMilliseconds();
        var rate = await GetUsdToBrlRateAsync();
        if (_brFeaturedCache.Items != null && _brFeaturedCache.Items.Count > 0 && (now - _brFeaturedCache.CachedAt) < CacheTtlMs)
            return (true, _brFeaturedCache.Items, rate, null);

        try
        {
            var json = await Http.GetStringAsync("https://store.steampowered.com/api/featuredcategories?cc=br&l=portuguese");
            using var doc = JsonDocument.Parse(json);
            var items = new List<StoreDealItem>();
            var seen = new HashSet<string>(StringComparer.OrdinalIgnoreCase);

            void CollectFrom(string sectionKey, bool onlyDiscounted)
            {
                if (!doc.RootElement.TryGetProperty(sectionKey, out var sec) || sec.ValueKind != JsonValueKind.Object) return;
                if (!sec.TryGetProperty("items", out var arr) || arr.ValueKind != JsonValueKind.Array) return;
                foreach (var el in arr.EnumerateArray())
                {
                    var appId = GetStr(el, "id");
                    var title = GetStr(el, "name");
                    if (string.IsNullOrWhiteSpace(appId) || string.IsNullOrWhiteSpace(title) || !seen.Add(appId)) continue;

                    int disc = el.TryGetProperty("discount_percent", out var dp) && dp.TryGetInt32(out var dv) ? dv : 0;
                    if (onlyDiscounted && disc <= 0) continue;

                    double finalCents = el.TryGetProperty("final_price", out var fp) && fp.TryGetDouble(out var fv) ? fv : 0;
                    double origCents = el.TryGetProperty("original_price", out var op) && op.TryGetDouble(out var ov) ? ov : finalCents;
                    var img = GetStr(el, "large_capsule_image");
                    if (string.IsNullOrWhiteSpace(img))
                        img = $"https://shared.fastly.steamstatic.com/store_item_assets/steam/apps/{appId}/header.jpg";

                    items.Add(new StoreDealItem
                    {
                        DealId = $"steam_br_{appId}",
                        GameId = "",
                        Title = title,
                        StoreId = "1",
                        StoreName = "Steam Brasil",
                        StoreTab = "steam",
                        SalePrice = FormatBrlValue(finalCents / 100.0),
                        NormalPrice = FormatBrlValue(origCents / 100.0),
                        SavingsPct = disc,
                        SteamAppId = appId,
                        ThumbUrl = img,
                        BuyUrl = $"https://store.steampowered.com/app/{appId}/?l=portuguese",
                        ExactBrl = true
                    });
                }
            }

            CollectFrom("specials", onlyDiscounted: true);
            CollectFrom("top_sellers", onlyDiscounted: true);
            CollectFrom("new_releases", onlyDiscounted: true);

            // Also enrich with top discounted Steam deals in R$ so the page feels rich
            if (items.Count < 18)
            {
                var (ok, extra, _) = await GetDealsAsync("", "steam", "dealrating", 0);
                if (ok)
                {
                    foreach (var d in extra)
                    {
                        if (!string.IsNullOrWhiteSpace(d.SteamAppId) && !seen.Add(d.SteamAppId)) continue;
                        items.Add(d);
                        if (items.Count >= 28) break;
                    }
                }
            }

            _brFeaturedCache = (now, items);
            return (true, items, rate, null);
        }
        catch (Exception ex)
        {
            return (false, new List<StoreDealItem>(), rate, $"Erro ao carregar destaques BR: {ex.Message}");
        }
    }

    public async Task<(bool Ok, List<StoreDealItem> Items, string? Error)> GetDealsAsync(
        string? search = null, string? storeFilter = null, string? sort = null, int page = 0)
    {
        var q = (search ?? "").Trim();
        var sf = (storeFilter ?? "all").Trim().ToLowerInvariant();
        var s = (sort ?? "dealrating").Trim().ToLowerInvariant();
        var cacheKey = $"{sf}|{s}|{page}|{q.ToLowerInvariant()}";

        var now = DateTimeOffset.UtcNow.ToUnixTimeMilliseconds();
        if (_dealsCache.TryGetValue(cacheKey, out var cached) && (now - cached.CachedAt) < CacheTtlMs)
            return (true, cached.Items, null);

        try
        {
            var rateTask = GetUsdToBrlRateAsync();

            var sb = new List<string>
            {
                "pageSize=32",
                $"pageNumber={Math.Max(0, page)}",
                "onSale=1"
            };

            var storeIdParam = sf switch
            {
                "steam" => "1",
                "gog" => "7",
                "epic" => "25",
                "humble" => "11",
                "fanatical" => "15",
                "gmg" => "3",
                _ => "1,7,25,11,15,3"
            };
            sb.Add($"storeID={storeIdParam}");

            var sortBy = s switch
            {
                "savings" => "Savings",
                "price" => "Price",
                "metacritic" => "Metacritic",
                "recent" => "Recent",
                _ => "Deal Rating"
            };
            sb.Add($"sortBy={Uri.EscapeDataString(sortBy)}");

            if (!string.IsNullOrWhiteSpace(q))
                sb.Add($"title={Uri.EscapeDataString(q)}");
            else
                sb.Add("AAA=0");

            var url = "https://www.cheapshark.com/api/1.0/deals?" + string.Join('&', sb);
            var json = await Http.GetStringAsync(url);
            var rate = await rateTask;

            using var doc = JsonDocument.Parse(json);

            var list = new List<StoreDealItem>();
            var seenGames = new HashSet<string>(StringComparer.OrdinalIgnoreCase);

            foreach (var el in doc.RootElement.EnumerateArray())
            {
                var gameId = GetStr(el, "gameID");
                var title = GetStr(el, "title");
                if (string.IsNullOrWhiteSpace(title)) continue;
                if (!string.IsNullOrWhiteSpace(gameId) && !seenGames.Add(gameId)) continue;

                var storeId = GetStr(el, "storeID");
                var (storeName, storeTab) = KnownStores.TryGetValue(storeId, out var info)
                    ? info
                    : ($"Loja #{storeId}", "steam");

                var dealId = GetStr(el, "dealID");
                var steamAppId = GetStr(el, "steamAppID");
                if (string.IsNullOrWhiteSpace(steamAppId) || steamAppId == "null") steamAppId = null;

                var rawThumb = GetStr(el, "thumb");
                var thumb = !string.IsNullOrWhiteSpace(steamAppId)
                    ? $"https://shared.fastly.steamstatic.com/store_item_assets/steam/apps/{steamAppId}/header.jpg"
                    : rawThumb;

                var buyUrl = BuildBuyUrl(storeId, dealId, steamAppId, title);
                double.TryParse(GetStr(el, "savings"), NumberStyles.Any, CultureInfo.InvariantCulture, out var sav);

                list.Add(new StoreDealItem
                {
                    DealId = dealId,
                    GameId = gameId,
                    Title = title,
                    StoreId = storeId,
                    StoreName = storeName,
                    StoreTab = storeTab,
                    SalePrice = ConvertUsdToBrl(GetStr(el, "salePrice"), rate),
                    NormalPrice = ConvertUsdToBrl(GetStr(el, "normalPrice"), rate),
                    SavingsPct = (int)Math.Round(sav),
                    Metacritic = GetStr(el, "metacriticScore"),
                    SteamAppId = steamAppId,
                    ThumbUrl = thumb,
                    BuyUrl = buyUrl,
                    ExactBrl = false
                });
            }

            // Enrich Steam deals with exact official Steam Brazil regional prices (R$)
            var steamIdsToEnrich = list
                .Where(x => x.StoreId == "1" && !string.IsNullOrWhiteSpace(x.SteamAppId))
                .Select(x => x.SteamAppId!)
                .ToList();

            if (steamIdsToEnrich.Count > 0)
            {
                var brPrices = await FetchSteamBrPricesBatchAsync(steamIdsToEnrich);
                foreach (var item in list)
                {
                    if (item.StoreId == "1" && !string.IsNullOrWhiteSpace(item.SteamAppId) &&
                        brPrices.TryGetValue(item.SteamAppId, out var br))
                    {
                        item.SalePrice = br.FinalBrl;
                        item.NormalPrice = br.InitialBrl;
                        if (br.DiscountPct > 0) item.SavingsPct = br.DiscountPct;
                        item.ExactBrl = true;
                    }
                }
            }

            _dealsCache[cacheKey] = (now, list);
            return (true, list, null);
        }
        catch (Exception ex)
        {
            return (false, new List<StoreDealItem>(), $"Erro ao carregar ofertas: {ex.Message}");
        }
    }

    public async Task<(bool Ok, string Title, string ThumbUrl, string BestPrice, List<StoreDealOffer> Offers, string? Error)> GetGameComparisonAsync(
        string gameId, string? steamAppId = null)
    {
        var rate = await GetUsdToBrlRateAsync();
        if (string.IsNullOrWhiteSpace(gameId))
        {
            // Direct Steam BR featured game without CheapShark gameId
            if (!string.IsNullOrWhiteSpace(steamAppId))
            {
                var br = await FetchSteamBrPricesBatchAsync([steamAppId]);
                if (br.TryGetValue(steamAppId, out var p))
                {
                    var offer = new StoreDealOffer
                    {
                        StoreId = "1",
                        StoreName = "Steam Brasil (Oficial)",
                        StoreTab = "steam",
                        Price = p.FinalBrl,
                        RetailPrice = p.InitialBrl,
                        SavingsPct = p.DiscountPct,
                        BuyUrl = $"https://store.steampowered.com/app/{steamAppId}/?l=portuguese"
                    };
                    return (true, "", $"https://shared.fastly.steamstatic.com/store_item_assets/steam/apps/{steamAppId}/header.jpg", p.FinalBrl, [offer], null);
                }
            }
            return (false, "", "", "", new List<StoreDealOffer>(), "Jogo inválido.");
        }

        try
        {
            var json = await Http.GetStringAsync($"https://www.cheapshark.com/api/1.0/games?id={Uri.EscapeDataString(gameId)}");
            using var doc = JsonDocument.Parse(json);
            var root = doc.RootElement;

            var info = root.TryGetProperty("info", out var iEl) ? iEl : default;
            var title = info.ValueKind == JsonValueKind.Object ? GetStr(info, "title") : "";
            var sId = info.ValueKind == JsonValueKind.Object ? GetStr(info, "steamAppID") : (steamAppId ?? "");
            if (string.IsNullOrWhiteSpace(sId) || sId == "null") sId = steamAppId ?? "";

            var rawThumb = info.ValueKind == JsonValueKind.Object ? GetStr(info, "thumb") : "";
            var thumb = !string.IsNullOrWhiteSpace(sId)
                ? $"https://shared.fastly.steamstatic.com/store_item_assets/steam/apps/{sId}/header.jpg"
                : rawThumb;

            Dictionary<string, (string FinalBrl, string InitialBrl, int DiscountPct)>? steamBr = null;
            if (!string.IsNullOrWhiteSpace(sId))
                steamBr = await FetchSteamBrPricesBatchAsync([sId]);

            var offers = new List<StoreDealOffer>();
            if (root.TryGetProperty("deals", out var dealsEl) && dealsEl.ValueKind == JsonValueKind.Array)
            {
                foreach (var d in dealsEl.EnumerateArray())
                {
                    var storeId = GetStr(d, "storeID");
                    var dealId = GetStr(d, "dealID");
                    var (storeName, storeTab) = KnownStores.TryGetValue(storeId, out var st)
                        ? st
                        : ($"Loja #{storeId}", "steam");

                    double.TryParse(GetStr(d, "savings"), NumberStyles.Any, CultureInfo.InvariantCulture, out var sav);
                    string priceBrl = ConvertUsdToBrl(GetStr(d, "price"), rate);
                    string retailBrl = ConvertUsdToBrl(GetStr(d, "retailPrice"), rate);
                    int discPct = (int)Math.Round(sav);

                    if (storeId == "1" && steamBr != null && steamBr.TryGetValue(sId, out var br))
                    {
                        storeName = "Steam Brasil";
                        priceBrl = br.FinalBrl;
                        retailBrl = br.InitialBrl;
                        if (br.DiscountPct > 0) discPct = br.DiscountPct;
                    }

                    offers.Add(new StoreDealOffer
                    {
                        StoreId = storeId,
                        StoreName = storeName,
                        StoreTab = storeTab,
                        Price = priceBrl,
                        RetailPrice = retailBrl,
                        SavingsPct = discPct,
                        BuyUrl = BuildBuyUrl(storeId, dealId, sId, title)
                    });
                }
            }

            // Always include a direct GG.deals Brazil comparison link as an extra option
            if (!string.IsNullOrWhiteSpace(title))
            {
                offers.Add(new StoreDealOffer
                {
                    StoreId = "ggdeals",
                    StoreName = "GG.deals Brasil (Comparar todas as lojas em R$)",
                    StoreTab = "ggdeals",
                    Price = "Ver em R$",
                    RetailPrice = "",
                    SavingsPct = 0,
                    BuyUrl = $"https://gg.deals/br/games/?title={Uri.EscapeDataString(title)}"
                });
            }

            var best = offers.FirstOrDefault()?.Price ?? "";
            return (true, title, thumb, best, offers, null);
        }
        catch (Exception ex)
        {
            return (false, "", "", "", new List<StoreDealOffer>(), ex.Message);
        }
    }

    private static string BuildBuyUrl(string storeId, string dealId, string? steamAppId, string title)
    {
        if (storeId == "1" && !string.IsNullOrWhiteSpace(steamAppId))
            return $"https://store.steampowered.com/app/{steamAppId}/?l=portuguese";
        if (storeId == "25" && !string.IsNullOrWhiteSpace(title))
            return $"https://store.epicgames.com/pt-BR/browse?q={Uri.EscapeDataString(title)}";
        if (storeId == "7" && !string.IsNullOrWhiteSpace(title))
            return $"https://www.gog.com/en/games?query={Uri.EscapeDataString(title)}";
        if (!string.IsNullOrWhiteSpace(dealId))
            return $"https://www.cheapshark.com/redirect?dealID={Uri.EscapeDataString(dealId)}";
        return $"https://store.steampowered.com/search/?term={Uri.EscapeDataString(title)}";
    }

    private static string ConvertUsdToBrl(string rawUsd, double rate)
    {
        if (double.TryParse(rawUsd, NumberStyles.Any, CultureInfo.InvariantCulture, out var usd))
            return usd <= 0.001 ? "Grátis" : FormatBrlValue(usd * rate);
        return rawUsd;
    }

    private static string FormatBrlValue(double brl) =>
        brl <= 0.001 ? "Grátis" : $"R$ {brl.ToString("N2", PtBr)}";

    private static string GetStr(JsonElement el, string prop)
    {
        if (!el.TryGetProperty(prop, out var p)) return "";
        return p.ValueKind == JsonValueKind.String ? (p.GetString() ?? "") : p.ToString();
    }
}
