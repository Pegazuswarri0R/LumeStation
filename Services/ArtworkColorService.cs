using System.Collections.Concurrent;
using System.Drawing;
using System.Drawing.Drawing2D;
using System.Text.Json;

namespace LumeConsole.Services;

public sealed class ArtworkColorDto
{
    public string Hex { get; set; } = "#7c5cff";
    public string SecondaryHex { get; set; } = "#38bdf8";
    public string Rgb { get; set; } = "124, 92, 255";
}

/// <summary>
/// Extracts a vibrant, dark-UI-safe dominant accent color from local or remote game covers
/// using HSL bucket weighting, with persistent JSON cache in %APPDATA%\LumeConsole\art-colors.json.
/// </summary>
public sealed class ArtworkColorService
{
    private static readonly HttpClient Http = new()
    {
        Timeout = TimeSpan.FromSeconds(5)
    };

    private static readonly JsonSerializerOptions JsonOpts = new()
    {
        PropertyNamingPolicy = JsonNamingPolicy.CamelCase,
        PropertyNameCaseInsensitive = true,
        WriteIndented = true
    };

    private readonly string _cachePath;
    private readonly string _customArtDir;
    private readonly ConcurrentDictionary<string, ArtworkColorDto> _cache = new(StringComparer.OrdinalIgnoreCase);
    private readonly object _saveLock = new();

    public ArtworkColorService(SettingsStore store)
    {
        _cachePath = store.ArtColorsCachePath;
        _customArtDir = store.CustomArtDir;
        LoadCache();
    }

    public void Invalidate(string gameId)
    {
        if (string.IsNullOrWhiteSpace(gameId)) return;
        if (_cache.TryRemove(gameId, out _)) SaveCache();
    }

    public Dictionary<string, ArtworkColorDto> GetCachedSnapshot()
        => new(_cache, StringComparer.OrdinalIgnoreCase);

    public async Task<ArtworkColorDto?> GetOrExtractAsync(string gameId, string? artUrl, string? steamCacheDir)
    {
        if (string.IsNullOrWhiteSpace(gameId)) return null;
        if (_cache.TryGetValue(gameId, out var hit)) return hit;
        if (string.IsNullOrWhiteSpace(artUrl)) return null;

        try
        {
            byte[]? bytes = null;

            if (artUrl.StartsWith("https://lume-art.local/", StringComparison.OrdinalIgnoreCase))
            {
                var rel = Uri.UnescapeDataString(artUrl["https://lume-art.local/".Length..]).Split('?')[0].Replace('/', '\\');
                var localPath = Path.Combine(_customArtDir, rel);
                if (File.Exists(localPath))
                    bytes = await File.ReadAllBytesAsync(localPath);
            }
            else if (artUrl.StartsWith("https://lume-steam.local/", StringComparison.OrdinalIgnoreCase) &&
                !string.IsNullOrWhiteSpace(steamCacheDir))
            {
                var rel = Uri.UnescapeDataString(artUrl["https://lume-steam.local/".Length..]).Replace('/', '\\');
                var localPath = Path.Combine(steamCacheDir, rel);
                if (File.Exists(localPath))
                    bytes = await File.ReadAllBytesAsync(localPath);
            }
            else if (File.Exists(artUrl))
            {
                bytes = await File.ReadAllBytesAsync(artUrl);
            }
            else if (artUrl.StartsWith("https://", StringComparison.OrdinalIgnoreCase) ||
                     artUrl.StartsWith("http://", StringComparison.OrdinalIgnoreCase))
            {
                bytes = await Http.GetByteArrayAsync(artUrl);
            }

            if (bytes == null || bytes.Length == 0) return null;

            var extracted = ExtractDominantColor(bytes);
            if (extracted != null)
            {
                _cache[gameId] = extracted;
                SaveCache();
            }
            return extracted;
        }
        catch
        {
            return null;
        }
    }

