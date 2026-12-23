using System.Text.Json;
using System.Text.RegularExpressions;
using LumeConsole.Services;
using Microsoft.Web.WebView2.Core;
using Microsoft.Web.WebView2.WinForms;

namespace LumeConsole;

/// <summary>
/// Non-modal authenticated WebView2 login window using a postMessage async JS bridge
/// (never relies on ExecuteScriptAsync returning a Promise object, completely fixing GOG/Epic/Xbox sync).
/// </summary>
internal sealed class StoreLoginForm : Form
{
    private readonly string _store;
    private readonly string _startUrl;
    private readonly string _userDataDir;
    private readonly StoreAccountsService _accounts;
    private readonly WebView2 _web = new();
    private readonly Label _statusLabel = new();
    private readonly Button _syncBtn = new();
    private readonly Button _clearBtn = new();
    private readonly ProgressBar _progress = new();

    private CoreWebView2Environment? _env;
    private readonly List<Form> _childPopups = new();
    private readonly Dictionary<string, TaskCompletionSource<string>> _pendingScripts = new();
    private readonly object _captureLock = new();
    private readonly List<(string Title, string Ns, string OfferId, string Img)> _capturedEpicOrders = new();
    private readonly Dictionary<string, (string Id, string Title, string Img)> _capturedGogProducts = new(StringComparer.OrdinalIgnoreCase);
    private readonly Dictionary<string, (string ProductId, string Title, string Cover, string Hero)> _capturedXboxGames = new(StringComparer.OrdinalIgnoreCase);
    private readonly HashSet<string> _capturedXboxProductIds = new(StringComparer.OrdinalIgnoreCase);
    private string? _capturedXboxGamertag;
    private bool _closing;
    private bool _webReady;
    private bool _syncInProgress;
    private bool _autoSyncTriggered;

    public bool Synced { get; private set; }
    public string SyncMessage { get; private set; } = "";

    public StoreLoginForm(string store, string userDataDir, StoreAccountsService accounts, Icon? appIcon)
    {
        _store = store.ToLowerInvariant();
        _userDataDir = userDataDir;
        _accounts = accounts;

        var (url, title) = StoreAccountsService.GetLoginInfo(_store);
        _startUrl = url;
        Text = $"LUME CONSOLE — {title}";
        Size = new Size(1160, 800);
        MinimumSize = new Size(860, 580);
        StartPosition = FormStartPosition.CenterScreen;
        BackColor = Color.FromArgb(12, 14, 22);
        ForeColor = Color.White;
        if (appIcon != null) Icon = appIcon;

        var topBar = new Panel
        {
            Dock = DockStyle.Top,
            Height = 58,
            BackColor = Color.FromArgb(18, 21, 34),
            Padding = new Padding(16, 10, 16, 10)
        };

        _statusLabel.Text = $"Carregando página de login ({_store.ToUpperInvariant()})...";
        _statusLabel.ForeColor = Color.FromArgb(203, 213, 225);
        _statusLabel.Font = new Font("Segoe UI", 9.5f, FontStyle.Regular);
        _statusLabel.AutoSize = false;
        _statusLabel.Dock = DockStyle.Fill;
        _statusLabel.TextAlign = ContentAlignment.MiddleLeft;

        var closeBtn = new Button
        {
            Text = "Fechar",
            Dock = DockStyle.Right,
            Width = 86,
            FlatStyle = FlatStyle.Flat,
            BackColor = Color.FromArgb(38, 43, 62),
            ForeColor = Color.White,
            Cursor = Cursors.Hand
        };
        closeBtn.FlatAppearance.BorderSize = 0;
        closeBtn.Click += (_, _) => Close();

        var spacer1 = new Panel { Dock = DockStyle.Right, Width = 8 };

        var reloadBtn = new Button
        {
            Text = "↻",
            Dock = DockStyle.Right,
            Width = 40,
            FlatStyle = FlatStyle.Flat,
            BackColor = Color.FromArgb(38, 43, 62),
            ForeColor = Color.White,
            Cursor = Cursors.Hand
        };
        reloadBtn.FlatAppearance.BorderSize = 0;
        reloadBtn.Click += (_, _) =>
        {
            if (_webReady && _web.CoreWebView2 != null)
                _web.CoreWebView2.Reload();
        };

        var spacer2 = new Panel { Dock = DockStyle.Right, Width = 8 };

        _clearBtn.Text = "🧹 Limpar Sessão";
        _clearBtn.Dock = DockStyle.Right;
        _clearBtn.Width = 128;
        _clearBtn.Enabled = false;
        _clearBtn.FlatStyle = FlatStyle.Flat;
        _clearBtn.BackColor = Color.FromArgb(46, 52, 74);
        _clearBtn.ForeColor = Color.FromArgb(226, 232, 240);
        _clearBtn.Font = new Font("Segoe UI", 8.5f, FontStyle.Regular);
        _clearBtn.Cursor = Cursors.Hand;
        _clearBtn.FlatAppearance.BorderSize = 0;
        _clearBtn.Click += async (_, _) => await ClearStoreCookiesAndReloadAsync();

        var spacer3 = new Panel { Dock = DockStyle.Right, Width = 8 };

        Button? importBtn = null;
        Panel? spacerImport = null;
        if (_store is "epic" or "gog")
        {
            importBtn = new Button
            {
                Text = "📋 Importar JSON",
                Dock = DockStyle.Right,
                Width = 128,
                FlatStyle = FlatStyle.Flat,
                BackColor = Color.FromArgb(62, 54, 118),
                ForeColor = Color.White,
                Font = new Font("Segoe UI", 8.5f, FontStyle.Bold),
                Cursor = Cursors.Hand
            };
            importBtn.FlatAppearance.BorderSize = 0;
            importBtn.Click += (_, _) => OpenBrowserJsonImportDialog();
            spacerImport = new Panel { Dock = DockStyle.Right, Width = 8 };
        }

        _syncBtn.Text = "✓ Sincronizar Biblioteca";
        _syncBtn.Dock = DockStyle.Right;
        _syncBtn.Width = 205;
        _syncBtn.Enabled = false;
        _syncBtn.FlatStyle = FlatStyle.Flat;
        _syncBtn.BackColor = Color.FromArgb(16, 185, 129);
        _syncBtn.ForeColor = Color.FromArgb(7, 8, 12);
        _syncBtn.Font = new Font("Segoe UI", 9.5f, FontStyle.Bold);
        _syncBtn.Cursor = Cursors.Hand;
        _syncBtn.FlatAppearance.BorderSize = 0;
        _syncBtn.Click += async (_, _) => await SyncCurrentSessionAsync();

        topBar.Controls.Add(_statusLabel);
        topBar.Controls.Add(_syncBtn);
        topBar.Controls.Add(spacer3);
        if (importBtn != null && spacerImport != null)
        {
            topBar.Controls.Add(importBtn);
            topBar.Controls.Add(spacerImport);
        }
        topBar.Controls.Add(_clearBtn);
        topBar.Controls.Add(spacer2);
        topBar.Controls.Add(reloadBtn);
        topBar.Controls.Add(spacer1);
        topBar.Controls.Add(closeBtn);

        _progress.Dock = DockStyle.Top;
        _progress.Height = 3;
        _progress.Style = ProgressBarStyle.Marquee;
        _progress.MarqueeAnimationSpeed = 24;

        _web.Dock = DockStyle.Fill;
        _web.DefaultBackgroundColor = Color.FromArgb(14, 16, 24);

        Controls.Add(_web);
        Controls.Add(_progress);
        Controls.Add(topBar);

        FormClosing += (_, _) =>
        {
            _closing = true;
            foreach (var p in _childPopups.ToList())
            {
                try { if (!p.IsDisposed) p.Close(); } catch { }
            }
            _childPopups.Clear();
            foreach (var tcs in _pendingScripts.Values) tcs.TrySetCanceled();
            _pendingScripts.Clear();
        };
        Shown += async (_, _) => await InitializeWebViewAsync(url);
    }

