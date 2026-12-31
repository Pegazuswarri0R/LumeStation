using System.Text;
using System.Text.Json;
using Microsoft.Web.WebView2.Core;
using Microsoft.Web.WebView2.WinForms;

namespace LumeConsole.Services;

public sealed class TransferredCookieDto
{
    public string Name { get; set; } = "";
    public string Value { get; set; } = "";
    public string Domain { get; set; } = "";
    public string Path { get; set; } = "/";
    public double Expires { get; set; }
    public bool IsHttpOnly { get; set; }
    public bool IsSecure { get; set; }
    public int SameSite { get; set; }
}

/// <summary>
/// Safely imports LumeStation's own WebView2 session cookies (YouTube TV, Netflix, Spotify,
/// Prime Video, Disney+, Twitch, Steam/Epic/GOG/Xbox Store Browser) exported by LumeStation OS Builder
/// via Microsoft's official CoreWebView2.CookieManager API, re-encrypting them natively under the
/// new Windows user's DPAPI (e.g., LumeGamer in LumeStation OS) and deleting the staging file immediately.
/// </summary>
public static class WebViewCookieTransfer
{
    public const string PendingFileName = "pending-webview-cookies.json";

    private static readonly JsonSerializerOptions JsonOpts = new()
    {
        PropertyNamingPolicy = JsonNamingPolicy.CamelCase,
        PropertyNameCaseInsensitive = true
    };

    public static async Task<int> ImportAllPendingAsync(string dataDir, string profileWebViewDir)
    {
        var pendingPath = Path.Combine(dataDir, PendingFileName);
        if (!File.Exists(pendingPath)) return 0;

        int totalImported = 0;
        try
        {
            var raw = await File.ReadAllTextAsync(pendingPath);
            var sessions = JsonSerializer.Deserialize<Dictionary<string, List<TransferredCookieDto>>>(raw, JsonOpts);
            if (sessions == null || sessions.Count == 0)
            {
                try { File.Delete(pendingPath); } catch { }
                return 0;
            }

            foreach (var kv in sessions)
            {
                var sessionName = kv.Key?.Trim();
                var cookies = kv.Value;
                if (string.IsNullOrWhiteSpace(sessionName) || cookies == null || cookies.Count == 0)
                    continue;

                try
                {
                    var sessionDir = Path.Combine(profileWebViewDir, sessionName);
                    Directory.CreateDirectory(sessionDir);

                    using var hiddenForm = new Form
                    {
                        ShowInTaskbar = false,
                        Opacity = 0,
                        Size = new Size(1, 1),
                        StartPosition = FormStartPosition.Manual,
                        Location = new Point(-32000, -32000)
                    };
                    using var wv = new WebView2 { Dock = DockStyle.Fill };
                    hiddenForm.Controls.Add(wv);
                    hiddenForm.Show();

                    var opts = sessionName.Equals("pip-player", StringComparison.OrdinalIgnoreCase)
                        ? MemoryOptimizer.CreateMediaWebViewOptions()
                        : MemoryOptimizer.CreateLeanWebViewOptions();
                    var env = await CoreWebView2Environment.CreateAsync(null, sessionDir, opts);
                    await wv.EnsureCoreWebView2Async(env);

                    if (wv.CoreWebView2 != null)
                    {
                        var mgr = wv.CoreWebView2.CookieManager;
                        foreach (var dto in cookies)
                        {
                            try
                            {
                                if (string.IsNullOrWhiteSpace(dto.Name) || string.IsNullOrWhiteSpace(dto.Domain))
                                    continue;
                                var c = mgr.CreateCookie(
                                    dto.Name,
                                    dto.Value ?? "",
                                    dto.Domain,
                                    string.IsNullOrWhiteSpace(dto.Path) ? "/" : dto.Path);
                                c.IsHttpOnly = dto.IsHttpOnly;
                                c.IsSecure = dto.IsSecure;
                                if (dto.Expires > 0)
                                {
                                    try { c.Expires = DateTimeOffset.FromUnixTimeSeconds((long)dto.Expires).UtcDateTime; }
                                    catch { }
                                }
                                c.SameSite = dto.SameSite switch
                                {
                                    0 => CoreWebView2CookieSameSiteKind.None,
                                    1 => CoreWebView2CookieSameSiteKind.Lax,
                                    2 => CoreWebView2CookieSameSiteKind.Strict,
                                    _ => CoreWebView2CookieSameSiteKind.Lax
                                };
                                mgr.AddOrUpdateCookie(c);
                                totalImported++;
                            }
                            catch { }
                        }
                        // Allow Chromium network service a brief moment to flush SQLite cookies to disk
                        await Task.Delay(350);
                    }
                    hiddenForm.Hide();
                }
                catch { }
            }
        }
        catch { }
        finally
        {
            // Security: always delete the one-time staging file right after import!
            try { if (File.Exists(pendingPath)) File.Delete(pendingPath); } catch { }
        }
        return totalImported;
    }
}
