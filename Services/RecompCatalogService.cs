using System.Diagnostics;
using System.IO.Compression;
using System.Text.Json;
using System.Text.RegularExpressions;

namespace LumeConsole.Services;

public sealed class RecompEntryDto
{
    public string Id { get; set; } = "";
    public string Name { get; set; } = "";
    public string Game { get; set; } = "";
    public string Origin { get; set; } = "other";
    public string Repo { get; set; } = "";
    public string Version { get; set; } = "";
    public string Size { get; set; } = "";
    public string Blurb { get; set; } = "";
    public string Needs { get; set; } = "";
    public string Author { get; set; } = "";
    public string? Cover { get; set; }
    public string? Hero { get; set; }
    public string? Logo { get; set; }
    public string? WindowsAsset { get; set; }
    public long Downloads { get; set; }
    public long Stars { get; set; }
    public string Added { get; set; } = "";
    public string ReleasedAt { get; set; } = "";
    public double Rating { get; set; }
    public int Players { get; set; }
    public bool IsNew { get; set; }
    public List<string> Tags { get; set; } = new();
    public bool Installed { get; set; }
    public string? InstalledGameId { get; set; }
}

public sealed class RecompCatalogResult
{
    public bool Ok { get; set; }
    public bool FromCache { get; set; }
    public string Updated { get; set; } = "";
    public int Total { get; set; }
    public List<string> Origins { get; set; } = new();
    public List<RecompEntryDto> Items { get; set; } = new();
    public string? Error { get; set; }
}

/// <summary>
/// Integrates with the official RecompLauncher PC catalog (https://recomplauncher.com/pc-catalog.json),
/// caches it locally, tracks linked/installed recomps, and supports direct GitHub Release download & extraction.
/// </summary>
public sealed class RecompCatalogService
{
    private const string CatalogUrl = "https://recomplauncher.com/pc-catalog.json";
    private const string ScoresUrl = "https://recomplauncher.com/api/play.php?a=scores";
    private const string RecompReleasesPage = "https://github.com/elripalda/RecompLauncher/releases";
    private static readonly TimeSpan CacheTtl = TimeSpan.FromHours(6);

    private static readonly HttpClient Http = CreateHttp();

    private readonly SettingsStore _store;
    private List<RecompEntryDto> _entries = new();
    private string _updated = "";

    public RecompCatalogService(SettingsStore store)
    {
        _store = store;
    }

    private static HttpClient CreateHttp()
    {
        var c = new HttpClient { Timeout = TimeSpan.FromSeconds(20) };
        c.DefaultRequestHeaders.UserAgent.ParseAdd("LumeConsole/1.2 (+https://recomplauncher.com)");
        return c;
    }

    public async Task<RecompCatalogResult> LoadCatalogAsync(bool forceRefresh = false)
    {
        string? rawJson = null;
        bool fromCache = false;

        try
        {
            var cachePath = _store.RecompCatalogCachePath;
            bool cacheFresh = File.Exists(cachePath) && (DateTime.UtcNow - File.GetLastWriteTimeUtc(cachePath)) < CacheTtl;

            if (!forceRefresh && cacheFresh)
            {
                rawJson = await File.ReadAllTextAsync(cachePath);
                fromCache = true;
            }
            else
            {
                try
                {
                    rawJson = await Http.GetStringAsync(CatalogUrl);
                    await File.WriteAllTextAsync(cachePath, rawJson);
                }
                catch
                {
                    if (File.Exists(cachePath))
                    {
                        rawJson = await File.ReadAllTextAsync(cachePath);
                        fromCache = true;
                    }
                    else
                    {
                        throw;
                    }
                }
            }

            ParseCatalog(rawJson);
            await TryApplyPlayerScoresAsync();
            SyncInstalledFlags();

            var origins = _entries
                .Select(e => e.Origin)
                .Where(o => !string.IsNullOrWhiteSpace(o))
                .GroupBy(o => o, StringComparer.OrdinalIgnoreCase)
                .OrderByDescending(g => g.Count())
                .Select(g => g.Key)
                .Take(16)
                .ToList();

            return new RecompCatalogResult
            {
                Ok = true,
                FromCache = fromCache,
                Updated = _updated,
                Total = _entries.Count,
                Origins = origins,
                Items = _entries
            };
        }
        catch (Exception ex)
        {
            return new RecompCatalogResult
            {
                Ok = false,
                Error = ex.Message,
                Items = _entries
            };
        }
    }