    private async Task InitializeWebViewAsync(string startUrl)
    {
        try
        {
            Directory.CreateDirectory(_userDataDir);
            _env = await CoreWebView2Environment.CreateAsync(null, _userDataDir);
            if (_closing || IsDisposed) return;

            await _web.EnsureCoreWebView2Async(_env);
            if (_closing || IsDisposed || _web.CoreWebView2 == null) return;

            var core = _web.CoreWebView2;
            // IMPORTANT: Do NOT override UserAgent with an outdated Chrome version — mismatched UA vs Sec-CH-UA
            // causes GOG (auth.gog.com), Epic, and OAuth/Cloudflare gates to block or loop login.
            core.Settings.AreDefaultContextMenusEnabled = true;
            core.Settings.IsStatusBarEnabled = false;
            core.Settings.AreDevToolsEnabled = true;

            core.WebMessageReceived += (_, args) =>
            {
                try
                {
                    var text = args.TryGetWebMessageAsString();
                    if (string.IsNullOrWhiteSpace(text)) return;
                    using var doc = JsonDocument.Parse(text);
                    if (doc.RootElement.TryGetProperty("__lumeSyncId", out var sid))
                    {
                        var key = sid.GetString() ?? "";
                        if (_pendingScripts.Remove(key, out var tcs))
                            tcs.TrySetResult(text);
                    }
                }
                catch { }
            };

            // Passive capture of Epic, GOG & Xbox JSON responses loaded naturally by the authenticated portal
            if (_store is "epic" or "gog" or "xbox")
                core.WebResourceResponseReceived += OnWebResourceResponseReceived;

            // Real OAuth popup window sharing the exact same WebView2 environment (preserves window.opener for GOG/Google/Apple/Steam SSO)
            core.NewWindowRequested += async (_, args) =>
            {
                if (_closing || IsDisposed || _env == null) return;
                var deferral = args.GetDeferral();
                try
                {
                    var popup = new Form
                    {
                        Text = $"LUME CONSOLE — Autenticação ({_store.ToUpperInvariant()})",
                        Size = new Size(560, 720),
                        StartPosition = FormStartPosition.CenterParent,
                        BackColor = Color.FromArgb(14, 16, 24),
                        Icon = Icon
                    };
                    var popupWeb = new WebView2
                    {
                        Dock = DockStyle.Fill,
                        DefaultBackgroundColor = Color.FromArgb(14, 16, 24)
                    };
                    popup.Controls.Add(popupWeb);
                    _childPopups.Add(popup);
                    popup.FormClosed += (_, _) => _childPopups.Remove(popup);
                    popup.Show(this);

                    await popupWeb.EnsureCoreWebView2Async(_env);
                    if (!popup.IsDisposed && popupWeb.CoreWebView2 != null)
                    {
                        popupWeb.CoreWebView2.WindowCloseRequested += (_, _) =>
                        {
                            if (!popup.IsDisposed) popup.BeginInvoke(() => popup.Close());
                        };
                        args.NewWindow = popupWeb.CoreWebView2;
                        args.Handled = true;
                    }
                }
                catch
                {
                    if (!string.IsNullOrWhiteSpace(args.Uri))
                    {
                        args.Handled = true;
                        core.Navigate(args.Uri);
                    }
                }
                finally
                {
                    deferral.Complete();
                }
            };

            core.NavigationStarting += (_, _) =>
            {
                if (_closing || IsDisposed) return;
                _progress.Visible = true;
            };

            core.NavigationCompleted += (_, e) =>
            {
                if (_closing || IsDisposed) return;
                _progress.Visible = false;
                _syncBtn.Enabled = true;
                _clearBtn.Enabled = true;

                var nowUrl = core.Source ?? "";
                // First-party GOG OAuth login succeeded -> immediately jump to www.gog.com/en/account with valid session!
                if (_store == "gog" && nowUrl.Contains("on_login_success", StringComparison.OrdinalIgnoreCase))
                {
                    _statusLabel.Text = "Login GOG confirmado! Abrindo sua biblioteca para captura automática...";
                    core.Navigate("https://www.gog.com/en/account");
                    return;
                }

                // Auto-capture JSON automatically the moment the user finishes logging into Epic, GOG or Steam!
                bool readyForAutoCapture =
                    (_store == "gog" && nowUrl.Contains("www.gog.com", StringComparison.OrdinalIgnoreCase) && nowUrl.Contains("/account", StringComparison.OrdinalIgnoreCase)) ||
                    (_store == "epic" && nowUrl.Contains("epicgames.com/account/transactions", StringComparison.OrdinalIgnoreCase) && !nowUrl.Contains("/id/login", StringComparison.OrdinalIgnoreCase)) ||
                    (_store == "steam" && nowUrl.Contains("steamcommunity.com/", StringComparison.OrdinalIgnoreCase) && nowUrl.Contains("/games", StringComparison.OrdinalIgnoreCase) && !nowUrl.Contains("/login", StringComparison.OrdinalIgnoreCase));

                if (e.IsSuccess && readyForAutoCapture && !_autoSyncTriggered && !_syncInProgress)
                {
                    _autoSyncTriggered = true;
                    _statusLabel.Text = $"Login {_store.ToUpperInvariant()} detectado! Capturando biblioteca automaticamente em instantes...";
                    _ = Task.Run(async () =>
                    {
                        await Task.Delay(_store == "epic" ? 2400 : 1500);
                        if (!_closing && !IsDisposed && !_syncInProgress)
                            BeginInvoke(async () => await SyncCurrentSessionAsync());
                    });
                    return;
                }

                _statusLabel.Text = e.IsSuccess
                    ? $"Faça login ({_store.ToUpperInvariant()}) — a biblioteca será sincronizada automaticamente (ou clique em \"✓ Sincronizar Biblioteca\")."
                    : $"Página carregada ({e.WebErrorStatus}). Se travar no login, clique em \"🧹 Limpar Sessão\".";
            };

            _webReady = true;
            _syncBtn.Enabled = true;
            _clearBtn.Enabled = true;
            core.Navigate(startUrl);
        }
        catch (Exception ex)
        {
            if (_closing || IsDisposed) return;
            _progress.Visible = false;
            _statusLabel.Text = $"Erro ao inicializar janela de login: {ex.Message}";
        }
    }

    private async Task ClearStoreCookiesAndReloadAsync()
    {
        if (!_webReady || _web.CoreWebView2 == null || _closing || IsDisposed) return;
        try
        {
            _clearBtn.Enabled = false;
            _statusLabel.Text = $"Limpando cookies antigos ({_store.ToUpperInvariant()}) e recarregando login...";
            string[] domains = _store switch
            {
                "gog" => ["https://www.gog.com", "https://auth.gog.com", "https://login.gog.com", "https://embed.gog.com"],
                "epic" => ["https://accounts.epicgames.com", "https://www.epicgames.com", "https://store.epicgames.com"],
                "steam" => ["https://steamcommunity.com", "https://store.steampowered.com"],
                "xbox" => ["https://www.xbox.com", "https://login.live.com", "https://account.microsoft.com"],
                "ea" => ["https://myaccount.ea.com", "https://signin.ea.com"],
                "prime" => ["https://gaming.amazon.com", "https://www.amazon.com"],
                _ => [_startUrl]
            };
            var cm = _web.CoreWebView2.CookieManager;
            foreach (var d in domains)
            {
                var cookies = await cm.GetCookiesAsync(d);
                foreach (var c in cookies) cm.DeleteCookie(c);
            }
            lock (_captureLock)
            {
                _capturedEpicOrders.Clear();
                _capturedGogProducts.Clear();
                _capturedXboxGames.Clear();
                _capturedXboxProductIds.Clear();
                _capturedXboxGamertag = null;
            }
            _web.CoreWebView2.Navigate(_startUrl);
        }
        catch (Exception ex)
        {
            if (!_closing && !IsDisposed) _statusLabel.Text = $"Erro ao limpar sessão: {ex.Message}";
        }
        finally
        {
            if (!_closing && !IsDisposed) _clearBtn.Enabled = true;
        }
    }

    private async void OnWebResourceResponseReceived(object? sender, CoreWebView2WebResourceResponseReceivedEventArgs args)
    {
        if (_closing || IsDisposed) return;
        try
        {
            var uri = args.Request?.Uri ?? "";
            if (args.Response == null || args.Response.StatusCode != 200) return;

            if (_store == "epic" &&
                uri.Contains("epicgames.com", StringComparison.OrdinalIgnoreCase) &&
                (uri.Contains("order", StringComparison.OrdinalIgnoreCase) ||
                 uri.Contains("transaction", StringComparison.OrdinalIgnoreCase) ||
                 uri.Contains("purchase", StringComparison.OrdinalIgnoreCase) ||
                 uri.Contains("entitlement", StringComparison.OrdinalIgnoreCase) ||
                 uri.Contains("library", StringComparison.OrdinalIgnoreCase) ||
                 uri.Contains("graphql", StringComparison.OrdinalIgnoreCase)))
            {
                using var stream = await args.Response.GetContentAsync();
                if (stream == null) return;
                using var doc = await JsonDocument.ParseAsync(stream);
                var found = new List<(string Title, string Ns, string OfferId, string Img)>();
                ExtractEpicOrdersRecursive(doc.RootElement, found, 0);
                if (found.Count > 0)
                {
                    int total;
                    lock (_captureLock)
                    {
                        _capturedEpicOrders.AddRange(found);
                        total = _capturedEpicOrders.Count;
                    }
                    LogSyncDiag($"[EPIC passive] {uri} -> +{found.Count} (total {total})");
                    if (!_closing && !IsDisposed)
                        BeginInvoke(() => _statusLabel.Text = $"Epic: {total} registro(s) capturado(s) automaticamente! Clique em \"✓ Sincronizar Biblioteca\".");
                }
            }
            else if (_store == "gog" && uri.Contains("getFilteredProducts", StringComparison.OrdinalIgnoreCase))
            {
                using var stream = await args.Response.GetContentAsync();
                if (stream == null) return;
                using var doc = await JsonDocument.ParseAsync(stream);
                if (doc.RootElement.TryGetProperty("products", out var prods) && prods.ValueKind == JsonValueKind.Array)
                {
                    lock (_captureLock)
                    {
                        foreach (var p in prods.EnumerateArray())
                        {
                            var id = p.TryGetProperty("id", out var pid) ? pid.ToString() : "";
                            var title = p.TryGetProperty("title", out var pt) ? pt.GetString() ?? "" : "";
                            var img = p.TryGetProperty("image", out var pi) ? pi.GetString() ?? "" : "";
                            if (!string.IsNullOrWhiteSpace(id) && !string.IsNullOrWhiteSpace(title))
                                _capturedGogProducts[id] = (id, title.Trim(), NormalizeGogImg(img));
                        }
                    }
                }
            }
            else if (_store == "xbox" &&
                (uri.Contains("collections.mp.microsoft.com", StringComparison.OrdinalIgnoreCase) ||
                 uri.Contains("inventory.xboxlive.com", StringComparison.OrdinalIgnoreCase) ||
                 uri.Contains("entitlement", StringComparison.OrdinalIgnoreCase) ||
                 uri.Contains("owned", StringComparison.OrdinalIgnoreCase) ||
                 uri.Contains("profile.xboxlive.com", StringComparison.OrdinalIgnoreCase)) &&
                !uri.Contains("catalog.gamepass.com", StringComparison.OrdinalIgnoreCase) &&
                !uri.Contains("sigls", StringComparison.OrdinalIgnoreCase))
            {
                var contentType = "";
                try { contentType = args.Response.Headers.GetHeader("Content-Type") ?? ""; } catch { }
                if (!contentType.Contains("json", StringComparison.OrdinalIgnoreCase) &&
                    !uri.Contains("collections", StringComparison.OrdinalIgnoreCase) &&
                    !uri.Contains("inventory", StringComparison.OrdinalIgnoreCase) &&
                    !uri.Contains("profile", StringComparison.OrdinalIgnoreCase))
                    return;

                using var stream = await args.Response.GetContentAsync();
                if (stream == null) return;
                using var doc = await JsonDocument.ParseAsync(stream);
                var foundGames = new List<(string ProductId, string Title, string Cover, string Hero)>();
                var foundIds = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
                string? foundGt = null;
                ExtractXboxResponsesRecursive(doc.RootElement, foundGames, foundIds, ref foundGt, 0);

                if (foundGames.Count > 0 || foundIds.Count > 0 || !string.IsNullOrWhiteSpace(foundGt))
                {
                    int total;
                    lock (_captureLock)
                    {
                        if (!string.IsNullOrWhiteSpace(foundGt)) _capturedXboxGamertag = foundGt;
                        foreach (var g in foundGames)
                        {
                            var k = !string.IsNullOrWhiteSpace(g.ProductId) ? g.ProductId : g.Title;
                            if (!string.IsNullOrWhiteSpace(k))
                                _capturedXboxGames[k] = g;
                            if (!string.IsNullOrWhiteSpace(g.ProductId))
                                _capturedXboxProductIds.Add(g.ProductId);
                        }
                        foreach (var pid in foundIds)
                            _capturedXboxProductIds.Add(pid);
                        total = Math.Max(_capturedXboxGames.Count, _capturedXboxProductIds.Count);
                    }
                    LogSyncDiag($"[XBOX passive] {uri} -> +{foundGames.Count} games, +{foundIds.Count} ids (total {total})");
                    if (total > 0 && !_closing && !IsDisposed)
                        BeginInvoke(() => _statusLabel.Text = $"Xbox: {total} jogo(s) detectado(s) na sua conta! Clique em \"✓ Sincronizar Biblioteca\".");
                }
            }
        }
        catch { }
    }

    private static string NormalizeGogImg(string img)
    {
        if (string.IsNullOrWhiteSpace(img)) return "";
        if (img.StartsWith("//")) img = "https:" + img;
        if (!Regex.IsMatch(img, @"\.(jpg|jpeg|png|webp)(\?|$)", RegexOptions.IgnoreCase))
            img += "_product_tile_256.jpg";
        return img;
    }

