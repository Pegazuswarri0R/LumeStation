using LumeConsole.Services;
using Microsoft.Web.WebView2.Core;
using Microsoft.Web.WebView2.WinForms;

namespace LumeConsole;

/// <summary>
/// Built-in Storefront Browser (Heroic Games Launcher style) so users can browse promotions,
/// claim free games (Epic/Prime), and purchase games directly inside the launcher without leaving
/// to an external browser — sharing the profile's authenticated WebView2 session!
/// </summary>
internal sealed class StoreBrowserForm : Form
{
    private sealed record StoreTab(string Id, string Label, string Url, Color Accent);

    private static readonly StoreTab[] StoreTabs =
    [
        new("instantgaming", "🔥 Instant Gaming", "https://www.instant-gaming.com/pt/?igr=gamer-83831c", Color.FromArgb(255, 84, 0)),
        new("ggdeals", "🏆 GG.deals BR", "https://gg.deals/br/deals/pc/", Color.FromArgb(101, 232, 23)),
        new("steam", "Steam Store", "https://store.steampowered.com/?l=portuguese", Color.FromArgb(56, 189, 248)),
        new("epic", "Epic Games", "https://store.epicgames.com/pt-BR/", Color.FromArgb(148, 163, 184)),
        new("gog", "GOG Store", "https://www.gog.com/en/games", Color.FromArgb(168, 85, 247)),
        new("xbox", "Xbox / Game Pass", "https://www.xbox.com/pt-BR/games/pc-game-pass", Color.FromArgb(34, 197, 94)),
        new("prime", "Prime / Luna", "https://gaming.amazon.com/home", Color.FromArgb(99, 102, 241)),
        new("ea", "EA Store", "https://www.ea.com/pt-br/games", Color.FromArgb(244, 63, 94)),
        new("nuuvem", "Nuuvem", "https://www.nuuvem.com/br-pt/", Color.FromArgb(245, 158, 11))
    ];

    private readonly string _userDataDir;
    private readonly WebView2 _web = new();
    private readonly TextBox _urlBox = new();
    private readonly Dictionary<string, Button> _tabButtons = new(StringComparer.OrdinalIgnoreCase);
    private readonly List<Form> _childPopups = new();

    private CoreWebView2Environment? _env;
    private bool _webReady;
    private bool _closing;
    private string _activeStoreId = "steam";
    private string _pendingUrl = "";

    public event Action<string>? OnRequestSync;

