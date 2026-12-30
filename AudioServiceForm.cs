using LumeConsole.Services;
using Microsoft.Web.WebView2.Core;
using Microsoft.Web.WebView2.WinForms;

namespace LumeConsole;

/// <summary>
/// Dedicated persistent Audio Streaming WebView2 window for Spotify, YouTube Music, Bandcamp &amp; Qobuz.
/// Keeps logins saved in the active profile and supports minimizing/hiding to background so music keeps
/// playing seamlessly while gaming (controlled by LumeStation's floating transparent audio overlay + F5/F6/F7).
/// </summary>
internal sealed class AudioServiceForm : Form
{
    private readonly string _userDataDir;
    private readonly Func<Task<CoreWebView2Environment>>? _envProvider;
    private readonly WebView2 _web = new();
    private readonly Label _statusLbl = new();
    private readonly Dictionary<string, Button> _svcBtns = new(StringComparer.OrdinalIgnoreCase);

    public event Action<string, bool>? OnServiceLoginChanged;
    public event Action<string?>? OnActiveServiceChanged;
    public event Action<bool, string>? OnBackgroundStateChanged;

    public bool IsRunningInBackground
    {
        get
        {
            if (IsDisposed || !_webReady || Visible) return false;
            try
            {
                var src = _web.CoreWebView2?.Source ?? "";
                return !string.IsNullOrWhiteSpace(src) && !src.Equals("about:blank", StringComparison.OrdinalIgnoreCase);
            }
            catch { return false; }
        }
    }

    public string ActiveServiceLabel
    {
        get
        {
            var match = Services.FirstOrDefault(s => string.Equals(s.Id, _currentService, StringComparison.OrdinalIgnoreCase));
            return string.IsNullOrEmpty(match.Label) ? _currentService : match.Label;
        }
    }

    private bool _webReady;
    private bool _closing;
    private string _currentService = "spotify";
    private string _pendingUrl = "";

    private static readonly (string Id, string Label, string Url, Color Accent)[] Services =
    {
        ("spotify",  "Spotify",       "https://open.spotify.com/",  Color.FromArgb(29, 185, 84)),
        ("ytmusic",  "YouTube Music", "https://music.youtube.com/", Color.FromArgb(239, 68, 68)),
        ("bandcamp", "Bandcamp",      "https://bandcamp.com/",      Color.FromArgb(29, 160, 195)),
        ("qobuz",    "Qobuz",         "https://play.qobuz.com/",    Color.FromArgb(59, 130, 246)),
    };