    public RecompCatalogResult Query(string? search, string? origin, string? sort = "popular", int limit = 80)
    {
        SyncInstalledFlags();
        IEnumerable<RecompEntryDto> q = _entries;

        if (!string.IsNullOrWhiteSpace(origin) && !origin.Equals("all", StringComparison.OrdinalIgnoreCase))
        {
            if (origin.Equals("installed", StringComparison.OrdinalIgnoreCase))
                q = q.Where(e => e.Installed);
            else
                q = q.Where(e => e.Origin.Equals(origin, StringComparison.OrdinalIgnoreCase));
        }

        if (!string.IsNullOrWhiteSpace(search))
        {
            var s = search.Trim();
            q = q.Where(e =>
                e.Name.Contains(s, StringComparison.OrdinalIgnoreCase) ||
                e.Game.Contains(s, StringComparison.OrdinalIgnoreCase) ||
                e.Origin.Contains(s, StringComparison.OrdinalIgnoreCase) ||
                e.Author.Contains(s, StringComparison.OrdinalIgnoreCase) ||
                e.Blurb.Contains(s, StringComparison.OrdinalIgnoreCase));
        }

        q = (sort ?? "popular").ToLowerInvariant() switch
        {
            "new" => q.OrderByDescending(e => e.Added, StringComparer.Ordinal)
                      .ThenByDescending(e => e.ReleasedAt, StringComparer.Ordinal)
                      .ThenByDescending(e => e.Downloads),
            "top-rated" => q.Where(e => e.Rating > 0 || e.Stars > 0)
                            .OrderByDescending(e => e.Rating)
                            .ThenByDescending(e => e.Players)
                            .ThenByDescending(e => e.Stars)
                            .ThenByDescending(e => e.Downloads),
            "updated" => q.OrderByDescending(e => e.ReleasedAt, StringComparer.Ordinal)
                          .ThenByDescending(e => e.Downloads),
            _ => q.OrderByDescending(e => e.Downloads + e.Stars * 15)
        };

        var list = q.Take(Math.Clamp(limit, 12, 200)).ToList();
        var origins = _entries
            .Select(e => e.Origin)
            .Where(o => !string.IsNullOrWhiteSpace(o))
            .GroupBy(o => o, StringComparer.OrdinalIgnoreCase)
            .OrderByDescending(g => g.Count())
            .Select(g => g.Key)
            .Take(16)
            .ToList();

        return new RecompCatalogResult
        {
            Ok = true,
            Updated = _updated,
            Total = _entries.Count,
            Origins = origins,
            Items = list
        };
    }

    public RecompEntryDto? FindById(string id)
        => _entries.FirstOrDefault(e => e.Id.Equals(id, StringComparison.OrdinalIgnoreCase));

    public void OpenReleasesPage(string? recompId)
    {
        var entry = !string.IsNullOrWhiteSpace(recompId) ? FindById(recompId) : null;
        var url = entry != null && !string.IsNullOrWhiteSpace(entry.Repo)
            ? $"https://github.com/{entry.Repo}/releases"
            : RecompReleasesPage;
        Process.Start(new ProcessStartInfo { FileName = url, UseShellExecute = true });
    }