    public StoreBrowserForm(string userDataDir, Icon? appIcon)
    {
        _userDataDir = userDataDir;

        Text = "LumeStation — Lojas Integradas (Comprar & Resgatar Jogos)";
        Size = new Size(1320, 860);
        MinimumSize = new Size(920, 600);
        StartPosition = FormStartPosition.CenterScreen;
        BackColor = Color.FromArgb(10, 12, 20);
        ForeColor = Color.White;
        if (appIcon != null) Icon = appIcon;

        // Top Tabs Bar (Steam | Epic | GOG | Xbox | Prime | EA | Nuuvem)
        var tabsBar = new FlowLayoutPanel
        {
            Dock = DockStyle.Top,
            Height = 46,
            BackColor = Color.FromArgb(15, 18, 30),
            Padding = new Padding(10, 7, 10, 6),
            WrapContents = false,
            AutoScroll = true
        };

        foreach (var t in StoreTabs)
        {
            var btn = new Button
            {
                Text = t.Label,
                AutoSize = true,
                Height = 32,
                Padding = new Padding(10, 0, 10, 0),
                Margin = new Padding(0, 0, 6, 0),
                FlatStyle = FlatStyle.Flat,
                BackColor = Color.FromArgb(26, 31, 48),
                ForeColor = Color.FromArgb(226, 232, 240),
                Font = new Font("Segoe UI", 9f, FontStyle.Bold),
                Cursor = Cursors.Hand
            };
            btn.FlatAppearance.BorderSize = 1;
            btn.FlatAppearance.BorderColor = Color.FromArgb(50, 255, 255, 255);
            btn.Click += (_, _) => _ = NavigateToStoreAsync(t.Id);
            _tabButtons[t.Id] = btn;
            tabsBar.Controls.Add(btn);
        }

        // Navigation Bar (Back, Forward, Reload, URL, Sync Library, Close)
        var navBar = new Panel
        {
            Dock = DockStyle.Top,
            Height = 44,
            BackColor = Color.FromArgb(18, 22, 36),
            Padding = new Padding(10, 6, 10, 6)
        };

        Button MakeNavBtn(string txt, int w, DockStyle dock, Color? bg = null)
        {
            var b = new Button
            {
                Text = txt,
                Dock = dock,
                Width = w,
                FlatStyle = FlatStyle.Flat,
                BackColor = bg ?? Color.FromArgb(34, 40, 60),
                ForeColor = Color.White,
                Font = new Font("Segoe UI", 8.8f, FontStyle.Bold),
                Cursor = Cursors.Hand
            };
            b.FlatAppearance.BorderSize = 0;
            return b;
        }

        var btnBack = MakeNavBtn("←", 34, DockStyle.Left);
        btnBack.Click += (_, _) => { if (_webReady && _web.CoreWebView2?.CanGoBack == true) _web.CoreWebView2.GoBack(); };

        var btnFwd = MakeNavBtn("→", 34, DockStyle.Left);
        btnFwd.Click += (_, _) => { if (_webReady && _web.CoreWebView2?.CanGoForward == true) _web.CoreWebView2.GoForward(); };

        var btnReload = MakeNavBtn("↻", 34, DockStyle.Left);
        btnReload.Click += (_, _) => { if (_webReady) _web.CoreWebView2?.Reload(); };

        var spLeft = new Panel { Dock = DockStyle.Left, Width = 8 };

        var btnClose = MakeNavBtn("✕ Voltar", 84, DockStyle.Right, Color.FromArgb(46, 52, 74));
        btnClose.Click += (_, _) => SuspendAndHide();

        var spR1 = new Panel { Dock = DockStyle.Right, Width = 8 };

        var btnSync = MakeNavBtn("🔄 Sincronizar Biblioteca", 174, DockStyle.Right, Color.FromArgb(22, 163, 74));
        btnSync.Click += (_, _) => OnRequestSync?.Invoke(_activeStoreId);

        var spR2 = new Panel { Dock = DockStyle.Right, Width = 8 };

        _urlBox.Dock = DockStyle.Fill;
        _urlBox.BackColor = Color.FromArgb(10, 13, 22);
        _urlBox.ForeColor = Color.FromArgb(203, 213, 225);
        _urlBox.BorderStyle = BorderStyle.FixedSingle;
        _urlBox.Font = new Font("Segoe UI", 9.5f);
        _urlBox.KeyDown += (_, e) =>
        {
            if (e.KeyCode == Keys.Enter && _webReady && _web.CoreWebView2 != null)
            {
                e.SuppressKeyPress = true;
                var u = _urlBox.Text.Trim();
                if (!u.StartsWith("http://", StringComparison.OrdinalIgnoreCase) &&
                    !u.StartsWith("https://", StringComparison.OrdinalIgnoreCase))
                    u = "https://" + u;
                _web.CoreWebView2.Navigate(u);
            }
        };

        navBar.Controls.Add(_urlBox);
        navBar.Controls.Add(spLeft);
        navBar.Controls.Add(btnReload);
        navBar.Controls.Add(btnFwd);
        navBar.Controls.Add(btnBack);
        navBar.Controls.Add(spR2);
        navBar.Controls.Add(btnSync);
        navBar.Controls.Add(spR1);
        navBar.Controls.Add(btnClose);

        _web.Dock = DockStyle.Fill;
        _web.DefaultBackgroundColor = Color.FromArgb(10, 12, 20);

        Controls.Add(_web);
        Controls.Add(navBar);
        Controls.Add(tabsBar);

        FormClosing += (_, e) =>
        {
            if (!_closing)
            {
                e.Cancel = true;
                SuspendAndHide();
            }
            else
            {
                foreach (var p in _childPopups.ToList())
                {
                    try { if (!p.IsDisposed) p.Close(); } catch { }
                }
                _childPopups.Clear();
            }
        };
    }

    public void ForceDispose()
    {
        _closing = true;
        Close();
    }

    private void SuspendAndHide()
    {
        Hide();
        if (!_webReady || _web.CoreWebView2 == null) return;
        try
        {
            var core = _web.CoreWebView2;
            core.Navigate("about:blank");
            _ = Task.Run(async () =>
            {
                await Task.Delay(350);
                if (!Visible && !_closing && !IsDisposed)
                {
                    BeginInvoke(async () =>
                    {
                        try
                        {
                            if (!Visible && !_closing && !IsDisposed)
                            {
                                core.MemoryUsageTargetLevel = CoreWebView2MemoryUsageTargetLevel.Low;
                                _web.Visible = false;
                                await core.TrySuspendAsync();
                                MemoryOptimizer.TrimSelfAndWebViewTree(core.BrowserProcessId, MemoryOptimizer.GetWebViewProcessIds(core), secondPassDelayMs: 500);
                            }
                        }
                        catch { }
                    });
                }
            });
        }
        catch { }
    }