    public AudioServiceForm(string userDataDir, Icon? appIcon, Func<Task<CoreWebView2Environment>>? envProvider = null)
    {
        _userDataDir = userDataDir;
        _envProvider = envProvider;

        Text = "LumeStation — Serviços de Áudio";
        Size = new Size(1220, 760);
        MinimumSize = new Size(760, 480);
        StartPosition = FormStartPosition.CenterScreen;
        BackColor = Color.FromArgb(10, 12, 18);
        if (appIcon != null) Icon = appIcon;

        var topBar = new Panel
        {
            Dock = DockStyle.Top,
            Height = 44,
            BackColor = Color.FromArgb(13, 17, 27),
            Padding = new Padding(10, 6, 10, 6)
        };

        var leftFlow = new FlowLayoutPanel
        {
            Dock = DockStyle.Left,
            AutoSize = true,
            WrapContents = false,
            BackColor = Color.Transparent
        };

        foreach (var svc in Services)
        {
            var btn = new Button
            {
                Text = svc.Label,
                AutoSize = true,
                Height = 30,
                FlatStyle = FlatStyle.Flat,
                BackColor = Color.FromArgb(24, 30, 46),
                ForeColor = Color.White,
                Font = new Font("Segoe UI", 8.8f, FontStyle.Bold),
                Cursor = Cursors.Hand,
                Padding = new Padding(10, 0, 10, 0),
                Margin = new Padding(0, 0, 6, 0)
            };
            btn.FlatAppearance.BorderSize = 0;
            var captureId = svc.Id;
            var captureUrl = svc.Url;
            btn.Click += (_, _) => _ = OpenServiceAsync(captureId, captureUrl);
            _svcBtns[svc.Id] = btn;
            leftFlow.Controls.Add(btn);
        }

        _statusLbl.Text = "🎧 A música continua tocando ao enviar para segundo plano";
        _statusLbl.ForeColor = Color.FromArgb(148, 163, 184);
        _statusLbl.Font = new Font("Segoe UI", 8.5f);
        _statusLbl.Dock = DockStyle.Fill;
        _statusLbl.TextAlign = ContentAlignment.MiddleCenter;

        var btnStop = new Button
        {
            Text = "⏹ Parar e Fechar",
            Dock = DockStyle.Right,
            Width = 128,
            FlatStyle = FlatStyle.Flat,
            BackColor = Color.FromArgb(127, 29, 29),
            ForeColor = Color.White,
            Font = new Font("Segoe UI", 8.5f, FontStyle.Bold),
            Cursor = Cursors.Hand
        };
        btnStop.FlatAppearance.BorderSize = 0;
        btnStop.Click += (_, _) => StopAndHide();

        var btnBg = new Button
        {
            Text = "🎮 Tocar em Segundo Plano",
            Dock = DockStyle.Right,
            Width = 186,
            FlatStyle = FlatStyle.Flat,
            BackColor = Color.FromArgb(16, 185, 129),
            ForeColor = Color.FromArgb(4, 14, 10),
            Font = new Font("Segoe UI", 8.5f, FontStyle.Bold),
            Cursor = Cursors.Hand
        };
        btnBg.FlatAppearance.BorderSize = 0;
        btnBg.Click += (_, _) => HideToBackground();

        var spacer = new Panel { Dock = DockStyle.Right, Width = 8, BackColor = Color.Transparent };

        topBar.Controls.Add(_statusLbl);
        topBar.Controls.Add(leftFlow);
        topBar.Controls.Add(btnBg);
        topBar.Controls.Add(spacer);
        topBar.Controls.Add(btnStop);

        _web.Dock = DockStyle.Fill;
        _web.DefaultBackgroundColor = Color.FromArgb(10, 12, 18);

        Controls.Add(_web);
        Controls.Add(topBar);

        FormClosing += (_, e) =>
        {
            if (!_closing)
            {
                e.Cancel = true;
                HideToBackground();
            }
        };
    }

    public async Task OpenServiceAsync(string serviceId, string? customUrl = null)
    {
        var match = Services.FirstOrDefault(s => string.Equals(s.Id, serviceId, StringComparison.OrdinalIgnoreCase));
        var targetId = string.IsNullOrEmpty(match.Id) ? serviceId : match.Id;
        bool sameServiceAlreadyLoaded = false;
        if (_webReady && _web.CoreWebView2 != null && string.Equals(_currentService, targetId, StringComparison.OrdinalIgnoreCase))
        {
            try
            {
                var curSrc = _web.CoreWebView2.Source ?? "";
                if (!string.IsNullOrWhiteSpace(curSrc) && !curSrc.Equals("about:blank", StringComparison.OrdinalIgnoreCase))
                    sameServiceAlreadyLoaded = true;
            }
            catch { }
        }

        _currentService = targetId;
        var url = !string.IsNullOrWhiteSpace(customUrl)
            ? customUrl
            : (!string.IsNullOrEmpty(match.Url) ? match.Url : "https://open.spotify.com/");

        HighlightActiveService();
        OnActiveServiceChanged?.Invoke(_currentService);
        Text = $"LumeStation Áudio — {(string.IsNullOrEmpty(match.Label) ? serviceId : match.Label)}";

        if (!Visible) Show();
        if (WindowState == FormWindowState.Minimized) WindowState = FormWindowState.Normal;
        BringToFront();
        Activate();
        OnBackgroundStateChanged?.Invoke(false, ActiveServiceLabel);

        // If the exact service is already playing in background, restore window WITHOUT reloading!
        if (sameServiceAlreadyLoaded)
            return;

        _pendingUrl = url;

        if (!_webReady)
        {
            try
            {
                Directory.CreateDirectory(_userDataDir);
                MemoryOptimizer.EnsureWidevineSeeded(_userDataDir);
                var env = _envProvider != null
                    ? await _envProvider()
                    : await CoreWebView2Environment.CreateAsync(null, _userDataDir, MemoryOptimizer.CreateMediaWebViewOptions());
                if (_closing || IsDisposed) return;

                await _web.EnsureCoreWebView2Async(env);
                if (_closing || IsDisposed || _web.CoreWebView2 == null) return;

                var core = _web.CoreWebView2;
                core.Settings.IsStatusBarEnabled = false;
                core.PermissionRequested += (_, e) =>
                {
                    // Allow DRM / audio / media playback permissions automatically for Spotify, Qobuz, YT Music, Bandcamp
                    e.State = CoreWebView2PermissionState.Allow;
                };
                core.NavigationCompleted += async (_, _) =>
                {
                    try { await DetectAudioLoginAsync(core); } catch { }
                };
                core.NewWindowRequested += (_, e) =>
                {
                    if (!string.IsNullOrWhiteSpace(e.Uri))
                    {
                        e.Handled = true;
                        core.Navigate(e.Uri);
                    }
                };
                _webReady = true;
            }
            catch
            {
                return;
            }
        }

        if (_webReady && _web.CoreWebView2 != null && !string.IsNullOrWhiteSpace(_pendingUrl))
        {
            if (!_web.Visible) _web.Visible = true;
            try { _web.CoreWebView2.Resume(); } catch { }
            _web.CoreWebView2.Navigate(_pendingUrl);
        }
    }

