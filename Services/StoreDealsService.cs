using System.Collections.Concurrent;
using System.Globalization;
using System.Net;
using System.Text.Json;
using System.Text.RegularExpressions;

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

public sealed class EpicFreeGameItem
{
    public string Title { get; set; } = "";
    public string Description { get; set; } = "";
    public string ThumbUrl { get; set; } = "";
    public string ClaimUrl { get; set; } = "https://store.epicgames.com/pt-BR/free-games";
    public string OriginalPrice { get; set; } = "";
    public string PeriodLabel { get; set; } = "";
    public bool IsCurrent { get; set; }
    public bool IsUpcoming { get; set; }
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

    private const string InstantGamingRefParam = "igr=gamer-83831c";

    private readonly ConcurrentDictionary<string, (long CachedAt, List<StoreDealItem> Items)> _dealsCache = new();
    private (long CachedAt, List<StoreDealItem> Items) _brFeaturedCache;
    private (long CachedAt, List<StoreDealItem> Items) _instantGamingCache;
    private (long CachedAt, List<EpicFreeGameItem> Items) _epicFreeCache;
    private double _usdToBrl = 5.70;
    private long _fxCachedAt;

    private const long CacheTtlMs = 15 * 60_000L;
    private const long FxTtlMs = 6 * 3600_000L;