    public async Task NavigateToStoreAsync(string storeId, string? customUrl = null)
    {
        var tab = StoreTabs.FirstOrDefault(t => t.Id.Equals(storeId, StringComparison.OrdinalIgnoreCase)) ?? StoreTabs[0];
        _activeStoreId = tab.Id;
        var targetUrl = string.IsNullOrWhiteSpace(customUrl) ? tab.Url : customUrl;
        _pendingUrl = targetUrl;

        HighlightActiveTab(tab.Id);
        Text = $"LumeStation — {tab.Label} (Loja Integrada)";

        if (!Visible) Show();
        if (WindowState == FormWindowState.Minimized) WindowState = FormWindowState.Normal;
        BringToFront();
        Activate();

        if (!_webReady)
        {
            try
            {
                Directory.CreateDirectory(_userDataDir);
                _env = await CoreWebView2Environment.CreateAsync(null, _userDataDir, MemoryOptimizer.CreateLeanWebViewOptions());
                if (_closing || IsDisposed) return;

                await _web.EnsureCoreWebView2Async(_env);
                if (_closing || IsDisposed || _web.CoreWebView2 == null) return;

                var core = _web.CoreWebView2;
                core.MemoryUsageTargetLevel = CoreWebView2MemoryUsageTargetLevel.Low;
                core.Settings.IsStatusBarEnabled = false;
                core.Settings.AreDefaultContextMenusEnabled = true;

                // Ensure Instant Gaming always loads prices in Brazilian Reais (R$)
                try
                {
                    var brlCookie = core.CookieManager.CreateCookie("currency", "BRL", ".instant-gaming.com", "/");
                    core.CookieManager.AddOrUpdateCookie(brlCookie);
                }
                catch { }

                core.SourceChanged += (_, _) =>
                {
                    if (!IsDisposed) _urlBox.Text = core.Source ?? "";
                };

                // Handle payment / checkout / 2FA popups inside the same authenticated session
                core.NewWindowRequested += (_, e) =>
                {
                    if (_env == null) return;
                    var deferral = e.GetDeferral();
                    e.Handled = true;
                    BeginInvoke(async () =>
                    {
                        try
                        {
                            var popup = new Form
                            {
                                Text = "LumeStation — Checkout / Autenticação",
                                Size = new Size(920, 720),
                                StartPosition = FormStartPosition.CenterParent,
                                BackColor = Color.FromArgb(12, 14, 22),
                                Icon = Icon
                            };
                            var pw = new WebView2 { Dock = DockStyle.Fill };
                            popup.Controls.Add(pw);
                            _childPopups.Add(popup);
                            popup.FormClosed += (_, _) => _childPopups.Remove(popup);
                            popup.Show(this);

                            await pw.EnsureCoreWebView2Async(_env);
                            pw.CoreWebView2.WindowCloseRequested += (_, _) => { if (!popup.IsDisposed) popup.Close(); };
                            e.NewWindow = pw.CoreWebView2;
                        }
                        catch { }
                        finally { deferral.Complete(); }
                    });
                };

                _webReady = true;
            }
            catch { return; }
        }

        if (_webReady && _web.CoreWebView2 != null && !string.IsNullOrWhiteSpace(_pendingUrl))
        {
            if (!_web.Visible) _web.Visible = true;
            try { _web.CoreWebView2.Resume(); } catch { }
            _web.CoreWebView2.Navigate(_pendingUrl);
        }
    }

    private void HighlightActiveTab(string activeId)
    {
        foreach (var t in StoreTabs)
        {
            if (!_tabButtons.TryGetValue(t.Id, out var btn)) continue;
            bool isOn = t.Id.Equals(activeId, StringComparison.OrdinalIgnoreCase);
            btn.BackColor = isOn ? t.Accent : Color.FromArgb(26, 31, 48);
            btn.ForeColor = isOn ? Color.FromArgb(8, 10, 16) : Color.FromArgb(226, 232, 240);
        }
    }
}