    /// <summary>
    /// Downloads the Windows release ZIP directly from the recomp's GitHub repository,
    /// extracts it to %USERPROFILE%\Games\Recomps\<id>, finds the main .exe and registers it in LUME CONSOLE.
    /// </summary>
    public async Task<(bool Ok, string Message, CustomGameEntry? Added)> DownloadAndInstallAsync(
        string recompId,
        Action<string, int>? onProgress = null)
    {
        var entry = FindById(recompId);
        if (entry == null) return (false, "Recomp não encontrado no catálogo.", null);
        if (string.IsNullOrWhiteSpace(entry.Repo)) return (false, "Este item não possui repositório GitHub configurado.", null);

        try
        {
            onProgress?.Invoke($"Consultando GitHub Releases de {entry.Name}...", 10);
            var apiUrl = $"https://api.github.com/repos/{entry.Repo}/releases/latest";
            string relJson;
            try
            {
                relJson = await Http.GetStringAsync(apiUrl);
            }
            catch
            {
                var listJson = await Http.GetStringAsync($"https://api.github.com/repos/{entry.Repo}/releases?per_page=3");
                using var arrDoc = JsonDocument.Parse(listJson);
                if (arrDoc.RootElement.ValueKind != JsonValueKind.Array || arrDoc.RootElement.GetArrayLength() == 0)
                    return (false, "Nenhuma release publicada encontrada no GitHub.", null);
                relJson = arrDoc.RootElement[0].GetRawText();
            }

            using var doc = JsonDocument.Parse(relJson);
            if (!doc.RootElement.TryGetProperty("assets", out var assets) || assets.ValueKind != JsonValueKind.Array)
                return (false, "Release sem arquivos disponíveis para download.", null);

            string? downloadUrl = null;
            string? assetName = null;

            // Match catalog pattern first, then fallback to Windows zip/exe heuristics
            var pattern = !string.IsNullOrWhiteSpace(entry.WindowsAsset)
                ? "^" + Regex.Escape(entry.WindowsAsset).Replace("\\*", ".*") + "$"
                : null;

            foreach (var a in assets.EnumerateArray())
            {
                var name = a.TryGetProperty("name", out var n) ? n.GetString() ?? "" : "";
                var url = a.TryGetProperty("browser_download_url", out var u) ? u.GetString() : null;
                if (string.IsNullOrWhiteSpace(url)) continue;

                if (pattern != null && Regex.IsMatch(name, pattern, RegexOptions.IgnoreCase))
                {
                    downloadUrl = url;
                    assetName = name;
                    break;
                }
            }

            if (downloadUrl == null)
            {
                foreach (var a in assets.EnumerateArray())
                {
                    var name = a.TryGetProperty("name", out var n) ? n.GetString() ?? "" : "";
                    var url = a.TryGetProperty("browser_download_url", out var u) ? u.GetString() : null;
                    if (string.IsNullOrWhiteSpace(url)) continue;
                    var low = name.ToLowerInvariant();
                    if ((low.Contains("win") || low.Contains("x64") || low.EndsWith(".exe")) &&
                        (low.EndsWith(".zip") || low.EndsWith(".exe")) &&
                        !low.Contains("linux") && !low.Contains("mac") && !low.Contains("android"))
                    {
                        downloadUrl = url;
                        assetName = name;
                        break;
                    }
                }
            }

            if (downloadUrl == null || assetName == null)
            {
                OpenReleasesPage(recompId);
                return (false, "Arquivo Windows automático não encontrado — abrimos a página de Releases no navegador.", null);
            }

            var installBase = Path.Combine(
                Environment.GetFolderPath(Environment.SpecialFolder.UserProfile),
                "Games", "Recomps", Regex.Replace(entry.Id, @"[^a-zA-Z0-9_-]", "_"));
            Directory.CreateDirectory(installBase);

            var tempFile = Path.Combine(Path.GetTempPath(), $"lume-recomp-{Guid.NewGuid():N}-{assetName}");
            onProgress?.Invoke($"Baixando {assetName}...", 30);

            using (var resp = await Http.GetAsync(downloadUrl, HttpCompletionOption.ResponseHeadersRead))
            {
                resp.EnsureSuccessStatusCode();
                var total = resp.Content.Headers.ContentLength ?? -1;
                await using var src = await resp.Content.ReadAsStreamAsync();
                await using var dst = File.Create(tempFile);
                var buf = new byte[81920];
                long read = 0;
                int n;
                while ((n = await src.ReadAsync(buf)) > 0)
                {
                    await dst.WriteAsync(buf.AsMemory(0, n));
                    read += n;
                    if (total > 0)
                    {
                        int pct = 30 + (int)(50.0 * read / total);
                        onProgress?.Invoke($"Baixando {assetName} ({read / 1048576.0:F1} MB)...", Math.Min(80, pct));
                    }
                }
            }

            string? mainExe = null;
            if (assetName.EndsWith(".zip", StringComparison.OrdinalIgnoreCase))
            {
                onProgress?.Invoke("Extraindo arquivos...", 86);
                ZipFile.ExtractToDirectory(tempFile, installBase, overwriteFiles: true);
                try { File.Delete(tempFile); } catch { }

                mainExe = Directory.GetFiles(installBase, "*.exe", SearchOption.AllDirectories)
                    .Where(f => !Path.GetFileName(f).Contains("unins", StringComparison.OrdinalIgnoreCase) &&
                                !Path.GetFileName(f).Contains("crash", StringComparison.OrdinalIgnoreCase))
                    .OrderByDescending(f => new FileInfo(f).Length)
                    .FirstOrDefault();
            }
            else if (assetName.EndsWith(".exe", StringComparison.OrdinalIgnoreCase))
            {
                var destExe = Path.Combine(installBase, assetName);
                File.Move(tempFile, destExe, overwrite: true);
                mainExe = destExe;
            }

            if (string.IsNullOrWhiteSpace(mainExe))
                return (false, $"Baixado em {installBase}, mas nenhum .exe principal foi encontrado.", null);

            var added = RegisterLinkedRecomp(entry, mainExe);
            onProgress?.Invoke("Concluído!", 100);
            return (true, $"{entry.Name} instalado e adicionado à biblioteca!", added);
        }
        catch (Exception ex)
        {
            return (false, $"Erro ao baixar recomp: {ex.Message}", null);
        }
    }