    private static void ExtractEpicOrdersRecursive(JsonElement el, List<(string Title, string Ns, string OfferId, string Img)> target, int depth)
    {
        if (depth > 8) return;
        if (el.ValueKind == JsonValueKind.Array)
        {
            foreach (var item in el.EnumerateArray())
                ExtractEpicOrdersRecursive(item, target, depth + 1);
            return;
        }
        if (el.ValueKind != JsonValueKind.Object) return;

        // Match Epic order item / entitlement / product object shapes
        bool looksLikeOrderItem =
            (el.TryGetProperty("offerId", out _) || el.TryGetProperty("namespace", out _) || el.TryGetProperty("catalogItemId", out _) || el.TryGetProperty("orderId", out _)) &&
            (el.TryGetProperty("description", out _) || el.TryGetProperty("title", out _) || el.TryGetProperty("productName", out _) || el.TryGetProperty("entitlementName", out _));

        if (looksLikeOrderItem)
        {
            var title = (el.TryGetProperty("description", out var d) ? d.GetString() : null)
                ?? (el.TryGetProperty("productName", out var pn) ? pn.GetString() : null)
                ?? (el.TryGetProperty("title", out var t) ? t.GetString() : null)
                ?? (el.TryGetProperty("entitlementName", out var en) ? en.GetString() : null);
            if (!string.IsNullOrWhiteSpace(title) && title.Length >= 2 && title.Length <= 120)
            {
                var ns = el.TryGetProperty("namespace", out var nEl) ? nEl.GetString() ?? "" : "";
                var oid = (el.TryGetProperty("offerId", out var oEl) ? oEl.GetString() : null)
                    ?? (el.TryGetProperty("catalogItemId", out var cEl) ? cEl.GetString() : null) ?? "";
                var img = (el.TryGetProperty("image", out var iEl) ? iEl.GetString() : null)
                    ?? (el.TryGetProperty("thumbnailUrl", out var thEl) ? thEl.GetString() : null) ?? "";
                target.Add((title.Trim(), ns, oid, img));
            }
        }

        foreach (var prop in el.EnumerateObject())
        {
            if (prop.Value.ValueKind is JsonValueKind.Object or JsonValueKind.Array)
                ExtractEpicOrdersRecursive(prop.Value, target, depth + 1);
        }
    }

    private static string NormalizeXboxImg(string? uri)
    {
        if (string.IsNullOrWhiteSpace(uri)) return "";
        var u = uri.Trim();
        return u.StartsWith("//") ? "https:" + u : u;
    }

    private static void ExtractXboxResponsesRecursive(
        JsonElement el,
        List<(string ProductId, string Title, string Cover, string Hero)> games,
        HashSet<string> productIds,
        ref string? gamertag,
        int depth)
    {
        if (depth > 8) return;
        if (el.ValueKind == JsonValueKind.Array)
        {
            foreach (var item in el.EnumerateArray())
                ExtractXboxResponsesRecursive(item, games, productIds, ref gamertag, depth + 1);
            return;
        }
        if (el.ValueKind != JsonValueKind.Object) return;

        // Capture Gamertag from Xbox profile/settings objects
        if (string.IsNullOrWhiteSpace(gamertag))
        {
            if (el.TryGetProperty("gamertag", out var gtEl) && gtEl.ValueKind == JsonValueKind.String)
            {
                var gt = gtEl.GetString()?.Trim();
                if (!string.IsNullOrWhiteSpace(gt) && gt.Length <= 32) gamertag = gt;
            }
            else if (el.TryGetProperty("uniqueModernGamertag", out var ugtEl) && ugtEl.ValueKind == JsonValueKind.String)
            {
                var gt = ugtEl.GetString()?.Trim();
                if (!string.IsNullOrWhiteSpace(gt) && gt.Length <= 32) gamertag = gt;
            }
        }

        // 1. DisplayCatalog Product shape: { ProductId, LocalizedProperties: [{ ProductTitle, Images: [...] }] }
        if (el.TryGetProperty("ProductId", out var pidEl) && pidEl.ValueKind == JsonValueKind.String)
        {
            var pid = pidEl.GetString()?.Trim().ToUpperInvariant() ?? "";
            if (Regex.IsMatch(pid, @"^[A-Z0-9]{12}$"))
            {
                productIds.Add(pid);
                if (el.TryGetProperty("LocalizedProperties", out var lps) && lps.ValueKind == JsonValueKind.Array && lps.GetArrayLength() > 0)
                {
                    var lp = lps[0];
                    var title = lp.TryGetProperty("ProductTitle", out var tEl) ? tEl.GetString()?.Trim() ?? "" : "";
                    string poster = "", box = "", hero = "";
                    if (lp.TryGetProperty("Images", out var imgs) && imgs.ValueKind == JsonValueKind.Array)
                    {
                        foreach (var img in imgs.EnumerateArray())
                        {
                            var purp = img.TryGetProperty("ImagePurpose", out var pe) ? pe.GetString() ?? "" : "";
                            var u = img.TryGetProperty("Uri", out var ue) ? NormalizeXboxImg(ue.GetString()) : "";
                            if (string.IsNullOrWhiteSpace(u)) continue;
                            if (purp.Equals("Poster", StringComparison.OrdinalIgnoreCase) && poster == "") poster = u;
                            else if (purp.Equals("BoxArt", StringComparison.OrdinalIgnoreCase) && box == "") box = u;
                            else if ((purp.Equals("SuperHeroArt", StringComparison.OrdinalIgnoreCase) || purp.Equals("TitledHeroArt", StringComparison.OrdinalIgnoreCase)) && hero == "") hero = u;
                        }
                    }
                    if (!string.IsNullOrWhiteSpace(title))
                        games.Add((pid, title, poster != "" ? poster : box, hero != "" ? hero : (box != "" ? box : poster)));
                    return;
                }
            }
        }

        // 2. GamePass / xCloud / Collections Product shape: { StoreId / productId / bigId, ProductTitle / title / name }
        string? altPid = null;
        foreach (var key in new[] { "productId", "StoreId", "storeId", "bigId", "BigId", "id" })
        {
            if (el.TryGetProperty(key, out var v) && v.ValueKind == JsonValueKind.String)
            {
                var cand = v.GetString()?.Trim().ToUpperInvariant() ?? "";
                if (Regex.IsMatch(cand, @"^(9|B|C)[A-Z0-9]{11}$"))
                {
                    altPid = cand;
                    productIds.Add(cand);
                    break;
                }
            }
        }

        if (altPid != null)
        {
            string? title = null;
            foreach (var tk in new[] { "ProductTitle", "productTitle", "title", "Title", "name", "Name" })
            {
                if (el.TryGetProperty(tk, out var te) && te.ValueKind == JsonValueKind.String)
                {
                    var s = te.GetString()?.Trim();
                    if (!string.IsNullOrWhiteSpace(s) && s.Length >= 2 && s.Length <= 110) { title = s; break; }
                }
            }
            if (!string.IsNullOrWhiteSpace(title))
            {
                string cover = "", hero = "";
                if (el.TryGetProperty("Image_Poster", out var ip) && ip.ValueKind == JsonValueKind.Object && ip.TryGetProperty("URL", out var ipu))
                    cover = NormalizeXboxImg(ipu.GetString());
                if (el.TryGetProperty("Image_Tile", out var it) && it.ValueKind == JsonValueKind.Object && it.TryGetProperty("URL", out var itu) && cover == "")
                    cover = NormalizeXboxImg(itu.GetString());
                if (el.TryGetProperty("Image_Hero", out var ih) && ih.ValueKind == JsonValueKind.Object && ih.TryGetProperty("URL", out var ihu))
                    hero = NormalizeXboxImg(ihu.GetString());
                games.Add((altPid, title, cover, hero));
            }
        }

        foreach (var prop in el.EnumerateObject())
        {
            if (prop.Value.ValueKind is JsonValueKind.Object or JsonValueKind.Array)
                ExtractXboxResponsesRecursive(prop.Value, games, productIds, ref gamertag, depth + 1);
        }
    }

