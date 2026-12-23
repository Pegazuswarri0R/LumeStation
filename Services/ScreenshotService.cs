using System.Diagnostics;
using System.Drawing;
using System.Drawing.Imaging;
using System.Text.Json;
using System.Text.RegularExpressions;
using System.Windows.Forms;

namespace LumeConsole.Services;

public sealed class ScreenshotEntryDto
{
    public string Id { get; set; } = "";
    public string GameId { get; set; } = "";
    public string GameName { get; set; } = "Área de Trabalho";
    public string Platform { get; set; } = "pc";
    public string RelativePath { get; set; } = "";
    public string FilePath { get; set; } = "";
    public string Url { get; set; } = "";
    public int Width { get; set; }
    public int Height { get; set; }
    public long SizeBytes { get; set; }
    public long CapturedAt { get; set; }
}

/// <summary>
/// Instant in-game / desktop PNG screenshot capture + per-game organized Gallery
/// served locally over https://lume-shots.local/ with zero external dependencies.
/// </summary>
public sealed class ScreenshotService
{
    private static readonly JsonSerializerOptions JsonOpts = new()
    {
        WriteIndented = true,
        PropertyNamingPolicy = JsonNamingPolicy.CamelCase,
        PropertyNameCaseInsensitive = true
    };

    private readonly object _lock = new();
    private List<ScreenshotEntryDto> _entries = new();

    public string ScreenshotsDir { get; }
    private string GalleryIndexPath => Path.Combine(ScreenshotsDir, "gallery.json");

    public ScreenshotService(SettingsStore store)
    {
        ScreenshotsDir = Path.Combine(store.DataDir, "screenshots");
        Directory.CreateDirectory(ScreenshotsDir);
        LoadIndex();
    }

    public (bool Ok, string Message, ScreenshotEntryDto? Entry) CaptureScreen(
        string? gameId = null,
        string? gameName = null,
        string? platform = null)
    {
        try
        {
            var bounds = Screen.PrimaryScreen?.Bounds ?? new Rectangle(0, 0, 1920, 1080);
            var cleanGame = string.IsNullOrWhiteSpace(gameName) ? "LumeStation" : gameName.Trim();
            var slug = Regex.Replace(cleanGame.ToLowerInvariant(), @"[^a-z0-9_-]+", "-").Trim('-');
            if (string.IsNullOrWhiteSpace(slug)) slug = "geral";
            if (slug.Length > 42) slug = slug[..42];

            var gameDir = Path.Combine(ScreenshotsDir, slug);
            Directory.CreateDirectory(gameDir);

            var stamp = DateTime.Now.ToString("yyyyMMdd-HHmmss-fff");
            var fileName = $"{slug}_{stamp}.png";
            var fullPath = Path.Combine(gameDir, fileName);

            using (var bmp = new Bitmap(bounds.Width, bounds.Height, PixelFormat.Format24bppRgb))
            using (var g = Graphics.FromImage(bmp))
            {
                g.CopyFromScreen(bounds.Left, bounds.Top, 0, 0, bounds.Size, CopyPixelOperation.SourceCopy);
                bmp.Save(fullPath, ImageFormat.Png);
            }

            var relPath = $"{slug}/{fileName}";
            var fi = new FileInfo(fullPath);
            var entry = new ScreenshotEntryDto
            {
                Id = Guid.NewGuid().ToString("N")[..12],
                GameId = gameId ?? "",
                GameName = cleanGame,
                Platform = string.IsNullOrWhiteSpace(platform) ? "pc" : platform,
                RelativePath = relPath,
                FilePath = fullPath,
                Url = $"https://lume-shots.local/{Uri.EscapeDataString(slug)}/{Uri.EscapeDataString(fileName)}",
                Width = bounds.Width,
                Height = bounds.Height,
                SizeBytes = fi.Exists ? fi.Length : 0,
                CapturedAt = DateTimeOffset.UtcNow.ToUnixTimeMilliseconds()
            };

            lock (_lock)
            {
                _entries.Insert(0, entry);
                if (_entries.Count > 500) _entries = _entries.Take(500).ToList();
            }
            SaveIndex();
            return (true, $"Captura salva em {cleanGame} ({bounds.Width}x{bounds.Height})!", entry);
        }
        catch (Exception ex)
        {
            return (false, $"Erro ao capturar tela: {ex.Message}", null);
        }
    }

    public List<ScreenshotEntryDto> GetGallery(string? gameFilter = null)
    {
        lock (_lock)
        {
            bool pruned = false;
            var valid = new List<ScreenshotEntryDto>();
            foreach (var e in _entries)
            {
                if (!string.IsNullOrWhiteSpace(e.FilePath) && File.Exists(e.FilePath))
                {
                    if (string.IsNullOrWhiteSpace(e.Url) && !string.IsNullOrWhiteSpace(e.RelativePath))
                    {
                        var parts = e.RelativePath.Split('/');
                        if (parts.Length == 2)
                            e.Url = $"https://lume-shots.local/{Uri.EscapeDataString(parts[0])}/{Uri.EscapeDataString(parts[1])}";
                    }
                    valid.Add(e);
                }
                else
                {
                    pruned = true;
                }
            }
            if (pruned)
            {
                _entries = valid;
                SaveIndex();
            }

            if (string.IsNullOrWhiteSpace(gameFilter) || gameFilter == "all")
                return valid.ToList();

            return valid
                .Where(x => x.GameName.Equals(gameFilter, StringComparison.OrdinalIgnoreCase) ||
                            x.GameId.Equals(gameFilter, StringComparison.OrdinalIgnoreCase))
                .ToList();
        }
    }

    public bool DeleteScreenshot(string id)
    {
        ScreenshotEntryDto? target = null;
        lock (_lock)
        {
            target = _entries.FirstOrDefault(x => x.Id.Equals(id, StringComparison.OrdinalIgnoreCase));
            if (target != null) _entries.Remove(target);
        }
        if (target == null) return false;
        try { if (File.Exists(target.FilePath)) File.Delete(target.FilePath); } catch { }
        SaveIndex();
        return true;
    }

    public bool OpenFolder(string? filePath = null)
    {
        try
        {
            if (!string.IsNullOrWhiteSpace(filePath) && File.Exists(filePath))
            {
                Process.Start(new ProcessStartInfo("explorer.exe", $"/select,\"{filePath}\"") { UseShellExecute = true });
                return true;
            }
            Directory.CreateDirectory(ScreenshotsDir);
            Process.Start(new ProcessStartInfo { FileName = ScreenshotsDir, UseShellExecute = true });
            return true;
        }
        catch { return false; }
    }

    private void LoadIndex()
    {
        try
        {
            if (File.Exists(GalleryIndexPath))
            {
                var loaded = JsonSerializer.Deserialize<List<ScreenshotEntryDto>>(File.ReadAllText(GalleryIndexPath), JsonOpts);
                if (loaded != null) _entries = loaded;
            }
        }
        catch { _entries = new(); }
    }

    private void SaveIndex()
    {
        try
        {
            lock (_lock)
            {
                Directory.CreateDirectory(ScreenshotsDir);
                File.WriteAllText(GalleryIndexPath, JsonSerializer.Serialize(_entries, JsonOpts));
            }
        }
        catch { }
    }
}