    public CustomGameEntry RegisterLinkedRecomp(RecompEntryDto entry, string exePath)
    {
        var list = _store.LoadCustomGames();
        var gameId = $"recomp:{entry.Id}";
        list.RemoveAll(c => c.Id.Equals(gameId, StringComparison.OrdinalIgnoreCase));

        var custom = new CustomGameEntry
        {
            Id = gameId,
            Name = entry.Name,
            ExePath = exePath,
            InstallDir = Path.GetDirectoryName(exePath) ?? "",
            CoverUrl = entry.Cover,
            HeroUrl = entry.Hero,
            Platform = "recomp",
            PlatformLabel = $"Recomp · {entry.Origin.ToUpperInvariant()}",
            RecompId = entry.Id,
            OriginConsole = entry.Origin,
            AddedAt = DateTimeOffset.UtcNow.ToUnixTimeMilliseconds()
        };

        list.Add(custom);
        _store.SaveCustomGames(list);
        SyncInstalledFlags();
        return custom;
    }

    private void SyncInstalledFlags()
    {
        var installedByRecomp = _store.LoadCustomGames()
            .Where(c => !string.IsNullOrWhiteSpace(c.RecompId))
            .ToDictionary(c => c.RecompId!, c => c.Id, StringComparer.OrdinalIgnoreCase);

        foreach (var e in _entries)
        {
            if (installedByRecomp.TryGetValue(e.Id, out var gid))
            {
                e.Installed = true;
                e.InstalledGameId = gid;
            }
            else
            {
                e.Installed = false;
                e.InstalledGameId = null;
            }
        }
    }