    private static void LogSyncDiag(string line)
    {
        try
        {
            var path = Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.ApplicationData), "LumeConsole", "store-sync-debug.log");
            Directory.CreateDirectory(Path.GetDirectoryName(path)!);
            File.AppendAllText(path, $"[{DateTime.Now:HH:mm:ss}] {line}{Environment.NewLine}");
        }
        catch { }
    }

    /// <summary>
    /// 100% reliable browser-based JSON / list importer for Epic Games & GOG Galaxy
    /// whenever anti-bot / Cloudflare / embedded WebView2 gates block direct scraping.
    /// </summary>
    private void OpenBrowserJsonImportDialog()
    {
        bool isEpic = _store == "epic";
        string browserUrl = isEpic
            ? "https://accounts.epicgames.com/account/v2/payment/ajaxGetOrderHistory?count=100&sortDir=DESC&sortBy=DATE&locale=pt-BR"
            : "https://www.gog.com/account/getFilteredProducts?mediaType=1&page=1&sortBy=title";

        using var dlg = new Form
        {
            Text = isEpic ? "Importar Biblioteca Epic Games (via Navegador)" : "Importar Biblioteca GOG Galaxy (via Navegador)",
            Size = new Size(680, 500),
            StartPosition = FormStartPosition.CenterParent,
            BackColor = Color.FromArgb(16, 19, 30),
            ForeColor = Color.White,
            MinimizeBox = false,
            MaximizeBox = false,
            Icon = Icon
        };

        var info = new Label
        {
            Dock = DockStyle.Top,
            Height = 86,
            Padding = new Padding(16, 12, 16, 8),
            ForeColor = Color.FromArgb(203, 213, 225),
            Font = new Font("Segoe UI", 9.5f),
            Text = isEpic
                ? "1) Clique em '🌐 Abrir JSON no Navegador' (use seu Chrome/Edge já logado na Epic).\n2) Pressione Ctrl+A e Ctrl+C no texto JSON que aparecer (ou cole uma lista de jogos, 1 por linha).\n3) Cole abaixo e clique em '✓ Importar Biblioteca' — o LUME importa todos os jogos na hora!"
                : "1) Clique em '🌐 Abrir JSON no Navegador' (use seu Chrome/Edge já logado na GOG).\n2) Pressione Ctrl+A e Ctrl+C no texto JSON que aparecer (ou cole uma lista de jogos, 1 por linha).\n3) Cole abaixo e clique em '✓ Importar Biblioteca' — o LUME importa todos com capas!"
        };

        var txt = new TextBox
        {
            Dock = DockStyle.Fill,
            Multiline = true,
            ScrollBars = ScrollBars.Vertical,
            BackColor = Color.FromArgb(10, 12, 20),
            ForeColor = Color.FromArgb(226, 232, 240),
            Font = new Font("Consolas", 9.5f),
            BorderStyle = BorderStyle.FixedSingle,
            MaxLength = 0
        };

        var txtPad = new Panel { Dock = DockStyle.Fill, Padding = new Padding(16, 4, 16, 10) };
        txtPad.Controls.Add(txt);

        var footer = new Panel { Dock = DockStyle.Bottom, Height = 56, Padding = new Padding(16, 10, 16, 10), BackColor = Color.FromArgb(22, 26, 40) };

        var openBrowserBtn = new Button
        {
            Text = "🌐 Abrir JSON no Navegador",
            Dock = DockStyle.Left,
            Width = 220,
            FlatStyle = FlatStyle.Flat,
            BackColor = Color.FromArgb(56, 189, 248),
            ForeColor = Color.FromArgb(8, 12, 20),
            Font = new Font("Segoe UI", 9.5f, FontStyle.Bold),
            Cursor = Cursors.Hand
        };
        openBrowserBtn.FlatAppearance.BorderSize = 0;
        openBrowserBtn.Click += (_, _) =>
        {
            try { System.Diagnostics.Process.Start(new System.Diagnostics.ProcessStartInfo { FileName = browserUrl, UseShellExecute = true }); }
            catch { }
        };

        var importNowBtn = new Button
        {
            Text = "✓ Importar Biblioteca",
            Dock = DockStyle.Right,
            Width = 190,
            FlatStyle = FlatStyle.Flat,
            BackColor = Color.FromArgb(16, 185, 129),
            ForeColor = Color.FromArgb(8, 12, 20),
            Font = new Font("Segoe UI", 9.5f, FontStyle.Bold),
            Cursor = Cursors.Hand
        };
        importNowBtn.FlatAppearance.BorderSize = 0;
        importNowBtn.Click += (_, _) =>
        {
            var raw = (txt.Text ?? "").Trim();
            if (string.IsNullOrWhiteSpace(raw))
            {
                MessageBox.Show(dlg, "Cole o JSON retornado pelo navegador ou uma lista de jogos (1 por linha).", "LUME CONSOLE");
                return;
            }

            int imported = ImportPastedLibrary(raw, isEpic);
            if (imported <= 0)
            {
                MessageBox.Show(dlg, "Não foi possível reconhecer jogos nesse texto. Confirme que você estava logado no navegador ao abrir a página JSON.", "LUME CONSOLE");
                return;
            }

            dlg.DialogResult = DialogResult.OK;
            dlg.Close();
        };

        footer.Controls.Add(openBrowserBtn);
        footer.Controls.Add(importNowBtn);
        dlg.Controls.Add(txtPad);
        dlg.Controls.Add(info);
        dlg.Controls.Add(footer);

        if (dlg.ShowDialog(this) == DialogResult.OK && Synced)
            Close();
    }

    private int ImportPastedLibrary(string raw, bool isEpic)
    {
        var owned = new List<OwnedGameRecord>();
        var seen = new HashSet<string>(StringComparer.OrdinalIgnoreCase);

        try
        {
            using var doc = JsonDocument.Parse(raw);
            if (isEpic)
            {
                var found = new List<(string Title, string Ns, string OfferId, string Img)>();
                ExtractEpicOrdersRecursive(doc.RootElement, found, 0);
                foreach (var it in found)
                {
                    if (Regex.IsMatch(it.Title, @"v-bucks|moedas|bundle currency|gift card|cartão presente|assinatura|clube fortnite|fortnite crew", RegexOptions.IgnoreCase))
                        continue;
                    if (!seen.Add(it.Title)) continue;
                    var slug = Regex.Replace(it.Title, @"[^a-zA-Z0-9_-]", "-").ToLowerInvariant();
                    if (slug.Length > 48) slug = slug[..48];
                    owned.Add(new OwnedGameRecord
                    {
                        Id = $"epic-order:{(string.IsNullOrWhiteSpace(it.OfferId) ? slug : it.OfferId)}",
                        Name = it.Title,
                        Platform = "epic",
                        PlatformLabel = "Epic Games",
                        AppId = string.IsNullOrWhiteSpace(it.OfferId) ? slug : it.OfferId,
                        InstallUri = !string.IsNullOrWhiteSpace(it.Ns)
                            ? $"com.epicgames.launcher://store/p/{Uri.EscapeDataString(slug)}"
                            : "com.epicgames.launcher://",
                        CoverUrl = string.IsNullOrWhiteSpace(it.Img) ? null : it.Img,
                        HeroUrl = string.IsNullOrWhiteSpace(it.Img) ? null : it.Img
                    });
                }
            }
            else
            {
                if (doc.RootElement.TryGetProperty("products", out var prods) && prods.ValueKind == JsonValueKind.Array)
                {
                    foreach (var p in prods.EnumerateArray())
                    {
                        var id = p.TryGetProperty("id", out var pid) ? pid.ToString() : "";
                        var title = p.TryGetProperty("title", out var pt) ? pt.GetString()?.Trim() : null;
                        var img = p.TryGetProperty("image", out var pi) ? pi.GetString() ?? "" : "";
                        if (string.IsNullOrWhiteSpace(title) || !seen.Add(title)) continue;
                        var normImg = NormalizeGogImg(img);
                        owned.Add(new OwnedGameRecord
                        {
                            Id = $"gog:{(string.IsNullOrWhiteSpace(id) ? title : id)}",
                            Name = title,
                            Platform = "gog",
                            PlatformLabel = "GOG Galaxy",
                            AppId = id,
                            InstallUri = string.IsNullOrWhiteSpace(id) ? "goggalaxy://" : $"goggalaxy://openGameView/{id}",
                            CoverUrl = string.IsNullOrWhiteSpace(normImg) ? null : normImg,
                            HeroUrl = string.IsNullOrWhiteSpace(normImg) ? null : normImg
                        });
                    }
                }
            }
        }
        catch
        {
            // Plain text fallback: 1 game title per line
            foreach (var line in raw.Split(['\r', '\n'], StringSplitOptions.RemoveEmptyEntries))
            {
                var clean = line.Trim().Trim('-', '*', '•', '"', ',');
                if (clean.Length < 2 || clean.Length > 100 || !seen.Add(clean)) continue;
                var slug = Regex.Replace(clean, @"[^a-zA-Z0-9_-]", "-").ToLowerInvariant();
                if (slug.Length > 48) slug = slug[..48];
                owned.Add(new OwnedGameRecord
                {
                    Id = isEpic ? $"epic-order:{slug}" : $"gog:{slug}",
                    Name = clean,
                    Platform = isEpic ? "epic" : "gog",
                    PlatformLabel = isEpic ? "Epic Games" : "GOG Galaxy",
                    AppId = slug,
                    InstallUri = isEpic ? $"com.epicgames.launcher://store/p/{Uri.EscapeDataString(slug)}" : "goggalaxy://"
                });
            }
        }

        if (owned.Count == 0) return 0;

        if (isEpic)
        {
            var (_, msg, count) = _accounts.SyncEpicLocalCatalog(null, owned);
            Synced = true;
            SyncMessage = msg;
            return count;
        }
        else
        {
            _accounts.SaveAccountSync("gog", "Conta GOG", null, owned);
            Synced = true;
            SyncMessage = $"GOG importada com sucesso ({owned.Count} jogos)!";
            return owned.Count;
        }
    }

    /// <summary>
    /// Executes an async JS body inside the authenticated page and properly awaits its resolved value
    /// via window.chrome.webview.postMessage (fixing WebView2's ExecuteScriptAsync Promise limitation).
    /// </summary>
    private async Task<JsonDocument?> RunAsyncScriptAsync(string asyncJsBody, int timeoutMs = 25000)
    {
        if (!_webReady || _web.CoreWebView2 == null || _closing || IsDisposed) return null;

        var id = Guid.NewGuid().ToString("N");
        var tcs = new TaskCompletionSource<string>(TaskCreationOptions.RunContinuationsAsynchronously);
        _pendingScripts[id] = tcs;

        var wrapped = $@"
        (async () => {{
          try {{
            const __data = await (async () => {{
              {asyncJsBody}
            }})();
            window.chrome.webview.postMessage(JSON.stringify({{ __lumeSyncId: '{id}', ok: true, data: __data }}));
          }} catch (e) {{
            window.chrome.webview.postMessage(JSON.stringify({{ __lumeSyncId: '{id}', ok: false, error: String(e) }}));
          }}
        }})();";

        await _web.CoreWebView2.ExecuteScriptAsync(wrapped);

        var done = await Task.WhenAny(tcs.Task, Task.Delay(timeoutMs));
        if (done != tcs.Task)
        {
            _pendingScripts.Remove(id);
            return null;
        }

        try
        {
            return JsonDocument.Parse(await tcs.Task);
        }
        catch
        {
            return null;
        }
    }

    private async Task SyncCurrentSessionAsync()
    {
        if (!_webReady || _web.CoreWebView2 == null || _closing || IsDisposed || _syncInProgress) return;
        _syncInProgress = true;
        _syncBtn.Enabled = false;
        _progress.Visible = true;
        _statusLabel.Text = "Sincronizando conta e biblioteca completa (instalados e não instalados)...";

        try
        {
            switch (_store)
            {
                case "steam":
                    await SyncSteamSessionAsync();
                    break;
                case "gog":
                    await SyncGogSessionAsync();
                    break;
                case "epic":
                    await SyncEpicSessionAsync();
                    break;
                case "xbox":
                    await SyncXboxSessionAsync();
                    break;
                case "ea":
                    await SyncEaSessionAsync();
                    break;
                case "prime":
                    await SyncPrimeSessionAsync();
                    break;
            }
        }
        catch (Exception ex)
        {
            if (!_closing && !IsDisposed)
                _statusLabel.Text = $"Erro na sincronização: {ex.Message}";
        }
        finally
        {
            _syncInProgress = false;
            if (!_closing && !IsDisposed)
            {
                _progress.Visible = false;
                _syncBtn.Enabled = true;
            }
        }
    }

    // ─────────────────────────── STEAM FULL SYNC (ALL 400+ OWNED GAMES — 5 LAYERS) ───────────────────────────
    private async Task SyncSteamSessionAsync()
    {
        var curUrl = _web.CoreWebView2.Source ?? "";
        if (curUrl.Contains("/login", StringComparison.OrdinalIgnoreCase))
        {
            _statusLabel.Text = "Conclua o login na Steam acima primeiro — depois clique em ✓ Sincronizar Biblioteca.";
            return;
        }

        if (!curUrl.Contains("steamcommunity.com/", StringComparison.OrdinalIgnoreCase) ||
            !curUrl.Contains("/games", StringComparison.OrdinalIgnoreCase))
        {
            _statusLabel.Text = "Abrindo sua lista completa de jogos na Steam...";
            await NavigateAndWaitAsync("https://steamcommunity.com/my/games/?tab=all", 12000);
            await Task.Delay(1400);
        }
        if (_closing || IsDisposed) return;

        using var doc = await RunAsyncScriptAsync(@"
          const parseGamesFromDoc = (rootDoc, htmlText) => {
            let list = [];
            const cfgEl = rootDoc.querySelector('#gameslist_config');
            if (cfgEl) {
              const rawAttr = cfgEl.getAttribute('data-profile-gameslist');
              if (rawAttr) {
                try {
                  const parsed = JSON.parse(rawAttr.replace(/[\r\n\t]+/g, ' '));
                  const arr = Array.isArray(parsed.rgGames) ? parsed.rgGames : (Array.isArray(parsed.games) ? parsed.games : []);
                  list = arr.map(g => ({
                    appId: String(g.appid || g.app_id || ''),
                    name: String(g.name || ''),
                    playtime: Number(g.playtime_forever || 0)
                  })).filter(g => g.appId && g.name);
                } catch {}
              }
            }
            if (!list.length && htmlText) {
              const m = htmlText.match(/data-profile-gameslist=""([^""]+)""/);
              if (m) {
                try {
                  const ta = document.createElement('textarea');
                  ta.innerHTML = m[1];
                  const parsed = JSON.parse(ta.value.replace(/[\r\n\t]+/g, ' '));
                  const arr = Array.isArray(parsed.rgGames) ? parsed.rgGames : (Array.isArray(parsed.games) ? parsed.games : []);
                  list = arr.map(g => ({
                    appId: String(g.appid || g.app_id || ''),
                    name: String(g.name || ''),
                    playtime: Number(g.playtime_forever || 0)
                  })).filter(g => g.appId && g.name);
                } catch {}
              }
            }
            return list;
          };

          const parseGamesFromXml = (xmlText) => {
            const out = [];
            try {
              const xdoc = new DOMParser().parseFromString(xmlText, 'text/xml');
              xdoc.querySelectorAll('games > game').forEach(node => {
                const appId = node.querySelector('appID')?.textContent?.trim() || '';
                const name = node.querySelector('name')?.textContent?.trim() || '';
                const hrs = parseFloat((node.querySelector('hoursOnRecord')?.textContent || '0').replace(',', '')) || 0;
                if (appId && name) out.push({ appId, name, playtime: Math.round(hrs * 60) });
              });
            } catch {}
            return out;
          };

          const nameEl = document.querySelector('#account_pulldown, .persona_name, .profile_small_header_name a');
          const name = nameEl ? nameEl.textContent.trim() : '';
          let steamId = (typeof g_steamID === 'string' && g_steamID) ? g_steamID : '';
          if (!steamId) {
            const m = document.documentElement.innerHTML.match(/""steamid""\s*:\s*""(7656\d{13})""/i)
                   || document.documentElement.innerHTML.match(/profiles\/(7656\d{13})/);
            if (m) steamId = m[1];
          }

          let sourceLayer = 'none';
          // Layer 1: #gameslist_config in current DOM
          let games = parseGamesFromDoc(document, document.documentElement.innerHTML);
          if (games.length) sourceLayer = 'gameslist_config';

          // Layer 2: window.rgGames
          if (!games.length && Array.isArray(window.rgGames) && window.rgGames.length) {
            games = window.rgGames.map(g => ({
              appId: String(g.appid),
              name: String(g.name || ''),
              playtime: Math.round(Number(g.hours_forever || 0) * 60)
            })).filter(g => g.appId && g.name);
            if (games.length) sourceLayer = 'window.rgGames';
          }

          // Layer 3: Authenticated /my/games/?tab=all&xml=1 (works even on Private profiles!)
          if (!games.length) {
            try {
              const rx = await fetch('https://steamcommunity.com/my/games/?tab=all&xml=1', { credentials: 'include' });
              if (rx.ok) {
                const xml = await rx.text();
                const parsedXml = parseGamesFromXml(xml);
                if (parsedXml.length) { games = parsedXml; sourceLayer = 'auth-xml'; }
              }
            } catch {}
          }

          // Layer 4: Authenticated fetch of /my/games/?tab=all HTML
          if (!games.length) {
            try {
              const r = await fetch('https://steamcommunity.com/my/games/?tab=all', { credentials: 'include' });
              if (r.ok) {
                const html = await r.text();
                const fetchedDoc = new DOMParser().parseFromString(html, 'text/html');
                const parsed = parseGamesFromDoc(fetchedDoc, html);
                if (parsed.length) { games = parsed; sourceLayer = 'fetch-html'; }
              }
            } catch {}
          }

          // Layer 5: Rendered React DOM links on /games/?tab=all
          if (!games.length) {
            const seenDom = new Set();
            document.querySelectorAll('a[href*=""/app/""]').forEach(a => {
              const m = (a.getAttribute('href') || '').match(/\/app\/(\d{2,8})/);
              const title = (a.textContent || '').trim();
              if (m && title.length >= 2 && title.length <= 100 && !seenDom.has(m[1])) {
                seenDom.add(m[1]);
                games.push({ appId: m[1], name: title, playtime: 0 });
              }
            });
            if (games.length) sourceLayer = 'dom-links';
          }

          return { name, steamId, games, sourceLayer, url: location.href };
        ", 28000);

        string? name = null, steamId = null, sourceLayer = "none";
        var ownedMap = new Dictionary<string, OwnedGameRecord>(StringComparer.OrdinalIgnoreCase);

        if (doc != null && doc.RootElement.TryGetProperty("data", out var data) && data.ValueKind == JsonValueKind.Object)
        {
            if (data.TryGetProperty("name", out var n)) name = n.GetString();
            if (data.TryGetProperty("steamId", out var s)) steamId = s.GetString();
            if (data.TryGetProperty("sourceLayer", out var sl)) sourceLayer = sl.GetString() ?? "none";
            if (data.TryGetProperty("games", out var arr) && arr.ValueKind == JsonValueKind.Array)
            {
                foreach (var g in arr.EnumerateArray())
                {
                    var appId = g.TryGetProperty("appId", out var a) ? a.GetString() : null;
                    var gName = g.TryGetProperty("name", out var gn) ? gn.GetString() : null;
                    int mins = g.TryGetProperty("playtime", out var pt) && pt.TryGetInt32(out var m) ? m : 0;
                    if (string.IsNullOrWhiteSpace(appId) || string.IsNullOrWhiteSpace(gName)) continue;
                    ownedMap[appId] = StoreAccountsService.BuildSteamOwnedRecord(appId, gName, mins);
                }
            }
        }

        LogSyncDiag($"[STEAM] layer={sourceLayer} count={ownedMap.Count} steamId={steamId}");

        // Layer 6: If Steam Community returned fewer than 60 games, query store.steampowered.com/dynamicstore/userdata/
        // which returns rgOwnedApps (the complete list of ALL 400+ owned AppIDs on the logged-in Steam account!).
        if (ownedMap.Count < 60 && !_closing && !IsDisposed)
        {
            _statusLabel.Text = "Buscando catálogo completo da sua conta na Steam Store (dynamicstore)...";
            await NavigateAndWaitAsync("https://store.steampowered.com/dynamicstore/userdata/", 12000);
            if (!_closing && !IsDisposed)
            {
                using var dynDoc = await RunAsyncScriptAsync(@"
                  try {
                    const txt = document.body?.innerText || '';
                    const j = JSON.parse(txt);
                    return { owned: Array.isArray(j.rgOwnedApps) ? j.rgOwnedApps.map(String) : [] };
                  } catch {
                    try {
                      const r = await fetch('https://store.steampowered.com/dynamicstore/userdata/', { credentials: 'include' });
                      const j = await r.json();
                      return { owned: Array.isArray(j.rgOwnedApps) ? j.rgOwnedApps.map(String) : [] };
                    } catch { return { owned: [] }; }
                  }
                ", 15000);

                var dynIds = new List<string>();
                if (dynDoc != null && dynDoc.RootElement.TryGetProperty("data", out var dd) &&
                    dd.TryGetProperty("owned", out var oArr) && oArr.ValueKind == JsonValueKind.Array)
                {
                    foreach (var el in oArr.EnumerateArray())
                    {
                        var id = el.GetString();
                        if (!string.IsNullOrWhiteSpace(id) && !ownedMap.ContainsKey(id))
                            dynIds.Add(id);
                    }
                }

                LogSyncDiag($"[STEAM dynamicstore] rgOwnedApps extra={dynIds.Count}");
                if (dynIds.Count > 0)
                {
                    var resolved = await _accounts.ResolveSteamAppIdsAsync(dynIds, (cur, tot) =>
                    {
                        if (!_closing && !IsDisposed)
                            BeginInvoke(() => _statusLabel.Text = $"Catalogando biblioteca Steam ({cur}/{tot} jogos)...");
                    });

                    foreach (var id in dynIds)
                    {
                        if (resolved.TryGetValue(id, out var meta) && meta.IsGame)
                            ownedMap[id] = StoreAccountsService.BuildSteamOwnedRecord(id, meta.Name, 0);
                    }
                }
            }
        }

        if (ownedMap.Count > 0)
        {
            var finalList = ownedMap.Values.OrderBy(x => x.Name, StringComparer.OrdinalIgnoreCase).ToList();
            _accounts.SaveAccountSync("steam", name ?? "Conta Steam", steamId, finalList);
            Synced = true;
            SyncMessage = $"Steam sincronizada como {name ?? "Conta Steam"} ({finalList.Count} jogos na conta)!";
            _statusLabel.Text = SyncMessage;
            Close();
            return;
        }

        var (ok, msg, _) = await _accounts.SyncSteamOwnedAsync(steamId, name);
        Synced = ok;
        SyncMessage = msg;
        _statusLabel.Text = msg;
        if (ok) Close();
    }

    // ─────────────────────────── GOG FULL SYNC (MULTI-STRATEGY + PASSIVE CAPTURE + API FALLBACK) ───────────────────────────
    private async Task SyncGogSessionAsync()
    {
        var curUrl = _web.CoreWebView2.Source ?? "";
        if (curUrl.Contains("auth.gog.com", StringComparison.OrdinalIgnoreCase) ||
            curUrl.Contains("login.gog.com", StringComparison.OrdinalIgnoreCase))
        {
            _statusLabel.Text = "Conclua o login na tela da GOG primeiro — quando abrir sua conta, clique em ✓ Sincronizar Biblioteca.";
            return;
        }

        if (!curUrl.Contains("www.gog.com", StringComparison.OrdinalIgnoreCase) &&
            !curUrl.Contains("embed.gog.com", StringComparison.OrdinalIgnoreCase))
        {
            _statusLabel.Text = "Abrindo sua biblioteca GOG...";
            await NavigateAndWaitAsync("https://www.gog.com/en/account", 12000);
            await Task.Delay(1400);
        }
        if (_closing || IsDisposed) return;

        curUrl = _web.CoreWebView2.Source ?? "";
        if (curUrl.Contains("auth.gog.com", StringComparison.OrdinalIgnoreCase) ||
            curUrl.Contains("login.gog.com", StringComparison.OrdinalIgnoreCase))
        {
            _statusLabel.Text = "A GOG solicitou login. Faça login acima (ou clique em 🧹 Limpar Sessão se travar) e tente novamente.";
            return;
        }

        using var doc = await RunAsyncScriptAsync(@"
          const hdrs = { 'X-Requested-With': 'XMLHttpRequest', 'Accept': 'application/json' };
          let username = '';
          let loggedIn = false;
          let diag = '';
          try {
            const u = await fetch('/userData.json', { credentials: 'include', headers: hdrs });
            if (u.ok) {
              const uj = await u.json();
              loggedIn = !!uj.isLoggedIn;
              username = uj.username || uj.email || 'Conta GOG';
            }
          } catch {}

          const products = [];
          const seen = new Set();
          const addProd = (id, title, img) => {
            const k = String(id || title || '').trim();
            if (!k || !title || seen.has(k.toLowerCase())) return;
            seen.add(k.toLowerCase());
            let cleanImg = String(img || '');
            if (cleanImg.startsWith('//')) cleanImg = 'https:' + cleanImg;
            if (cleanImg && !/\.(jpg|jpeg|png|webp)(\?|$)/i.test(cleanImg)) cleanImg = cleanImg + '_product_tile_256.jpg';
            products.push({ id: String(id || k), title: String(title).trim(), image: cleanImg });
          };

          // 1. Official GOG account products JSON API (same-origin, paginated up to 40 pages)
          for (let page = 1; page <= 40; page++) {
            try {
              const r = await fetch(`/account/getFilteredProducts?mediaType=1&page=${page}&sortBy=title`, { credentials: 'include', headers: hdrs });
              diag = `getFilteredProducts HTTP ${r.status}`;
              if (!r.ok) break;
              const j = await r.json();
              if (Array.isArray(j.products)) {
                loggedIn = true;
                for (const p of j.products) addProd(p.id, p.title, p.image);
              }
              if (!j.totalPages || page >= j.totalPages || !j.products || !j.products.length) break;
            } catch (e) { diag = String(e); break; }
          }

          // 2. Fallback: /user/data/games (owned IDs) -> batch fetch metadata from api.gog.com/products
          if (!products.length) {
            try {
              const r = await fetch('/user/data/games', { credentials: 'include', headers: hdrs });
              if (r.ok) {
                const j = await r.json();
                const ids = Array.isArray(j.owned) ? j.owned : [];
                if (ids.length) {
                  loggedIn = true;
                  for (let i = 0; i < ids.length; i += 40) {
                    const chunk = ids.slice(i, i + 40).join(',');
                    try {
                      const pr = await fetch(`https://api.gog.com/products?ids=${chunk}`);
                      if (pr.ok) {
                        const arr = await pr.json();
                        if (Array.isArray(arr)) {
                          for (const p of arr) {
                            const img = p.images?.logo2x || p.images?.logo || p.images?.background || '';
                            addProd(p.id, p.title, img);
                          }
                        }
                      }
                    } catch {}
                  }
                }
              }
            } catch {}
          }

          // 3. Fallback: read window.gogData or rendered DOM rows on gog.com/account
          if (!products.length && window.gogData && Array.isArray(window.gogData.products)) {
            loggedIn = true;
            for (const p of window.gogData.products) addProd(p.id, p.title, p.image);
          }
          if (!products.length) {
            document.querySelectorAll('.product-row, [class*=""product-row""], [gog-product]').forEach(row => {
              const t = row.querySelector('.product-title__text, .product-row__title, [class*=""title""]')?.textContent?.trim();
              const img = row.querySelector('img')?.src || '';
              if (t && t.length >= 2) {
                loggedIn = true;
                addProd(row.getAttribute('gog-product') || t, t, img);
              }
            });
          }

          return { loggedIn, username: username || 'Conta GOG', products, diag, url: location.href };
        ", 45000);

        bool loggedIn = false;
        string username = "Conta GOG";
        string diag = "";
        var owned = new List<OwnedGameRecord>();
        var seenIds = new HashSet<string>(StringComparer.OrdinalIgnoreCase);

        if (doc != null && doc.RootElement.TryGetProperty("data", out var data) && data.ValueKind == JsonValueKind.Object)
        {
            loggedIn = data.TryGetProperty("loggedIn", out var li) && li.GetBoolean();
            username = data.TryGetProperty("username", out var un) ? un.GetString() ?? "Conta GOG" : "Conta GOG";
            diag = data.TryGetProperty("diag", out var dg) ? dg.GetString() ?? "" : "";

            if (data.TryGetProperty("products", out var prods) && prods.ValueKind == JsonValueKind.Array)
            {
                foreach (var p in prods.EnumerateArray())
                {
                    var id = p.TryGetProperty("id", out var pid) ? pid.GetString() : null;
                    var title = p.TryGetProperty("title", out var pt) ? pt.GetString() : null;
                    var img = p.TryGetProperty("image", out var pi) ? pi.GetString() : null;
                    if (string.IsNullOrWhiteSpace(id) || string.IsNullOrWhiteSpace(title) || !seenIds.Add(id)) continue;

                    owned.Add(new OwnedGameRecord
                    {
                        Id = $"gog:{id}",
                        Name = title,
                        Platform = "gog",
                        PlatformLabel = "GOG Galaxy",
                        AppId = id,
                        InstallUri = $"goggalaxy://openGameView/{id}",
                        CoverUrl = string.IsNullOrWhiteSpace(img) ? null : img,
                        HeroUrl = string.IsNullOrWhiteSpace(img) ? null : img
                    });
                }
            }
        }

        // Merge any products captured passively from GOG's own XHR traffic
        lock (_captureLock)
        {
            foreach (var p in _capturedGogProducts.Values)
            {
                if (!seenIds.Add(p.Id)) continue;
                loggedIn = true;
                owned.Add(new OwnedGameRecord
                {
                    Id = $"gog:{p.Id}",
                    Name = p.Title,
                    Platform = "gog",
                    PlatformLabel = "GOG Galaxy",
                    AppId = p.Id,
                    InstallUri = $"goggalaxy://openGameView/{p.Id}",
                    CoverUrl = string.IsNullOrWhiteSpace(p.Img) ? null : p.Img,
                    HeroUrl = string.IsNullOrWhiteSpace(p.Img) ? null : p.Img
                });
            }
        }

        if (!loggedIn && owned.Count == 0)
        {
            _statusLabel.Text = $"Sessão GOG não detectada ({diag}). Faça login (ou clique em 🧹 Limpar Sessão) e abra 'Games' antes de sincronizar.";
            return;
        }

        _accounts.SaveAccountSync("gog", username, null, owned);
        Synced = true;
        SyncMessage = $"GOG conectada como {username} ({owned.Count} jogos na conta)!";
        _statusLabel.Text = SyncMessage;
        Close();
    }

    // ─────────────────────────── EPIC GAMES FULL SYNC (accounts.epicgames.com SAME-ORIGIN + PASSIVE CAPTURE) ───────────────────────────
    private async Task SyncEpicSessionAsync()
    {
        var curUrl = _web.CoreWebView2.Source ?? "";
        if (curUrl.Contains("/id/login", StringComparison.OrdinalIgnoreCase) ||
            curUrl.Contains("/id/register", StringComparison.OrdinalIgnoreCase))
        {
            _statusLabel.Text = "Conclua o login na Epic Games primeiro — quando abrir 'Transações / Histórico de Compras', clique em ✓ Sincronizar.";
            return;
        }

        // Epic moved its Account Portal & ajaxGetOrderHistory API to accounts.epicgames.com!
        if (!curUrl.Contains("accounts.epicgames.com/account/transactions", StringComparison.OrdinalIgnoreCase))
        {
            _statusLabel.Text = "Abrindo histórico de compras da sua conta Epic Games (accounts.epicgames.com)...";
            await NavigateAndWaitAsync("https://accounts.epicgames.com/account/transactions/purchases?lang=pt-BR", 14000);
            await Task.Delay(2000);
        }
        if (_closing || IsDisposed) return;

        curUrl = _web.CoreWebView2.Source ?? "";
        if (curUrl.Contains("/id/login", StringComparison.OrdinalIgnoreCase))
        {
            _statusLabel.Text = "A Epic pediu login novamente. Conclua o login acima e clique em ✓ Sincronizar Biblioteca.";
            return;
        }

        _statusLabel.Text = "Lendo todas as páginas de compras e jogos grátis da Epic Games...";

        using var doc = await RunAsyncScriptAsync(@"
          const origin = location.origin; // https://accounts.epicgames.com (same-origin, zero CORS block!)
          const getCookie = (k) => {
            const m = document.cookie.match(new RegExp('(?:^|;\\s*)' + k + '=([^;]+)'));
            return m ? decodeURIComponent(m[1]) : '';
          };
          const xsrf = getCookie('XSRF-TOKEN') || getCookie('xsrf-token') || '';
          const reqHdrs = {
            'accept': 'application/json',
            'x-requested-with': 'XMLHttpRequest',
            ...(xsrf ? { 'x-xsrf-token': xsrf } : {})
          };

          let name = '';
          try {
            const acc = await fetch(`${origin}/account/v2/api/ajaxGetAccount`, {
              credentials: 'include',
              headers: reqHdrs
            });
            if (acc.ok) {
              const aj = await acc.json();
              name = aj.displayName || aj.name || '';
            }
          } catch {}
          if (!name) {
            const el = document.querySelector('[data-testid=""display-name""], .user-name, #user span, .user-label, [class*=""UserMenu""]');
            if (el) name = el.textContent.trim();
          }

          const orders = [];
          const seen = new Set();
          const pushTitle = (title, ns, offerId, img) => {
            const clean = String(title || '').trim();
            if (!clean || clean.length < 2) return;
            if (/v-bucks|moedas|bundle currency|gift card|cartão presente|assinatura|clube fortnite|fortnite crew/i.test(clean)) return;
            if (seen.has(clean.toLowerCase())) return;
            seen.add(clean.toLowerCase());
            orders.push({ title: clean, ns: String(ns || ''), offerId: String(offerId || ''), img: String(img || '') });
          };

          const extractOrdersFromJson = (j) => {
            const arr = Array.isArray(j?.orders) ? j.orders
                      : (Array.isArray(j?.data?.orders) ? j.data.orders : []);
            for (const o of arr) {
              if (Array.isArray(o.items) && o.items.length) {
                for (const item of o.items) {
                  pushTitle(item.description || item.title || item.productName, item.namespace, item.offerId, item.image || item.thumbnailUrl);
                }
              } else if (o.description || o.title) {
                pushTitle(o.description || o.title, o.namespace, o.offerId, '');
              }
            }
            return { count: arr.length, next: j?.nextPageToken || j?.data?.nextPageToken || '' };
          };

          const paginateEndpoint = async (baseUrl) => {
            let token = '';
            let pages = 0;
            let lastStatus = '';
            for (let i = 0; i < 80; i++) {
              const url = token ? `${baseUrl}&nextPageToken=${encodeURIComponent(token)}` : baseUrl;
              const r = await fetch(url, {
                method: 'GET',
                credentials: 'include',
                headers: reqHdrs
              });
              lastStatus = `HTTP ${r.status}`;
              if (!r.ok) break;
              const j = await r.json();
              const res = extractOrdersFromJson(j);
              pages++;
              if (!res.count || !res.next || res.next === token) break;
              token = res.next;
            }
            return `${lastStatus} (${pages}p, ${orders.length} jogos)`;
          };

          // 1. Primary: same-origin accounts.epicgames.com ajaxGetOrderHistory with XSRF token + count=25
          let statusInfo = '';
          try {
            statusInfo = await paginateEndpoint(`${origin}/account/v2/payment/ajaxGetOrderHistory?count=25&sortDir=DESC&sortBy=DATE&locale=en-US`);
          } catch (e) { statusInfo = String(e); }

          // 2. Retry with count=10 + pt-BR locale if primary returned 0
          if (!orders.length) {
            try {
              statusInfo += ' | pt-BR: ' + await paginateEndpoint(`${origin}/account/v2/payment/ajaxGetOrderHistory?count=10&sortDir=DESC&sortBy=DATE&locale=pt-BR`);
            } catch (e) { statusInfo += ' | ' + String(e); }
          }

          // 3. Fallback: auto-click 'Mostrar mais / Show More' on rendered Epic transactions table & scrape every row
          if (!orders.length) {
            for (let k = 0; k < 12; k++) {
              const moreBtn = Array.from(document.querySelectorAll('button')).find(b =>
                /mostrar mais|show more|carregar mais|load more/i.test(b.textContent || '') && !b.disabled
              );
              if (!moreBtn) break;
              moreBtn.click();
              await new Promise(r => setTimeout(r, 700));
            }
            document.querySelectorAll('table tbody tr, [role=""row""], [class*=""transaction""], [data-testid*=""order""]').forEach(row => {
              const cells = row.querySelectorAll('td, [role=""cell""], [class*=""description""], [class*=""title""], a, span');
              for (const c of cells) {
                const t = (c.textContent || '').trim();
                if (t.length >= 3 && t.length <= 85
                    && !/^\d{1,2}[\/.-]\d{1,2}[\/.-]\d{2,4}$/.test(t)
                    && !/^(R\$|US\$|\$|€|£)?\s*[\d.,]+$/.test(t)
                    && !/^(grátis|free|comprado|purchased|concluído|completed|ver recibo|recibo|data|descrição|preço|status|total)$/i.test(t)) {
                  pushTitle(t, '', '', '');
                  break;
                }
              }
            });
          }

          return { name, orders, statusInfo, url: location.href };
        ", 60000);

        string? name = null;
        string statusInfo = "";
        var extraOrders = new List<OwnedGameRecord>();
        var seenEpic = new HashSet<string>(StringComparer.OrdinalIgnoreCase);

        void AddEpicOrder(string? title, string? ns, string? offerId, string? img)
        {
            if (string.IsNullOrWhiteSpace(title)) return;
            var clean = title.Trim();
            if (Regex.IsMatch(clean, @"v-bucks|moedas|bundle currency|gift card|cartão presente|assinatura|clube fortnite|fortnite crew", RegexOptions.IgnoreCase))
                return;
            if (!seenEpic.Add(clean)) return;

            var slug = Regex.Replace(clean, @"[^a-zA-Z0-9_-]", "-").ToLowerInvariant();
            if (slug.Length > 48) slug = slug[..48];
            extraOrders.Add(new OwnedGameRecord
            {
                Id = $"epic-order:{(string.IsNullOrWhiteSpace(offerId) ? slug : offerId)}",
                Name = clean,
                Platform = "epic",
                PlatformLabel = "Epic Games",
                AppId = string.IsNullOrWhiteSpace(offerId) ? slug : offerId,
                InstallUri = !string.IsNullOrWhiteSpace(ns)
                    ? $"com.epicgames.launcher://store/p/{Uri.EscapeDataString(slug)}"
                    : "com.epicgames.launcher://",
                CoverUrl = string.IsNullOrWhiteSpace(img) ? null : img,
                HeroUrl = string.IsNullOrWhiteSpace(img) ? null : img
            });
        }

        if (doc != null && doc.RootElement.TryGetProperty("data", out var data) && data.ValueKind == JsonValueKind.Object)
        {
            if (data.TryGetProperty("name", out var n)) name = n.GetString();
            if (data.TryGetProperty("statusInfo", out var si)) statusInfo = si.GetString() ?? "";
            if (data.TryGetProperty("orders", out var arr) && arr.ValueKind == JsonValueKind.Array)
            {
                foreach (var o in arr.EnumerateArray())
                {
                    AddEpicOrder(
                        o.TryGetProperty("title", out var t) ? t.GetString() : null,
                        o.TryGetProperty("ns", out var nse) ? nse.GetString() : null,
                        o.TryGetProperty("offerId", out var oi) ? oi.GetString() : null,
                        o.TryGetProperty("img", out var im) ? im.GetString() : null);
                }
            }
        }

        // Also merge any orders passively captured from Epic's own network requests
        lock (_captureLock)
        {
            foreach (var cap in _capturedEpicOrders)
                AddEpicOrder(cap.Title, cap.Ns, cap.OfferId, cap.Img);
        }

        var (ok, msg, count) = _accounts.SyncEpicLocalCatalog(string.IsNullOrWhiteSpace(name) ? null : name, extraOrders);
        if (count == 0)
        {
            _statusLabel.Text = $"Nenhum jogo retornado ({statusInfo} · {curUrl}). Aguarde carregar a lista de Compras e clique em ✓ Sincronizar.";
            return;
        }

        Synced = ok;
        SyncMessage = msg;
        _statusLabel.Text = msg;
        Close();
    }

    // ─────────────────────────── XBOX PC / GAME PASS FULL LIBRARY SYNC (4 LAYERS) ───────────────────────────
    private async Task SyncXboxSessionAsync()
    {
        var sessionGames = new List<OwnedGameRecord>();
        var seenKey = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        string gamertag = _capturedXboxGamertag ?? "Conta Xbox PC";

        void AddXboxCandidate(string? productId, string? title, string? cover, string? hero)
        {
            var pid = !string.IsNullOrWhiteSpace(productId) && Regex.IsMatch(productId.Trim(), @"^[A-Z0-9]{12}$", RegexOptions.IgnoreCase)
                ? productId.Trim().ToUpperInvariant()
                : null;
            var cleanTitle = (title ?? "").Trim();
            // Strip common Xbox Play aria-label suffixes (", Game Pass", "· Game Pass", "Jogo do Xbox")
            cleanTitle = Regex.Replace(cleanTitle, @"(,\s*|\s+[-·•|]\s*)(xbox\s+)?(game\s*pass|ea\s*play|ubisoft\+|cloud\s+gaming|jogo\s+do\s+xbox).*$", "", RegexOptions.IgnoreCase).Trim();

            if (pid == null && (string.IsNullOrWhiteSpace(cleanTitle) || cleanTitle.Length < 2 || cleanTitle.Length > 95))
                return;
            if (!string.IsNullOrWhiteSpace(cleanTitle) &&
                Regex.IsMatch(cleanTitle, @"^(tudo|de propriedade|xbox game pass|ea play|ubisoft\+|games with gold|jogos ocultos|jogados recentemente|meus jogos|alfabética|biblioteca|início|loja|pesquisar|entrar|sair|configurações|perfil)$", RegexOptions.IgnoreCase))
                return;

            var dedupeKey = pid ?? cleanTitle;
            if (!seenKey.Add(dedupeKey)) return;

            var slug = Regex.Replace(cleanTitle.Length > 0 ? cleanTitle : (pid ?? "xbox"), @"[^a-zA-Z0-9_-]", "-").ToLowerInvariant();
            if (slug.Length > 48) slug = slug[..48];

            sessionGames.Add(new OwnedGameRecord
            {
                Id = pid != null ? $"xbox-owned:{pid.ToLowerInvariant()}" : $"xbox-owned:{slug}",
                Name = cleanTitle,
                Platform = "xbox",
                PlatformLabel = "Xbox",
                AppId = pid,
                InstallUri = pid != null ? $"msxbox://game/?productId={pid}" : "xbox://",
                CoverUrl = string.IsNullOrWhiteSpace(cover) ? null : NormalizeXboxImg(cover),
                HeroUrl = string.IsNullOrWhiteSpace(hero) ? (string.IsNullOrWhiteSpace(cover) ? null : NormalizeXboxImg(cover)) : NormalizeXboxImg(hero)
            });
        }

        // Layer 1: Scrape Gamertag + ONLY genuinely OWNED games (skipping Game Pass / xCloud / EA Play subscription cards!)
        _statusLabel.Text = "Lendo seus jogos comprados na conta Xbox (filtrando xCloud / Game Pass)...";
        using (var doc1 = await RunAsyncScriptAsync(@"
          const cleanLabel = (s) => String(s || '')
            .replace(/(,\s*|\s+[-·•|]\s*)(xbox\s+)?(game\s*pass|ea\s*play|ubisoft\+|cloud\s+gaming|jogo\s+do\s+xbox).*$/i, '')
            .trim();

          // If on xbox.com/play/user, try clicking the 'Owned' / 'De propriedade' tab automatically
          try {
            const tabs = Array.from(document.querySelectorAll('button, a, [role=""tab""]'));
            const ownedTab = tabs.find(el => /\b(de propriedade|owned|meus jogos|purchased|comprados)\b/i.test((el.textContent || el.getAttribute('aria-label') || '').trim()));
            if (ownedTab) {
              ownedTab.click();
              await new Promise(r => setTimeout(r, 900));
            }
          } catch {}

          let gamertag = '';
          const gtSelectors = [
            '[class*=""Gamertag""]', '[class*=""gamertag""]', '[data-testid=""profile-gamertag""]',
            '#mectrl_currentAccount_primary', 'button[aria-label*=""perfil""]', 'button[aria-label*=""Profile""]'
          ];
          for (const sel of gtSelectors) {
            const el = document.querySelector(sel);
            const txt = (el?.textContent || '').trim();
            if (txt && txt.length >= 2 && txt.length <= 32 && !/entrar|sign in|xbox/i.test(txt)) {
              gamertag = txt; break;
            }
          }
          if (!gamertag) {
            try {
              for (const st of [localStorage, sessionStorage]) {
                for (let i = 0; i < st.length; i++) {
                  const v = st.getItem(st.key(i)) || '';
                  if (v.includes('gamertag') || v.includes('Gamertag')) {
                    const m = v.match(/""(?:uniqueModernGamertag|gamertag|Gamertag)""\s*:\s*""([^""]{2,32})""/);
                    if (m && m[1]) { gamertag = m[1]; break; }
                  }
                }
                if (gamertag) break;
              }
            } catch {}
          }

          const gamesMap = new Map();
          const onOwnedContext = /\/play\/user|\/my-games|\/owned|billing\/orders/i.test(location.href);
          const collectOwnedVisible = () => {
            if (!onOwnedContext) return;
            const nodes = document.querySelectorAll(
              'a[href*=""/games/""], a[href*=""/play/games/""], [data-testid*=""GameCard""], [class*=""GameItem""], [class*=""GameCard""], [role=""gridcell""] a, [role=""gridcell""] button'
            );
            nodes.forEach(el => {
              const rawLbl = (el.getAttribute('aria-label') || '') + ' ' + (el.textContent || '');
              // Explicitly skip Game Pass / EA Play / Cloud-only promotional badges
              if (/\b(game\s*pass|ea\s*play|cloud\s*gaming|inclu[íi]do no|included with)\b/i.test(rawLbl)) return;

              const href = el.getAttribute('href') || el.href || '';
              const pidM = href.match(/\/([9BC][A-Z0-9]{11})(?:[\/?#]|$)/i);
              const pid = pidM ? pidM[1].toUpperCase() : '';
              const imgEl = el.querySelector('img');
              const img = imgEl?.src || imgEl?.getAttribute('data-src') || '';
              let title = cleanLabel(el.getAttribute('aria-label') || imgEl?.alt || el.getAttribute('title') || '');
              if (!title) {
                const txt = cleanLabel(el.textContent || '');
                if (txt.length >= 2 && txt.length <= 75) title = txt;
              }
              if (!pid && (!img || !title)) return;
              if (title.length < 2 || title.length > 90) {
                if (!pid) return;
              }
              const key = pid || title.toLowerCase();
              if (!gamesMap.has(key)) {
                gamesMap.set(key, { pid, title, img });
              }
            });
          };

          collectOwnedVisible();

          if (onOwnedContext) {
            try {
              const scroller = Array.from(document.querySelectorAll('main, [class*=""Scroll""], [class*=""Library""], [role=""grid""], div'))
                .find(el => el.scrollHeight > el.clientHeight + 300 && el.clientHeight > 250) || document.scrollingElement;
              if (scroller) {
                const origTop = scroller.scrollTop;
                for (let step = 1; step <= 6; step++) {
                  scroller.scrollTop = Math.min(scroller.scrollHeight, step * Math.max(500, scroller.clientHeight * 0.9));
                  await new Promise(r => setTimeout(r, 180));
                  collectOwnedVisible();
                }
                scroller.scrollTop = origTop;
              }
            } catch {}
          }

          return { gamertag, games: Array.from(gamesMap.values()) };
        ", 20000))
        {
            if (doc1 != null && doc1.RootElement.TryGetProperty("data", out var d1) && d1.ValueKind == JsonValueKind.Object)
            {
                var gt = d1.TryGetProperty("gamertag", out var g) ? g.GetString() : null;
                if (!string.IsNullOrWhiteSpace(gt)) gamertag = gt.Trim();
                if (d1.TryGetProperty("games", out var arr) && arr.ValueKind == JsonValueKind.Array)
                {
                    foreach (var el in arr.EnumerateArray())
                    {
                        var pid = el.TryGetProperty("pid", out var pe) ? pe.GetString() : null;
                        var title = el.TryGetProperty("title", out var te) ? te.GetString() : null;
                        var img = el.TryGetProperty("img", out var ie) ? ie.GetString() : null;
                        AddXboxCandidate(pid, title, img, img);
                    }
                }
            }
        }

        // Layer 2: Merge ONLY owned entitlements captured from Microsoft Collections / Inventory endpoints
        lock (_captureLock)
        {
            if (!string.IsNullOrWhiteSpace(_capturedXboxGamertag) && gamertag == "Conta Xbox PC")
                gamertag = _capturedXboxGamertag!;

            foreach (var g in _capturedXboxGames.Values)
                AddXboxCandidate(g.ProductId, g.Title, g.Cover, g.Hero);

            foreach (var pid in _capturedXboxProductIds)
                AddXboxCandidate(pid, null, null, null);
        }

        LogSyncDiag($"[XBOX OWNED] sessionCandidates={sessionGames.Count} gamertag={gamertag}");

        // Layer 3: Hydrate ALL captured ProductIds + Official Microsoft PC Game Pass & EA Play PC catalogs with HD covers!
        _statusLabel.Text = "Catalogando biblioteca Xbox Game Pass (capas HD + instalação direta)...";
        var (ok, msg, count) = await _accounts.SyncXboxCatalogAsync(
            gamertag,
            sessionGames,
            includePcGamePass: true,
            onProgress: (cur, tot) =>
            {
                if (!_closing && !IsDisposed)
                    BeginInvoke(() => _statusLabel.Text = $"Catalogando Xbox Game Pass ({cur}/{tot} jogos)...");
            });

        Synced = ok;
        SyncMessage = msg;
        _statusLabel.Text = msg;
        if (ok) Close();
    }

    // ─────────────────────────── EA APP LOGIN & SYNC ───────────────────────────
    private async Task SyncEaSessionAsync()
    {
        var owned = new List<OwnedGameRecord>();
        var seen = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        string displayName = "Conta EA";

        var curUrl = _web.CoreWebView2.Source ?? "";
        if (!curUrl.Contains("myaccount.ea.com/cp-ui/orderhistory", StringComparison.OrdinalIgnoreCase))
        {
            _statusLabel.Text = "Lendo histórico de jogos da sua conta EA...";
            await NavigateAndWaitAsync("https://myaccount.ea.com/cp-ui/orderhistory/index", 9000);
        }

        if (!_closing && !IsDisposed)
        {
            await Task.Delay(1200);
            using var doc = await RunAsyncScriptAsync(@"
              const userEl = document.querySelector('[class*=""user""], [data-testid=""eaid""], .ea-id, #eaid');
              const name = userEl ? userEl.textContent.trim() : '';
              const games = [];
              document.querySelectorAll('table tr, [class*=""order""], [class*=""product""], li').forEach(row => {
                const txt = (row.querySelector('h3, h4, td:nth-child(2), [class*=""title""], [class*=""name""]')?.textContent || '').trim();
                const img = row.querySelector('img')?.src || '';
                if (txt.length >= 3 && txt.length <= 75 && !/status|data|total|pedido|order|conclu|completed|ea play/i.test(txt)) {
                  games.push({ title: txt, img, href: 'origin2://' });
                }
              });
              return { name, games: games.slice(0, 120) };
            ");

            if (doc != null && doc.RootElement.TryGetProperty("data", out var d) && d.ValueKind == JsonValueKind.Object)
            {
                var n = d.TryGetProperty("name", out var ne) ? ne.GetString() : null;
                if (!string.IsNullOrWhiteSpace(n)) displayName = n;
                AddScrapedGames(d, "ea", "EA App", "origin2://", seen, owned);
            }
        }

        _accounts.SaveAccountSync("ea", displayName, null, owned);
        Synced = true;
        SyncMessage = $"EA App conectado como {displayName} ({owned.Count} jogos catalogados)!";
        _statusLabel.Text = SyncMessage;
        Close();
    }

    // ─────────────────────────── PRIME GAMING / LUNA SYNC ───────────────────────────
    private async Task SyncPrimeSessionAsync()
    {
        using var doc = await RunAsyncScriptAsync(@"
          const el = document.querySelector('[data-a-target=""user-display-name""], #nav-link-accountList-nav-line-1, [class*=""UserMenu""]');
          const name = el ? el.textContent.trim() : '';
          const games = [];
          const seen = new Set();
          document.querySelectorAll('[data-a-target*=""offer""], article, a[href*=""/dp/""], a[href*=""/game/""]').forEach(card => {
            const h = card.querySelector('h3, h4, [data-a-target=""ItemCardDetailPrimaryText""]');
            const title = (h ? h.textContent : card.getAttribute('aria-label') || '').trim();
            const img = card.querySelector('img')?.src || '';
            if (title.length >= 2 && title.length <= 75 && !seen.has(title.toLowerCase())) {
              seen.add(title.toLowerCase());
              games.push({ title, img, href: 'amazon-games://' });
            }
          });
          return { name, games: games.slice(0, 150) };
        ");

        string name = "Conta Prime Gaming";
        var seen = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        var owned = new List<OwnedGameRecord>
        {
            new()
            {
                Id = "prime:amazon-luna-cloud",
                Name = "Amazon Luna (Cloud Gaming)",
                Platform = "prime",
                PlatformLabel = "Prime / Luna",
                InstallUri = "https://luna.amazon.com/"
            }
        };
        seen.Add("Amazon Luna (Cloud Gaming)");

        if (doc != null && doc.RootElement.TryGetProperty("data", out var d) && d.ValueKind == JsonValueKind.Object)
        {
            var n = d.TryGetProperty("name", out var ne) ? ne.GetString() : null;
            if (!string.IsNullOrWhiteSpace(n)) name = n;
            AddScrapedGames(d, "prime", "Prime / Luna", "amazon-games://", seen, owned);
        }

        _accounts.SaveAccountSync("prime", name, null, owned);
        Synced = true;
        SyncMessage = $"Prime Gaming / Luna conectado como {name} ({owned.Count} jogos)!";
        _statusLabel.Text = SyncMessage;
        Close();
    }

    private static void AddScrapedGames(
        JsonElement data,
        string platform,
        string platformLabel,
        string fallbackUri,
        HashSet<string> seen,
        List<OwnedGameRecord> target)
    {
        if (!data.TryGetProperty("games", out var arr) || arr.ValueKind != JsonValueKind.Array) return;
        foreach (var el in arr.EnumerateArray())
        {
            var title = el.TryGetProperty("title", out var t) ? t.GetString()?.Trim() : null;
            var img = el.TryGetProperty("img", out var im) ? im.GetString() : null;
            var href = el.TryGetProperty("href", out var hr) ? hr.GetString() : null;
            if (string.IsNullOrWhiteSpace(title) || !seen.Add(title)) continue;

            var slug = Regex.Replace(title, @"[^a-zA-Z0-9_-]", "-").ToLowerInvariant();
            if (slug.Length > 48) slug = slug[..48];
            target.Add(new OwnedGameRecord
            {
                Id = $"{platform}-owned:{slug}",
                Name = title,
                Platform = platform,
                PlatformLabel = platformLabel,
                InstallUri = !string.IsNullOrWhiteSpace(href) ? href : fallbackUri,
                CoverUrl = string.IsNullOrWhiteSpace(img) ? null : img,
                HeroUrl = string.IsNullOrWhiteSpace(img) ? null : img
            });
        }
    }

    private Task NavigateAndWaitAsync(string url, int timeoutMs)
    {
        var tcs = new TaskCompletionSource<bool>();
        void Handler(object? s, CoreWebView2NavigationCompletedEventArgs e)
        {
            if (_web.CoreWebView2 != null)
                _web.CoreWebView2.NavigationCompleted -= Handler;
            tcs.TrySetResult(true);
        }

        _web.CoreWebView2.NavigationCompleted += Handler;
        _web.CoreWebView2.Navigate(url);
        _ = Task.Delay(timeoutMs).ContinueWith(_ =>
        {
            try
            {
                if (!IsDisposed && _web.CoreWebView2 != null)
                    BeginInvoke(() => _web.CoreWebView2.NavigationCompleted -= Handler);
            }
            catch { }
            tcs.TrySetResult(false);
        });
        return tcs.Task;
    }
}