    private static HttpClient CreateHttp()
    {
        var c = new HttpClient { Timeout = TimeSpan.FromSeconds(20) };
        c.DefaultRequestHeaders.UserAgent.ParseAdd("LumeStation/3.0");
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

            // Enrich Brazil Featured Deals with top live Instant Gaming deals in R$
            var igTop = await GetInstantGamingDealsAsync(null, "savings");
            if (igTop.Count > 0)
            {
                var merged = new List<StoreDealItem>();
                merged.AddRange(igTop.Take(12));
                merged.AddRange(items);
                items = merged;
            }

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

    public static string AppendInstantGamingRef(string url)
    {
        if (string.IsNullOrWhiteSpace(url))
            return $"https://www.instant-gaming.com/pt/?{InstantGamingRefParam}";
        if (url.Contains("igr=", StringComparison.OrdinalIgnoreCase))
            return url;
        return url.Contains('?') ? $"{url}&{InstantGamingRefParam}" : $"{url}?{InstantGamingRefParam}";
    }

    /// <summary>
    /// Fetches live top PC game deals directly from Instant Gaming in Brazilian Reais (R$).
    /// </summary>
    public async Task<List<StoreDealItem>> GetInstantGamingDealsAsync(string? search = null, string? sort = null)
    {
        var now = DateTimeOffset.UtcNow.ToUnixTimeMilliseconds();
        List<StoreDealItem> pool;

        if (_instantGamingCache.Items != null && _instantGamingCache.Items.Count > 0 && (now - _instantGamingCache.CachedAt) < CacheTtlMs)
        {
            pool = _instantGamingCache.Items;
        }
        else
        {
            pool = new List<StoreDealItem>();
            var seen = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
            var urls = new[]
            {
                "https://www.instant-gaming.com/pt/",
                "https://www.instant-gaming.com/pt/jogos/pc/"
            };

            var htmlTasks = urls.Select(async pageUrl =>
            {
                try
                {
                    using var req = new HttpRequestMessage(HttpMethod.Get, pageUrl);
                    req.Headers.TryAddWithoutValidation("User-Agent", "Mozilla/5.0 (Windows NT 10.0; Win64; x64) AppleWebKit/537.36 (KHTML, like Gecko) Chrome/131.0.0.0 Safari/537.36");
                    req.Headers.TryAddWithoutValidation("Accept-Language", "pt-BR,pt;q=0.9");
                    req.Headers.TryAddWithoutValidation("Cookie", "currency=BRL");
                    using var cts = new CancellationTokenSource(TimeSpan.FromSeconds(9));
                    using var resp = await Http.SendAsync(req, cts.Token);
                    if (!resp.IsSuccessStatusCode) return "";
                    return await resp.Content.ReadAsStringAsync(cts.Token);
                }
                catch { return ""; }
            }).ToArray();

            var pages = await Task.WhenAll(htmlTasks);
            foreach (var html in pages)
            {
                if (string.IsNullOrWhiteSpace(html)) continue;
                try
                {
                    var matches = Regex.Matches(html, @"<article[^>]*class=""item[\s\S]{0,3000}?</article>", RegexOptions.IgnoreCase);
                    foreach (Match m in matches)
                    {
                        var block = m.Value;
                        var href = Regex.Match(block, @"href=""(https://www\.instant-gaming\.com/pt/[^""]+)""").Groups[1].Value;
                        if (string.IsNullOrWhiteSpace(href)) continue;

                        // Keep only PC platform deals
                        var lowHref = href.ToLowerInvariant();
                        if (!Regex.IsMatch(lowHref, @"(pc|steam|epic|gog|rockstar|ea-app|ubisoft|battle-net|microsoft-store)"))
                            continue;

                        var rawTitle = Regex.Match(block, @"class=""title""[^>]*>\s*([^<]+)").Groups[1].Value;
                        if (string.IsNullOrWhiteSpace(rawTitle))
                            rawTitle = Regex.Match(block, @"alt=""([^""]+)""").Groups[1].Value;
                        var title = WebUtility.HtmlDecode(rawTitle).Trim();
                        if (string.IsNullOrWhiteSpace(title)) continue;

                        // Exclude gift cards, Robux, FC Points, V-Bucks, subscriptions
                        if (Regex.IsMatch(title, @"\b(Robux|V-Bucks|FC Points|Madden Points|moedas|Cart[aã]o|Gift Card|Wallet|Points)\b", RegexOptions.IgnoreCase))
                            continue;

                        var rawPrice = WebUtility.HtmlDecode(Regex.Match(block, @"class=""\s*price[^""]*"">\s*([^<]+)").Groups[1].Value).Replace('\u00A0', ' ').Trim();
                        if (string.IsNullOrWhiteSpace(rawPrice) || !rawPrice.Contains("R$", StringComparison.OrdinalIgnoreCase))
                            continue;

                        var discStr = Regex.Match(block, @"class=""discount"">\s*-?(\d+)%").Groups[1].Value;
                        int.TryParse(discStr, out int discPct);

                        var thumb = Regex.Match(block, @"data-src=""(https://gaming-cdn\.com/[^""]+)""").Groups[1].Value;
                        if (string.IsNullOrWhiteSpace(thumb))
                            thumb = Regex.Match(block, @"src=""(https://gaming-cdn\.com/[^""]+)""").Groups[1].Value;

                        // Clean tracking query params before attaching partner ref
                        var cleanHref = href.Split('?')[0];
                        if (!seen.Add(cleanHref)) continue;

                        // Compute normal price in BRL from discount percent
                        string normalBrl = "";
                        var numStr = Regex.Match(rawPrice, @"[\d.,]+").Value.Replace(".", "").Replace(",", ".");
                        if (discPct > 0 && discPct < 99 && double.TryParse(numStr, NumberStyles.Any, CultureInfo.InvariantCulture, out double saleVal) && saleVal > 0)
                        {
                            double origVal = saleVal / (1.0 - discPct / 100.0);
                            normalBrl = FormatBrlValue(origVal);
                        }

                        var prodId = Regex.Match(cleanHref, @"/pt/(\d+)-").Groups[1].Value;
                        pool.Add(new StoreDealItem
                        {
                            DealId = $"ig_{prodId}",
                            GameId = "",
                            Title = title,
                            StoreId = "ig",
                            StoreName = "Instant Gaming",
                            StoreTab = "instantgaming",
                            SalePrice = rawPrice,
                            NormalPrice = normalBrl,
                            SavingsPct = discPct,
                            ThumbUrl = thumb,
                            BuyUrl = AppendInstantGamingRef(cleanHref),
                            ExactBrl = true
                        });
                    }
                }
                catch { }
            }

            if (pool.Count > 0)
                _instantGamingCache = (now, pool);
        }

        IEnumerable<StoreDealItem> filtered = pool;
        var q = (search ?? "").Trim();
        if (!string.IsNullOrWhiteSpace(q))
            filtered = filtered.Where(x => x.Title.Contains(q, StringComparison.OrdinalIgnoreCase));

        var s = (sort ?? "dealrating").Trim().ToLowerInvariant();
        filtered = s switch
        {
            "savings" => filtered.OrderByDescending(x => x.SavingsPct),
            "price" => filtered.OrderBy(x => ParseBrlNumeric(x.SalePrice)),
            _ => filtered.OrderByDescending(x => x.SavingsPct >= 30 ? 1 : 0).ThenByDescending(x => x.SavingsPct)
        };

        return filtered.Take(32).ToList();
    }

    private static double ParseBrlNumeric(string price)
    {
        var num = Regex.Match(price ?? "", @"[\d.,]+").Value.Replace(".", "").Replace(",", ".");
        return double.TryParse(num, NumberStyles.Any, CultureInfo.InvariantCulture, out var v) ? v : 99999;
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

        if (sf == "instantgaming")
        {
            var igOnly = await GetInstantGamingDealsAsync(q, s);
            if (igOnly.Count > 0)
                _dealsCache[cacheKey] = (now, igOnly);
            return (igOnly.Count > 0, igOnly, igOnly.Count > 0 ? null : "Nenhuma oferta da Instant Gaming encontrada para essa busca.");
        }

        try
        {
            var rateTask = GetUsdToBrlRateAsync();
            var igTask = sf == "all" ? GetInstantGamingDealsAsync(q, s) : Task.FromResult(new List<StoreDealItem>());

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
            var list = new List<StoreDealItem>();
            var rate = await rateTask;

            // Isolate CheapShark with an 8s timeout so slow responses NEVER hide Instant Gaming or Steam BR deals!
            try
            {
                using var csCts = new CancellationTokenSource(TimeSpan.FromSeconds(8));
                using var csResp = await Http.GetAsync(url, csCts.Token);
                if (csResp.IsSuccessStatusCode)
                {
                    var json = await csResp.Content.ReadAsStringAsync(csCts.Token);
                    using var doc = JsonDocument.Parse(json);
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
                }
            }
            catch { }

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

            // Fallback to official Steam Brazil specials if CheapShark timed out on "all" or "steam"
            if (list.Count == 0 && (sf == "all" || sf == "steam"))
            {
                try
                {
                    var (okBr, brItems, _, _) = await GetBrazilFeaturedDealsAsync();
                    if (okBr && brItems.Count > 0)
                    {
                        var filteredBr = string.IsNullOrWhiteSpace(q)
                            ? brItems
                            : brItems.Where(x => x.Title.Contains(q, StringComparison.OrdinalIgnoreCase)).ToList();
                        list.AddRange(filteredBr.Where(x => x.StoreId != "ig").Take(24));
                    }
                }
                catch { }
            }

            // Merge top live Instant Gaming BRL deals right at the top when viewing "Todas"
            var igDeals = await igTask;
            if (igDeals.Count > 0)
            {
                var merged = new List<StoreDealItem>(igDeals.Count + list.Count);
                merged.AddRange(igDeals.Take(16));
                var igTitles = new HashSet<string>(igDeals.Select(x => x.Title), StringComparer.OrdinalIgnoreCase);
                foreach (var item in list)
                {
                    if (igTitles.Contains(item.Title)) continue;
                    merged.Add(item);
                }
                list = merged;
            }

            if (list.Count > 0)
            {
                _dealsCache[cacheKey] = (now, list);
                return (true, list, null);
            }
            return (false, list, "Nenhuma oferta encontrada no momento. Tente novamente em alguns segundos.");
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

            // Always include Instant Gaming (R$) and GG.deals Brazil comparison links
            if (!string.IsNullOrWhiteSpace(title))
            {
                offers.Insert(0, new StoreDealOffer
                {
                    StoreId = "ig",
                    StoreName = "Instant Gaming (R$)",
                    StoreTab = "instantgaming",
                    Price = "Ver oferta em R$",
                    RetailPrice = "",
                    SavingsPct = 0,
                    BuyUrl = AppendInstantGamingRef($"https://www.instant-gaming.com/pt/pesquisar/?query={Uri.EscapeDataString(title)}")
                });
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

    public async Task<(bool Ok, List<EpicFreeGameItem> Items, string? Error)> GetEpicFreeGamesAsync(bool forceRefresh = false)
    {
        var now = DateTimeOffset.UtcNow.ToUnixTimeMilliseconds();
        if (!forceRefresh && _epicFreeCache.Items is { Count: > 0 } && (now - _epicFreeCache.CachedAt) < 30 * 60_000L)
            return (true, _epicFreeCache.Items, null);

        try
        {
            const string url = "https://store-site-backend-static-ipv4.ak.epicgames.com/freeGamesPromotions?locale=pt-BR&country=BR&allowCountries=BR";
            var json = await Http.GetStringAsync(url);
            using var doc = JsonDocument.Parse(json);
            var list = new List<EpicFreeGameItem>();

            if (doc.RootElement.TryGetProperty("data", out var data) &&
                data.TryGetProperty("Catalog", out var cat) &&
                cat.TryGetProperty("searchStore", out var ss) &&
                ss.TryGetProperty("elements", out var els) &&
                els.ValueKind == JsonValueKind.Array)
            {
                foreach (var el in els.EnumerateArray())
                {
                    var title = GetStr(el, "title").Trim();
                    if (string.IsNullOrWhiteSpace(title)) continue;

                    bool isCurrent = false;
                    bool isUpcoming = false;
                    string periodLabel = "";

                    if (el.TryGetProperty("promotions", out var promos) && promos.ValueKind == JsonValueKind.Object)
                    {
                        if (promos.TryGetProperty("promotionalOffers", out var curArr) &&
                            curArr.ValueKind == JsonValueKind.Array && curArr.GetArrayLength() > 0 &&
                            curArr[0].TryGetProperty("promotionalOffers", out var innerCur) &&
                            innerCur.ValueKind == JsonValueKind.Array && innerCur.GetArrayLength() > 0)
                        {
                            var offer = innerCur[0];
                            int discPct = offer.TryGetProperty("discountSetting", out var ds) && ds.TryGetProperty("discountPercentage", out var dp) && dp.TryGetInt32(out var v) ? v : 0;
                            if (discPct == 0)
                            {
                                isCurrent = true;
                                var endStr = GetStr(offer, "endDate");
                                if (DateTimeOffset.TryParse(endStr, out var endDt))
                                    periodLabel = $"Grátis até {endDt.ToLocalTime():dd/MM HH:mm}";
                                else
                                    periodLabel = "Grátis agora";
                            }
                        }

                        if (!isCurrent &&
                            promos.TryGetProperty("upcomingPromotionalOffers", out var upArr) &&
                            upArr.ValueKind == JsonValueKind.Array && upArr.GetArrayLength() > 0 &&
                            upArr[0].TryGetProperty("promotionalOffers", out var innerUp) &&
                            innerUp.ValueKind == JsonValueKind.Array && innerUp.GetArrayLength() > 0)
                        {
                            var offer = innerUp[0];
                            isUpcoming = true;
                            var startStr = GetStr(offer, "startDate");
                            if (DateTimeOffset.TryParse(startStr, out var stDt))
                                periodLabel = $"Grátis em {stDt.ToLocalTime():dd/MM HH:mm}";
                            else
                                periodLabel = "Em breve";
                        }
                    }

                    if (!isCurrent && !isUpcoming) continue;

                    string thumb = "";
                    if (el.TryGetProperty("keyImages", out var imgs) && imgs.ValueKind == JsonValueKind.Array)
                    {
                        string? wide = null, tall = null, any = null;
                        foreach (var im in imgs.EnumerateArray())
                        {
                            var tp = GetStr(im, "type");
                            var u = GetStr(im, "url");
                            if (string.IsNullOrWhiteSpace(u)) continue;
                            any ??= u;
                            if (wide == null && (tp.Contains("Wide", StringComparison.OrdinalIgnoreCase) || tp.Equals("Thumbnail", StringComparison.OrdinalIgnoreCase)))
                                wide = u;
                            if (tall == null && tp.Contains("Tall", StringComparison.OrdinalIgnoreCase))
                                tall = u;
                        }
                        thumb = wide ?? tall ?? any ?? "";
                    }

                    string slug = "";
                    if (el.TryGetProperty("catalogNs", out var cns) && cns.ValueKind == JsonValueKind.Object &&
                        cns.TryGetProperty("mappings", out var maps) && maps.ValueKind == JsonValueKind.Array && maps.GetArrayLength() > 0)
                    {
                        slug = GetStr(maps[0], "pageSlug");
                    }
                    if (string.IsNullOrWhiteSpace(slug)) slug = GetStr(el, "productSlug");
                    if (string.IsNullOrWhiteSpace(slug)) slug = GetStr(el, "urlSlug");
                    slug = slug.Trim().Trim('/');
                    if (slug.Contains('/')) slug = slug.Split('/')[0];

                    var claimUrl = !string.IsNullOrWhiteSpace(slug) && !slug.Contains('[') && !slug.StartsWith("mystery", StringComparison.OrdinalIgnoreCase)
                        ? $"https://store.epicgames.com/pt-BR/p/{Uri.EscapeDataString(slug)}"
                        : "https://store.epicgames.com/pt-BR/free-games";

                    string origPrice = "";
                    if (el.TryGetProperty("price", out var pr) && pr.ValueKind == JsonValueKind.Object &&
                        pr.TryGetProperty("totalPrice", out var tp2) && tp2.ValueKind == JsonValueKind.Object &&
                        tp2.TryGetProperty("fmtPrice", out var fp) && fp.ValueKind == JsonValueKind.Object)
                    {
                        var op = GetStr(fp, "originalPrice");
                        if (!string.IsNullOrWhiteSpace(op) && op != "0" && !op.Equals("Free", StringComparison.OrdinalIgnoreCase))
                            origPrice = op;
                    }

                    list.Add(new EpicFreeGameItem
                    {
                        Title = title,
                        Description = GetStr(el, "description").Trim(),
                        ThumbUrl = thumb,
                        ClaimUrl = claimUrl,
                        OriginalPrice = origPrice,
                        PeriodLabel = periodLabel,
                        IsCurrent = isCurrent,
                        IsUpcoming = isUpcoming
                    });
                }
            }

            // Current free games first, then upcoming
            list = list.OrderByDescending(x => x.IsCurrent).ThenBy(x => x.Title, StringComparer.OrdinalIgnoreCase).ToList();
            if (list.Count > 0) _epicFreeCache = (now, list);
            return (true, list, null);
        }
        catch (Exception ex)
        {
            if (_epicFreeCache.Items is { Count: > 0 })
                return (true, _epicFreeCache.Items, null);
            return (false, new List<EpicFreeGameItem>(), ex.Message);
        }
    }

    private static string GetStr(JsonElement el, string prop)
    {
        if (!el.TryGetProperty(prop, out var p)) return "";
        return p.ValueKind == JsonValueKind.String ? (p.GetString() ?? "") : p.ToString();
    }
}