    private void ParseCatalog(string rawJson)
    {
        using var doc = JsonDocument.Parse(rawJson);
        var root = doc.RootElement;
        _updated = root.TryGetProperty("updated", out var u) ? u.GetString() ?? "" : "";

        var list = new List<RecompEntryDto>();
        if (!root.TryGetProperty("apps", out var apps) || apps.ValueKind != JsonValueKind.Array)
        {
            _entries = list;
            return;
        }

        foreach (var el in apps.EnumerateArray())
        {
            try
            {
                // Keep Windows-compatible entries (or entries that don't restrict systems)
                bool hasWindows = true;
                if (el.TryGetProperty("systems", out var sys) && sys.ValueKind == JsonValueKind.Array && sys.GetArrayLength() > 0)
                {
                    hasWindows = sys.EnumerateArray().Any(s => string.Equals(s.GetString(), "windows", StringComparison.OrdinalIgnoreCase));
                }
                if (!hasWindows) continue;

                var id = GetStr(el, "id");
                var name = GetStr(el, "name");
                if (string.IsNullOrWhiteSpace(id) || string.IsNullOrWhiteSpace(name)) continue;

                string? winAsset = null;
                if (el.TryGetProperty("assets", out var a) && a.ValueKind == JsonValueKind.Object)
                    winAsset = GetStr(a, "windows");

                var tags = new List<string>();
                if (el.TryGetProperty("tags", out var t) && t.ValueKind == JsonValueKind.Array)
                {
                    foreach (var item in t.EnumerateArray().Take(4))
                        if (item.GetString() is { Length: > 0 } ts) tags.Add(ts);
                }

                var addedStr = GetStr(el, "added") ?? "";
                var releasedAt = GetStr(el, "released_at") ?? GetStr(el, "released") ?? "";
                double igdbRating = 0;
                if (el.TryGetProperty("about", out var aboutEl) && aboutEl.ValueKind == JsonValueKind.Object &&
                    aboutEl.TryGetProperty("rating", out var ratEl) && ratEl.TryGetDouble(out var rVal))
                {
                    igdbRating = Math.Round(rVal, 1);
                }

                bool isNew = false;
                if (DateTime.TryParse(addedStr, out var addedDt))
                    isNew = (DateTime.UtcNow - addedDt).TotalDays <= 45;

                list.Add(new RecompEntryDto
                {
                    Id = id,
                    Name = name,
                    Game = GetStr(el, "game") ?? name,
                    Origin = (GetStr(el, "origin") ?? "other").ToLowerInvariant(),
                    Repo = GetStr(el, "repo") ?? "",
                    Version = GetStr(el, "version") ?? "",
                    Size = GetStr(el, "size") ?? "",
                    Blurb = GetStr(el, "blurb") ?? "",
                    Needs = GetStr(el, "needs") ?? "",
                    Author = GetStr(el, "author") ?? "",
                    Cover = GetStr(el, "cover") ?? GetStr(el, "project_grid") ?? GetStr(el, "icon"),
                    Hero = GetStr(el, "hero") ?? GetStr(el, "cover"),
                    Logo = GetStr(el, "logo"),
                    WindowsAsset = winAsset,
                    Downloads = GetLong(el, "downloads"),
                    Stars = GetLong(el, "stars"),
                    Added = addedStr,
                    ReleasedAt = releasedAt,
                    Rating = igdbRating,
                    Players = (int)GetLong(el, "players"),
                    IsNew = isNew,
                    Tags = tags
                });
            }
            catch { }
        }

        // Sort by downloads + stars so the best-known recomps appear first
        _entries = list
            .OrderByDescending(e => e.Downloads + e.Stars * 15)
            .ToList();
    }

    private async Task TryApplyPlayerScoresAsync()
    {
        try
        {
            var json = await Http.GetStringAsync(ScoresUrl);
            using var doc = JsonDocument.Parse(json);
            if (!doc.RootElement.TryGetProperty("pc", out var pcEl) || pcEl.ValueKind != JsonValueKind.Object)
                return;

            var byId = _entries.ToDictionary(e => e.Id, StringComparer.OrdinalIgnoreCase);
            foreach (var prop in pcEl.EnumerateObject())
            {
                if (!byId.TryGetValue(prop.Name, out var entry)) continue;
                double score = 0;
                if (prop.Value.ValueKind == JsonValueKind.Number && prop.Value.TryGetDouble(out var n))
                    score = n;
                else if (prop.Value.ValueKind == JsonValueKind.Object)
                {
                    if (prop.Value.TryGetProperty("score", out var sc) && sc.TryGetDouble(out var s)) score = s;
                    else if (prop.Value.TryGetProperty("pct", out var pc) && pc.TryGetDouble(out var p)) score = p;
                }
                if (score > 0)
                {
                    entry.Rating = score <= 5.0 ? Math.Round(score * 20.0, 1) : Math.Round(score, 1);
                }
            }
        }
        catch { }
    }

    private static string? GetStr(JsonElement el, string prop)
        => el.TryGetProperty(prop, out var v) && v.ValueKind == JsonValueKind.String ? v.GetString() : null;

    private static long GetLong(JsonElement el, string prop)
        => el.TryGetProperty(prop, out var v) && v.TryGetInt64(out var l) ? l : 0;
}