    private static ArtworkColorDto? ExtractDominantColor(byte[] imageBytes)
    {
        using var ms = new MemoryStream(imageBytes);
        using var src = new Bitmap(ms);
        const int sampleSize = 36;
        using var small = new Bitmap(sampleSize, sampleSize);

        using (var g = Graphics.FromImage(small))
        {
            g.InterpolationMode = InterpolationMode.Bilinear;
            g.DrawImage(src, 0, 0, sampleSize, sampleSize);
        }

        // 18 hue buckets (20 deg each) weighted by saturation & mid-luminance
        var bucketScore = new double[18];
        var bucketR = new double[18];
        var bucketG = new double[18];
        var bucketB = new double[18];
        var bucketWeight = new double[18];

        double avgR = 0, avgG = 0, avgB = 0, avgCount = 0;

        for (int y = 2; y < sampleSize - 2; y++)
        {
            for (int x = 2; x < sampleSize - 2; x++)
            {
                var c = small.GetPixel(x, y);
                if (c.A < 200) continue;

                avgR += c.R; avgG += c.G; avgB += c.B; avgCount++;

                RgbToHsl(c.R, c.G, c.B, out double h, out double s, out double l);
                if (l < 0.14 || l > 0.88) continue; // ignore near-black and blown-out white
                if (s < 0.18) continue;             // ignore dull gray

                int idx = Math.Clamp((int)(h / 20.0), 0, 17);
                double lumWeight = 1.0 - Math.Abs(l - 0.52) * 1.4;
                double w = (0.35 + s * s * 2.4) * Math.Max(0.2, lumWeight);

                bucketScore[idx] += w;
                bucketR[idx] += c.R * w;
                bucketG[idx] += c.G * w;
                bucketB[idx] += c.B * w;
                bucketWeight[idx] += w;
            }
        }

        int bestIdx = -1;
        double bestScore = 0;
        for (int i = 0; i < 18; i++)
        {
            if (bucketScore[i] > bestScore)
            {
                bestScore = bucketScore[i];
                bestIdx = i;
            }
        }

        byte r, gCol, b;
        if (bestIdx >= 0 && bucketWeight[bestIdx] > 0)
        {
            r = (byte)Math.Clamp(bucketR[bestIdx] / bucketWeight[bestIdx], 0, 255);
            gCol = (byte)Math.Clamp(bucketG[bestIdx] / bucketWeight[bestIdx], 0, 255);
            b = (byte)Math.Clamp(bucketB[bestIdx] / bucketWeight[bestIdx], 0, 255);
        }
        else if (avgCount > 0)
        {
            r = (byte)Math.Clamp(avgR / avgCount, 0, 255);
            gCol = (byte)Math.Clamp(avgG / avgCount, 0, 255);
            b = (byte)Math.Clamp(avgB / avgCount, 0, 255);
        }
        else
        {
            return null;
        }

        // Normalize into a luminous, crisp console accent color on dark obsidian
        RgbToHsl(r, gCol, b, out double bh, out double bs, out double bl);
        double normS = bs < 0.12 ? 0.12 : Math.Clamp(bs * 1.15, 0.52, 0.92);
        double normL = Math.Clamp(bl, 0.54, 0.68);
        HslToRgb(bh, normS, normL, out byte nr, out byte ng, out byte nb);

        // Complementary shifted secondary accent (+32 deg)
        HslToRgb((bh + 32.0) % 360.0, Math.Clamp(normS * 0.95, 0.45, 0.88), Math.Clamp(normL + 0.04, 0.56, 0.74), out byte sr, out byte sg, out byte sb);

        return new ArtworkColorDto
        {
            Hex = $"#{nr:x2}{ng:x2}{nb:x2}",
            SecondaryHex = $"#{sr:x2}{sg:x2}{sb:x2}",
            Rgb = $"{nr}, {ng}, {nb}"
        };
    }

    private static void RgbToHsl(byte rByte, byte gByte, byte bByte, out double h, out double s, out double l)
    {
        double r = rByte / 255.0, g = gByte / 255.0, b = bByte / 255.0;
        double max = Math.Max(r, Math.Max(g, b));
        double min = Math.Min(r, Math.Min(g, b));
        l = (max + min) / 2.0;
        if (Math.Abs(max - min) < 1e-6)
        {
            h = 0; s = 0;
            return;
        }
        double d = max - min;
        s = l > 0.5 ? d / (2.0 - max - min) : d / (max + min);
        if (max == r) h = ((g - b) / d + (g < b ? 6 : 0)) * 60.0;
        else if (max == g) h = ((b - r) / d + 2) * 60.0;
        else h = ((r - g) / d + 4) * 60.0;
    }

    private static void HslToRgb(double h, double s, double l, out byte r, out byte g, out byte b)
    {
        double c = (1.0 - Math.Abs(2.0 * l - 1.0)) * s;
        double x = c * (1.0 - Math.Abs((h / 60.0) % 2.0 - 1.0));
        double m = l - c / 2.0;
        double r1, g1, b1;
        if (h < 60) { r1 = c; g1 = x; b1 = 0; }
        else if (h < 120) { r1 = x; g1 = c; b1 = 0; }
        else if (h < 180) { r1 = 0; g1 = c; b1 = x; }
        else if (h < 240) { r1 = 0; g1 = x; b1 = c; }
        else if (h < 300) { r1 = x; g1 = 0; b1 = c; }
        else { r1 = c; g1 = 0; b1 = x; }

        r = (byte)Math.Clamp(Math.Round((r1 + m) * 255), 0, 255);
        g = (byte)Math.Clamp(Math.Round((g1 + m) * 255), 0, 255);
        b = (byte)Math.Clamp(Math.Round((b1 + m) * 255), 0, 255);
    }

    private void LoadCache()
    {
        try
        {
            if (!File.Exists(_cachePath)) return;
            var map = JsonSerializer.Deserialize<Dictionary<string, ArtworkColorDto>>(File.ReadAllText(_cachePath), JsonOpts);
            if (map == null) return;
            foreach (var kv in map) _cache[kv.Key] = kv.Value;
        }
        catch { }
    }

    private void SaveCache()
    {
        lock (_saveLock)
        {
            try
            {
                File.WriteAllText(_cachePath, JsonSerializer.Serialize(_cache, JsonOpts));
            }
            catch { }
        }
    }
}