    public void RestoreFromBackground()
    {
        if (IsDisposed) return;
        if (!Visible) Show();
        if (WindowState == FormWindowState.Minimized) WindowState = FormWindowState.Normal;
        BringToFront();
        Activate();
        OnBackgroundStateChanged?.Invoke(false, ActiveServiceLabel);
    }

    public void HideToBackground()
    {
        // Hide window WITHOUT stopping or suspending audio so playback keeps running while gaming!
        Hide();
        OnBackgroundStateChanged?.Invoke(IsRunningInBackground, ActiveServiceLabel);
    }

    public void StopAndHide()
    {
        OnActiveServiceChanged?.Invoke(null);
        Hide();
        try
        {
            if (_webReady && _web.CoreWebView2 != null)
            {
                _web.CoreWebView2.Navigate("about:blank");
            }
        }
        catch { }
        OnBackgroundStateChanged?.Invoke(false, "");
    }

    public void ForceDispose()
    {
        _closing = true;
        Close();
    }

    private async Task DetectAudioLoginAsync(CoreWebView2 core)
    {
        try
        {
            var src = (core.Source ?? "").ToLowerInvariant();
            if (string.IsNullOrWhiteSpace(src) || src == "about:blank") return;

            if (src.Contains("spotify.com"))
            {
                var cookies = await core.CookieManager.GetCookiesAsync("https://open.spotify.com");
                bool logged = cookies.Any(c => c.Name.Equals("sp_dc", StringComparison.OrdinalIgnoreCase) || c.Name.Equals("sp_key", StringComparison.OrdinalIgnoreCase));
                if (logged) OnServiceLoginChanged?.Invoke("spotify", true);
            }
            else if (src.Contains("music.youtube.com") || src.Contains("youtube.com"))
            {
                var cookies = await core.CookieManager.GetCookiesAsync("https://music.youtube.com");
                bool logged = cookies.Any(c => c.Name is "SAPISID" or "__Secure-3PAPISID" or "LOGIN_INFO");
                if (logged) OnServiceLoginChanged?.Invoke("ytmusic", true);
            }
            else if (src.Contains("bandcamp.com"))
            {
                var cookies = await core.CookieManager.GetCookiesAsync("https://bandcamp.com");
                bool logged = cookies.Any(c => c.Name.Equals("identity", StringComparison.OrdinalIgnoreCase));
                if (logged) OnServiceLoginChanged?.Invoke("bandcamp", true);
            }
            else if (src.Contains("qobuz.com"))
            {
                var cookies = await core.CookieManager.GetCookiesAsync("https://play.qobuz.com");
                bool logged = cookies.Any(c => c.Name.Contains("token", StringComparison.OrdinalIgnoreCase) || c.Name.Contains("user", StringComparison.OrdinalIgnoreCase) || c.Name.Contains("session", StringComparison.OrdinalIgnoreCase));
                if (logged && !src.Contains("/login") && !src.Contains("/signin"))
                    OnServiceLoginChanged?.Invoke("qobuz", true);
            }
        }
        catch { }
    }

    private void HighlightActiveService()
    {
        foreach (var svc in Services)
        {
            if (!_svcBtns.TryGetValue(svc.Id, out var btn)) continue;
            bool active = string.Equals(svc.Id, _currentService, StringComparison.OrdinalIgnoreCase);
            btn.BackColor = active ? svc.Accent : Color.FromArgb(24, 30, 46);
            btn.ForeColor = active && svc.Id == "spotify" ? Color.FromArgb(4, 14, 10) : Color.White;
        }
    }
}
