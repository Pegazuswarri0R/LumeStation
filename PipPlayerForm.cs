using System.Runtime.InteropServices;
using System.Text.Json;
using LumeConsole.Services;
using Microsoft.Web.WebView2.Core;
using Microsoft.Web.WebView2.WinForms;

namespace LumeConsole;

/// <summary>
/// Borderless, always-on-top, freely draggable &amp; resizable native PIP / Miniplayer window
/// for YouTube, IPTV (HLS/M3U8/MP4) and Official Streamings (Netflix, Disney+, Prime Video, Max, Crunchyroll, Twitch...).
/// Shows pure video with ZERO borders while watching/gaming; floating drag/volume/resize controls appear smoothly on mouse hover.
/// </summary>
internal sealed class PipPlayerForm : Form
{
    [DllImport("user32.dll")]
    private static extern bool ReleaseCapture();
    [DllImport("user32.dll")]
    private static extern IntPtr SendMessage(IntPtr hWnd, int msg, int wParam, int lParam);
    [DllImport("user32.dll", SetLastError = true)]
    private static extern bool SetWindowPos(IntPtr hWnd, IntPtr hWndInsertAfter, int X, int Y, int cx, int cy, uint uFlags);
    [DllImport("user32.dll")]
    private static extern IntPtr GetForegroundWindow();
    [DllImport("user32.dll")]
    private static extern bool IsChild(IntPtr hWndParent, IntPtr hWnd);
    [DllImport("user32.dll", EntryPoint = "GetWindowLongPtr")]
    private static extern IntPtr GetWindowLongPtr(IntPtr hWnd, int nIndex);
    [DllImport("user32.dll", EntryPoint = "SetWindowLongPtr")]
    private static extern IntPtr SetWindowLongPtr(IntPtr hWnd, int nIndex, IntPtr dwNewLong);

    private static readonly IntPtr HWND_TOPMOST = new(-1);
    private const uint SWP_NOSIZE = 0x0001;
    private const uint SWP_NOMOVE = 0x0002;
    private const uint SWP_NOACTIVATE = 0x0010;
    private const int GWL_EXSTYLE = -20;
    private const int WS_EX_TOPMOST = 0x00000008;
    private const int WS_EX_TRANSPARENT = 0x00000020;
    private const int WS_EX_TOOLWINDOW = 0x00000080;
    private const int WM_NCLBUTTONDOWN = 0x00A1;
    private const int HTCAPTION = 2;
    private const int WM_NCHITTEST = 0x0084;
    private const int HTLEFT = 10, HTRIGHT = 11, HTTOP = 12, HTTOPLEFT = 13, HTTOPRIGHT = 14, HTBOTTOM = 15, HTBOTTOMLEFT = 16, HTBOTTOMRIGHT = 17;
    private const int ResizeGrip = 10;

    private readonly string _userDataDir;
    private readonly string _wwwrootDir;
    private readonly Func<Task<CoreWebView2Environment>>? _envProvider;
    private readonly WebView2 _web = new();
    private readonly Panel _topBar = new();
    private readonly Label _titleLbl = new();
    private readonly Button _backBtn = new();
    private readonly Button _pinBtn = new();
    private readonly Button _ghostBtn = new();
    private readonly Button _opacBtn = new();
    private readonly Button _muteBtn = new();
    private readonly TrackBar _volTrack = new();
    private readonly System.Windows.Forms.Timer _hoverTimer = new() { Interval = 120 };

    private bool _webReady;
    private bool _closing;
    private bool _isFullscreen;
    private bool _alwaysOnTop = true;
    private bool _ghostMode;
    private bool _ghostActiveNow;
    private bool _translucent;
    private bool _pipMuted;
    private int _pipVolume = 80;
    private bool _hudVisible;
    private long _lastMouseInsideAt;
    private long _lastTopmostPulseAt;
    private Rectangle _restoreBounds;
    private string _pendingUrl = "";

    public event Action<string, string, string, string, string, double, double>? OnWatchProgress;
    public event Action<string, bool>? OnServiceLoginChanged;
    public bool IsGhostMode => _ghostMode;

    public PipPlayerForm(string userDataDir, string wwwrootDir, Icon? appIcon, Func<Task<CoreWebView2Environment>>? envProvider = null)
    {
        _userDataDir = userDataDir;
        _wwwrootDir = wwwrootDir;
        _envProvider = envProvider;

        Text = "LumeStation PIP";
        FormBorderStyle = FormBorderStyle.None;
        StartPosition = FormStartPosition.Manual;
        TopMost = true;
        ShowInTaskbar = false;
        BackColor = Color.Black;
        MinimumSize = new Size(280, 160);
        Padding = Padding.Empty;
        if (appIcon != null) Icon = appIcon;

        var screen = Screen.PrimaryScreen?.WorkingArea ?? new Rectangle(0, 0, 1920, 1080);
        Size = new Size(528, 297); // Pure 16:9 cinema aspect ratio
        Location = new Point(screen.Right - Width - 26, screen.Bottom - Height - 26);

        // Video fills 100% of the window (pure borderless video!)
        _web.Dock = DockStyle.Fill;
        _web.DefaultBackgroundColor = Color.Black;

        // Floating Hover HUD bar (overlays the top edge ONLY when hovering with mouse!)
        _topBar.Height = 34;
        _topBar.Left = 0;
        _topBar.Top = 0;
        _topBar.Width = Width;
        _topBar.Anchor = AnchorStyles.Top | AnchorStyles.Left | AnchorStyles.Right;
        _topBar.BackColor = Color.FromArgb(16, 20, 32);
        _topBar.Padding = new Padding(6, 0, 4, 0);
        _topBar.Visible = false;
        _topBar.MouseDown += DragWindowMouseDown;

        _backBtn.Text = "←";
        _backBtn.Dock = DockStyle.Left;
        _backBtn.Width = 28;
        _backBtn.FlatStyle = FlatStyle.Flat;
        _backBtn.BackColor = Color.FromArgb(28, 34, 52);
        _backBtn.ForeColor = Color.White;
        _backBtn.Font = new Font("Segoe UI", 9f, FontStyle.Bold);
        _backBtn.Cursor = Cursors.Hand;
        _backBtn.FlatAppearance.BorderSize = 0;
        _backBtn.Click += (_, _) =>
        {
            if (_webReady && _web.CoreWebView2 != null && _web.CoreWebView2.CanGoBack)
                _web.CoreWebView2.GoBack();
        };

        _titleLbl.Text = "📺 PIP — Arraste aqui";
        _titleLbl.ForeColor = Color.FromArgb(226, 232, 240);
        _titleLbl.Font = new Font("Segoe UI", 8.5f, FontStyle.Bold);
        _titleLbl.Dock = DockStyle.Fill;
        _titleLbl.Padding = new Padding(6, 0, 0, 0);
        _titleLbl.TextAlign = ContentAlignment.MiddleLeft;
        _titleLbl.MouseDown += DragWindowMouseDown;

        Button MakeBtn(string text, string tip, int w, Color? bg = null)
        {
            var b = new Button
            {
                Text = text,
                Dock = DockStyle.Right,
                Width = w,
                FlatStyle = FlatStyle.Flat,
                BackColor = bg ?? Color.FromArgb(30, 36, 54),
                ForeColor = Color.White,
                Font = new Font("Segoe UI", 8f, FontStyle.Bold),
                Cursor = Cursors.Hand,
                Margin = new Padding(2)
            };
            b.FlatAppearance.BorderSize = 0;
            var tt = new ToolTip();
            tt.SetToolTip(b, tip);
            return b;
        }

        var btnClose = MakeBtn("✕", "Fechar PIP", 32, Color.FromArgb(153, 27, 27));
        btnClose.Click += (_, _) => StopPlaybackAndHide();

        var btnFs = MakeBtn("⛶", "Alternar Tela Cheia", 28);
        btnFs.Click += (_, _) => ToggleFullscreen();

        _opacBtn.Text = "👁";
        _opacBtn.Dock = DockStyle.Right;
        _opacBtn.Width = 28;
        _opacBtn.FlatStyle = FlatStyle.Flat;
        _opacBtn.BackColor = Color.FromArgb(30, 36, 54);
        _opacBtn.ForeColor = Color.White;
        _opacBtn.Font = new Font("Segoe UI", 8f);
        _opacBtn.Cursor = Cursors.Hand;
        _opacBtn.FlatAppearance.BorderSize = 0;
        _opacBtn.Click += (_, _) =>
        {
            _translucent = !_translucent;
            Opacity = _translucent ? 0.72 : 1.0;
            _opacBtn.BackColor = _translucent ? Color.FromArgb(16, 185, 129) : Color.FromArgb(30, 36, 54);
        };

        _ghostBtn.Text = "👻";
        _ghostBtn.Dock = DockStyle.Right;
        _ghostBtn.Width = 28;
        _ghostBtn.FlatStyle = FlatStyle.Flat;
        _ghostBtn.BackColor = Color.FromArgb(30, 36, 54);
        _ghostBtn.ForeColor = Color.White;
        _ghostBtn.Font = new Font("Segoe UI", 8f);
        _ghostBtn.Cursor = Cursors.Hand;
        _ghostBtn.FlatAppearance.BorderSize = 0;
        new ToolTip().SetToolTip(_ghostBtn, "Modo Fantasma (cliques passam direto para o jogo; passe o mouse no topo do PIP para controlar)");
        _ghostBtn.Click += (_, _) =>
        {
            _ghostMode = !_ghostMode;
            _ghostBtn.BackColor = _ghostMode ? Color.FromArgb(56, 189, 248) : Color.FromArgb(30, 36, 54);
            if (!_ghostMode) SetClickThrough(false);
        };

        _pinBtn.Text = "📌";
        _pinBtn.Dock = DockStyle.Right;
        _pinBtn.Width = 28;
        _pinBtn.FlatStyle = FlatStyle.Flat;
        _pinBtn.BackColor = Color.FromArgb(16, 185, 129);
        _pinBtn.ForeColor = Color.White;
        _pinBtn.Font = new Font("Segoe UI", 8f);
        _pinBtn.Cursor = Cursors.Hand;
        _pinBtn.FlatAppearance.BorderSize = 0;
        new ToolTip().SetToolTip(_pinBtn, "Sempre por cima dos jogos (ativo)");
        _pinBtn.Click += (_, _) =>
        {
            _alwaysOnTop = !_alwaysOnTop;
            TopMost = _alwaysOnTop;
            _pinBtn.BackColor = _alwaysOnTop ? Color.FromArgb(16, 185, 129) : Color.FromArgb(30, 36, 54);
            if (_alwaysOnTop) EnforceAlwaysOnTop(force: true);
        };

        var btnPlus = MakeBtn("+", "Aumentar tamanho PIP", 24);
        btnPlus.Click += (_, _) => ResizeProportional(1.18);

        var btnMinus = MakeBtn("−", "Diminuir tamanho PIP", 24);
        btnMinus.Click += (_, _) => ResizeProportional(0.84);

        var btnG = MakeBtn("G", "Grande (768×432)", 22);
        btnG.Click += (_, _) => SetPresetSize(768, 432);

        var btnM = MakeBtn("M", "Médio (528×297)", 22);
        btnM.Click += (_, _) => SetPresetSize(528, 297);

        var btnP = MakeBtn("P", "Pequeno (352×198)", 22);
        btnP.Click += (_, _) => SetPresetSize(352, 198);

        _volTrack.Minimum = 0;
        _volTrack.Maximum = 100;
        _volTrack.Value = _pipVolume;
        _volTrack.TickStyle = TickStyle.None;
        _volTrack.AutoSize = false;
        _volTrack.Width = 70;
        _volTrack.Height = 22;
        _volTrack.Dock = DockStyle.Right;
        _volTrack.BackColor = Color.FromArgb(16, 20, 32);
        _volTrack.Scroll += (_, _) =>
        {
            _pipVolume = _volTrack.Value;
            if (_pipVolume > 0) _pipMuted = false;
            ApplyPipVolume();
        };

        _muteBtn.Text = "🔊";
        _muteBtn.Dock = DockStyle.Right;
        _muteBtn.Width = 28;
        _muteBtn.FlatStyle = FlatStyle.Flat;
        _muteBtn.BackColor = Color.FromArgb(30, 36, 54);
        _muteBtn.ForeColor = Color.White;
        _muteBtn.Font = new Font("Segoe UI", 8.5f);
        _muteBtn.Cursor = Cursors.Hand;
        _muteBtn.FlatAppearance.BorderSize = 0;
        _muteBtn.Click += (_, _) =>
        {
            _pipMuted = !_pipMuted;
            ApplyPipVolume();
        };

        _topBar.Controls.Add(_titleLbl);
        _topBar.Controls.Add(_backBtn);
        _topBar.Controls.Add(_muteBtn);
        _topBar.Controls.Add(_volTrack);
        _topBar.Controls.Add(btnP);
        _topBar.Controls.Add(btnM);
        _topBar.Controls.Add(btnG);
        _topBar.Controls.Add(btnMinus);
        _topBar.Controls.Add(btnPlus);
        _topBar.Controls.Add(_opacBtn);
        _topBar.Controls.Add(_ghostBtn);
        _topBar.Controls.Add(_pinBtn);
        _topBar.Controls.Add(btnFs);
        _topBar.Controls.Add(btnClose);

        Controls.Add(_web);
        Controls.Add(_topBar);
        _topBar.BringToFront();

        // Pure Infinity-Border PIP: ZERO frame or painted borders at any time!
        // Floating controls appear ONLY when hovering with the mouse.
        _hoverTimer.Tick += (_, _) => UpdateHoverHud();

        FormClosing += (_, e) =>
        {
            if (!_closing)
            {
                e.Cancel = true;
                StopPlaybackAndHide();
            }
        };
    }

    protected override CreateParams CreateParams
    {
        get
        {
            var cp = base.CreateParams;
            cp.ExStyle |= WS_EX_TOPMOST;
            cp.ExStyle |= WS_EX_TOOLWINDOW;
            return cp;
        }
    }

    public void EnforceAlwaysOnTop(bool force = false)
    {
        if (!Visible || _closing || IsDisposed || !_alwaysOnTop) return;
        try
        {
            var fg = GetForegroundWindow();
            bool selfFocused = fg == Handle || (fg != IntPtr.Zero && IsChild(Handle, fg));
            if (force || !selfFocused)
            {
                if (!TopMost) TopMost = true;
                SetWindowPos(Handle, HWND_TOPMOST, 0, 0, 0, 0, SWP_NOMOVE | SWP_NOSIZE | SWP_NOACTIVATE);
            }
        }
        catch { }
    }

    public void ToggleGhostMode()
    {
        if (IsDisposed) return;
        _ghostMode = !_ghostMode;
        _ghostBtn.BackColor = _ghostMode ? Color.FromArgb(56, 189, 248) : Color.FromArgb(30, 36, 54);
        if (!_ghostMode) SetClickThrough(false);
    }

    private void SetClickThrough(bool enable)
    {
        if (_ghostActiveNow == enable || IsDisposed || !IsHandleCreated) return;
        try
        {
            var ex = GetWindowLongPtr(Handle, GWL_EXSTYLE).ToInt64();
            ex = enable ? (ex | WS_EX_TRANSPARENT) : (ex & ~WS_EX_TRANSPARENT);
            SetWindowLongPtr(Handle, GWL_EXSTYLE, new IntPtr(ex));
            _ghostActiveNow = enable;
        }
        catch { }
    }

    private void UpdateHoverHud()
    {
        if (!Visible || _closing || IsDisposed) return;

        var pt = Cursor.Position;
        bool inside = Bounds.Contains(pt);
        bool inTopZone = inside && (pt.Y - Top) <= 38;
        var now = Environment.TickCount64;

        // Continuously keep PiP pinned above borderless / windowed games without stealing game focus
        if (_alwaysOnTop && (now - _lastTopmostPulseAt) >= 550)
        {
            _lastTopmostPulseAt = now;
            EnforceAlwaysOnTop();
        }

        // In Ghost Mode, video area lets game clicks pass right through, while hovering top 38px unlocks HUD
        if (_ghostMode)
        {
            SetClickThrough(!inTopZone);
        }

        if (inside && (!_ghostMode || inTopZone))
        {
            _lastMouseInsideAt = now;
            if (!_hudVisible)
            {
                _hudVisible = true;
                _topBar.Width = Width;
                _topBar.Visible = true;
                _topBar.BringToFront();
            }
        }
        else if (_hudVisible && (now - _lastMouseInsideAt) > 900)
        {
            _hudVisible = false;
            _topBar.Visible = false;
        }
    }

    public void ForceDispose()
    {
        _closing = true;
        _hoverTimer.Stop();
        _hoverTimer.Dispose();
        Close();
    }

    private void StopPlaybackAndHide()
    {
        _hoverTimer.Stop();
        _hudVisible = false;
        _topBar.Visible = false;
        Padding = Padding.Empty;
        Hide();
        try
        {
            if (_webReady && _web.CoreWebView2 != null)
            {
                _web.CoreWebView2.Navigate("about:blank");
                var core = _web.CoreWebView2;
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
        }
        catch { }
    }

    public async Task OpenYouTubePipAsync(string? url = null)
    {
        var target = string.IsNullOrWhiteSpace(url) ? "https://www.youtube.com/" : url;
        await OpenServicePipAsync("YouTube", target);
    }

    public async Task OpenServicePipAsync(string serviceName, string url)
    {
        _titleLbl.Text = $"▶ {serviceName} (PIP)";
        await EnsureAndNavigateAsync(url);
    }

    public async Task OpenStreamPipAsync(string itemId, string title, string kind, string? poster, string streamUrl, double startPos = 0)
    {
        _titleLbl.Text = $"▶ {title} (PIP)";
        var proxyBase = IptvStreamProxy.EnsureStarted();
        var q = $"https://lume.app/pip-player.html?id={Uri.EscapeDataString(itemId)}&title={Uri.EscapeDataString(title)}&kind={Uri.EscapeDataString(kind)}&poster={Uri.EscapeDataString(poster ?? "")}&url={Uri.EscapeDataString(streamUrl)}&pos={(int)Math.Max(0, startPos)}&proxy={Uri.EscapeDataString(proxyBase)}";
        await EnsureAndNavigateAsync(q);
    }

    private async Task EnsureAndNavigateAsync(string url)
    {
        _pendingUrl = url;
        if (!Visible) Show();
        TopMost = _alwaysOnTop;
        EnforceAlwaysOnTop(force: true);
        BringToFront();

        // Always launch in pure Infinity-Border mode (controls appear ONLY on mouse hover)
        _hudVisible = false;
        _topBar.Visible = false;
        Padding = Padding.Empty;
        _hoverTimer.Start();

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
                core.Settings.AreDefaultContextMenusEnabled = true;
                core.PermissionRequested += (_, e) =>
                {
                    e.State = CoreWebView2PermissionState.Allow;
                };

                if (Directory.Exists(_wwwrootDir))
                    core.SetVirtualHostNameToFolderMapping("lume.app", _wwwrootDir, CoreWebView2HostResourceAccessKind.Allow);

                await core.AddScriptToExecuteOnDocumentCreatedAsync(YouTubePipAutoCinemaScript);

                IptvStreamProxy.EnsureStarted();
                core.SourceChanged += async (_, _) =>
                {
                    try
                    {
                        await DetectPipServiceLoginAsync(core);
                        await core.ExecuteScriptAsync("window.__lumeSyncYtPip && window.__lumeSyncYtPip();");
                    }
                    catch { }
                };
                core.NavigationCompleted += async (_, _) =>
                {
                    try
                    {
                        ApplyPipVolume();
                        await DetectPipServiceLoginAsync(core);
                        await core.ExecuteScriptAsync("window.__lumeSyncYtPip && window.__lumeSyncYtPip();");
                    }
                    catch { }
                };
                _ = Task.Run(async () =>
                {
                    await Task.Delay(500);
                    if (!IsDisposed && IsHandleCreated)
                    {
                        BeginInvoke(async () =>
                        {
                            try
                            {
                                var all = await ScanAllSavedLoginsAsync(core);
                                foreach (var kv in all)
                                    if (kv.Value) OnServiceLoginChanged?.Invoke(kv.Key, true);
                            }
                            catch { }
                        });
                    }
                });
                core.NewWindowRequested += (_, e) =>
                {
                    // Keep streaming login/player links inside the PIP window
                    if (!string.IsNullOrWhiteSpace(e.Uri))
                    {
                        e.Handled = true;
                        core.Navigate(e.Uri);
                    }
                };

                core.WebMessageReceived += (_, args) =>
                {
                    try
                    {
                        var txt = args.TryGetWebMessageAsString();
                        using var doc = JsonDocument.Parse(txt);
                        var r = doc.RootElement;
                        if (r.TryGetProperty("type", out var tp) && tp.GetString() == "pip:progress")
                        {
                            OnWatchProgress?.Invoke(
                                r.TryGetProperty("id", out var idEl) ? idEl.GetString() ?? "" : "",
                                r.TryGetProperty("title", out var tEl) ? tEl.GetString() ?? "" : "",
                                r.TryGetProperty("kind", out var kEl) ? kEl.GetString() ?? "movie" : "movie",
                                r.TryGetProperty("poster", out var pEl) ? pEl.GetString() ?? "" : "",
                                r.TryGetProperty("url", out var uEl) ? uEl.GetString() ?? "" : "",
                                r.TryGetProperty("pos", out var posEl) && posEl.TryGetDouble(out var ps) ? ps : 0,
                                r.TryGetProperty("dur", out var durEl) && durEl.TryGetDouble(out var ds) ? ds : 0
                            );
                        }
                    }
                    catch { }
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

    private const string YouTubePipAutoCinemaScript = @"
(() => {
  try {
    if (!/(^|\.)youtube\.com$/i.test(location.hostname) || /^music\.youtube\.com$/i.test(location.hostname)) return;
    if (window.__lumeYtPipInstalled) { window.__lumeSyncYtPip && window.__lumeSyncYtPip(); return; }
    window.__lumeYtPipInstalled = true;

    const ensureStyle = () => {
      if (document.getElementById('lume-yt-pip-css')) return;
      const st = document.createElement('style');
      st.id = 'lume-yt-pip-css';
      st.textContent = `
        /* Sleek thin scrollbar while browsing YouTube Home/Search in PIP */
        ::-webkit-scrollbar { width: 6px !important; height: 6px !important; }
        ::-webkit-scrollbar-thumb { background: rgba(255,255,255,0.22) !important; border-radius: 99px !important; }
        ::-webkit-scrollbar-track { background: transparent !important; }

        /* Pure Video-Only Auto-Cinema Mode when playing /watch or /live inside LumeStation PIP */
        html.lume-yt-pip-watch,
        html.lume-yt-pip-watch body,
        html.lume-yt-pip-watch ytd-app {
          overflow: hidden !important;
          background: #000 !important;
          margin: 0 !important;
          padding: 0 !important;
          --ytd-toolbar-height: 0px !important;
          --ytd-masthead-height: 0px !important;
        }
        html.lume-yt-pip-watch #masthead-container,
        html.lume-yt-pip-watch ytd-masthead,
        html.lume-yt-pip-watch #guide,
        html.lume-yt-pip-watch tp-yt-app-drawer,
        html.lume-yt-pip-watch ytd-mini-guide-renderer,
        html.lume-yt-pip-watch #secondary,
        html.lume-yt-pip-watch #below,
        html.lume-yt-pip-watch #comments,
        html.lume-yt-pip-watch #related,
        html.lume-yt-pip-watch ytd-merch-shelf-renderer,
        html.lume-yt-pip-watch .ytp-ce-element,
        html.lume-yt-pip-watch ytd-watch-metadata {
          display: none !important;
          visibility: hidden !important;
        }
        html.lume-yt-pip-watch #page-manager,
        html.lume-yt-pip-watch ytd-watch-flexy,
        html.lume-yt-pip-watch #columns,
        html.lume-yt-pip-watch #primary,
        html.lume-yt-pip-watch #primary-inner,
        html.lume-yt-pip-watch #player,
        html.lume-yt-pip-watch #player-container-outer,
        html.lume-yt-pip-watch #player-container-inner,
        html.lume-yt-pip-watch #player-container,
        html.lume-yt-pip-watch ytd-player,
        html.lume-yt-pip-watch #ytd-player {
          margin: 0 !important;
          padding: 0 !important;
          transform: none !important;
          contain: none !important;
          overflow: visible !important;
        }
        html.lume-yt-pip-watch #movie_player {
          position: fixed !important;
          inset: 0 !important;
          width: 100vw !important;
          height: 100vh !important;
          max-width: 100vw !important;
          max-height: 100vh !important;
          z-index: 2147483000 !important;
          background: #000 !important;
        }
        html.lume-yt-pip-watch #movie_player .html5-video-container {
          position: fixed !important;
          inset: 0 !important;
          width: 100vw !important;
          height: 100vh !important;
        }
        html.lume-yt-pip-watch #movie_player video.html5-main-video {
          position: fixed !important;
          inset: 0 !important;
          left: 0 !important;
          top: 0 !important;
          width: 100vw !important;
          height: 100vh !important;
          object-fit: contain !important;
          background: #000 !important;
        }
        html.lume-yt-pip-watch #movie_player .ytp-chrome-bottom {
          left: 12px !important;
          width: calc(100vw - 24px) !important;
        }
      `;
      (document.head || document.documentElement).appendChild(st);
    };

    let lastWatchState = null;
    const syncState = () => {
      try {
        ensureStyle();
        const p = (location.pathname || '').toLowerCase();
        const isWatch = p === '/watch' || p.startsWith('/watch/') || p.startsWith('/live/');
        document.documentElement.classList.toggle('lume-yt-pip-watch', isWatch);
        if (isWatch !== lastWatchState) {
          lastWatchState = isWatch;
          if (isWatch) {
            window.scrollTo(0, 0);
            setTimeout(() => { try { window.dispatchEvent(new Event('resize')); } catch {} }, 120);
            setTimeout(() => { try { window.dispatchEvent(new Event('resize')); } catch {} }, 550);
          }
        }
      } catch {}
    };

    window.__lumeSyncYtPip = syncState;
    window.addEventListener('yt-navigate-finish', syncState, true);
    window.addEventListener('popstate', syncState, true);
    if (document.readyState === 'loading') {
      document.addEventListener('DOMContentLoaded', syncState, { once: true });
    }
    syncState();
    setInterval(syncState, 700);
  } catch {}
})();";

    /// <summary>
    /// Controls volume ONLY inside this PIP WebView2 window (YouTube, Netflix, Disney+, IPTV...),
    /// never touching Windows Master Volume or any running game's audio.
    /// </summary>
    private void ApplyPipVolume()
    {
        _muteBtn.Text = (_pipMuted || _pipVolume == 0) ? "🔇" : (_pipVolume < 45 ? "🔉" : "🔊");
        if (!_webReady || _web.CoreWebView2 == null || _closing || IsDisposed) return;
        try
        {
            _web.CoreWebView2.IsMuted = _pipMuted || _pipVolume == 0;
            var scalar = (_pipVolume / 100.0).ToString("0.00", System.Globalization.CultureInfo.InvariantCulture);
            _ = _web.CoreWebView2.ExecuteScriptAsync($@"
                (() => {{
                  window.__lumePipVol = {scalar};
                  document.querySelectorAll('video, audio').forEach(v => {{ v.volume = {scalar}; v.muted = {(_pipMuted ? "true" : "false")}; }});
                }})();");
        }
        catch { }
    }

    private void DragWindowMouseDown(object? sender, MouseEventArgs e)
    {
        if (e.Button == MouseButtons.Left && !_isFullscreen)
        {
            ReleaseCapture();
            SendMessage(Handle, WM_NCLBUTTONDOWN, HTCAPTION, 0);
        }
    }

    private void SetPresetSize(int w, int h)
    {
        if (_isFullscreen) ToggleFullscreen();
        var right = Right;
        var bottom = Bottom;
        Size = new Size(w, h);
        var wa = Screen.FromControl(this).WorkingArea;
        Location = new Point(Math.Clamp(right - w, wa.Left, wa.Right - w), Math.Clamp(bottom - h, wa.Top, wa.Bottom - h));
    }

    private void ResizeProportional(double factor)
    {
        if (_isFullscreen) ToggleFullscreen();
        int newW = Math.Clamp((int)Math.Round(Width * factor), 280, 1280);
        int newH = Math.Clamp((int)Math.Round(newW * 9.0 / 16.0), 160, 720);
        SetPresetSize(newW, newH);
    }

    private void ToggleFullscreen()
    {
        if (!_isFullscreen)
        {
            _restoreBounds = Bounds;
            Bounds = Screen.FromControl(this).Bounds;
            _isFullscreen = true;
        }
        else
        {
            Bounds = _restoreBounds.Width > 200 ? _restoreBounds : new Rectangle(200, 120, 528, 297);
            _isFullscreen = false;
        }
    }

    public static string? DetectServiceIdFromUrl(string? url)
    {
        var u = (url ?? "").ToLowerInvariant();
        if (u.Contains("netflix.com")) return "netflix";
        if (u.Contains("disneyplus.com")) return "disney";
        if (u.Contains("primevideo.com")) return "primevideo";
        if (u.Contains("max.com")) return "max";
        if (u.Contains("crunchyroll.com")) return "crunchyroll";
        if (u.Contains("globoplay.globo.com")) return "globoplay";
        if (u.Contains("tv.apple.com")) return "appletv";
        if (u.Contains("twitch.tv")) return "twitch";
        if (u.Contains("music.youtube.com")) return "ytmusic";
        if (u.Contains("youtube.com")) return "youtube";
        if (u.Contains("pluto.tv")) return "pluto";
        if (u.Contains("spotify.com")) return "spotify";
        if (u.Contains("bandcamp.com")) return "bandcamp";
        if (u.Contains("qobuz.com")) return "qobuz";
        return null;
    }

    public static readonly (string Id, string BaseUrl)[] AllLoginCheckServices =
    {
        ("netflix", "https://www.netflix.com"),
        ("disney", "https://www.disneyplus.com"),
        ("primevideo", "https://www.primevideo.com"),
        ("max", "https://play.max.com"),
        ("crunchyroll", "https://www.crunchyroll.com"),
        ("globoplay", "https://globoplay.globo.com"),
        ("appletv", "https://tv.apple.com"),
        ("twitch", "https://www.twitch.tv"),
        ("youtube", "https://www.youtube.com"),
        ("ytmusic", "https://music.youtube.com"),
        ("spotify", "https://open.spotify.com"),
        ("bandcamp", "https://bandcamp.com"),
        ("qobuz", "https://play.qobuz.com")
    };

    public static async Task<Dictionary<string, bool>> ScanAllSavedLoginsAsync(CoreWebView2 core)
    {
        var found = new Dictionary<string, bool>(StringComparer.OrdinalIgnoreCase);
        foreach (var (id, baseUrl) in AllLoginCheckServices)
        {
            try
            {
                if (await HasActiveLoginCookieAsync(core, id, baseUrl, ignoreUrlPathCheck: true))
                    found[id] = true;
            }
            catch { }
        }
        return found;
    }

    public static async Task<bool> HasActiveLoginCookieAsync(CoreWebView2 core, string serviceId, string currentUrl, bool ignoreUrlPathCheck = false)
    {
        try
        {
            var u = (currentUrl ?? "").ToLowerInvariant();
            if (!ignoreUrlPathCheck &&
                (u.Contains("/login") || u.Contains("/signin") || u.Contains("/sign-in") || u.Contains("/ap/signin") ||
                 u.Contains("accounts.google.") || u.Contains("login.globo.com") || u.Contains("/auth/")))
                return false;

            // SPA logged-in route detection (works even when a service stores tokens only in localStorage/IndexedDB!)
            if (!ignoreUrlPathCheck)
            {
                if (serviceId == "disney" && (u.Contains("disneyplus.com/home") || u.Contains("disneyplus.com/select-profile") || u.Contains("disneyplus.com/pt-br/home") || u.Contains("disneyplus.com/video/")))
                    return true;
                if (serviceId == "max" && (u.Contains("max.com/home") || u.Contains("max.com/profile") || u.Contains("max.com/video") || u.Contains("hbomax.com/")))
                    return true;
                if (serviceId == "netflix" && (u.Contains("netflix.com/browse") || u.Contains("netflix.com/watch")))
                    return true;
                if (serviceId == "crunchyroll" && (u.Contains("crunchyroll.com/discover") || u.Contains("crunchyroll.com/watch") || u.Contains("crunchyroll.com/pt-br/watch")))
                    return true;
                if (serviceId == "globoplay" && (u.Contains("globoplay.globo.com/v/") || u.Contains("globoplay.globo.com/agora-na-tv")))
                    return true;
            }

            var urisToCheck = serviceId switch
            {
                "netflix" => new[] { "https://www.netflix.com" },
                "disney" => new[] { "https://www.disneyplus.com", "https://disneyplus.com" },
                "primevideo" => new[] { "https://www.primevideo.com", "https://www.amazon.com.br", "https://www.amazon.com" },
                "max" => new[] { "https://play.max.com", "https://www.max.com", "https://play.hbomax.com" },
                "crunchyroll" => new[] { "https://www.crunchyroll.com", "https://sso.crunchyroll.com" },
                "globoplay" => new[] { "https://globoplay.globo.com", "https://www.globo.com", "https://login.globo.com" },
                "appletv" => new[] { "https://tv.apple.com", "https://idmsa.apple.com" },
                "twitch" => new[] { "https://www.twitch.tv" },
                "youtube" or "ytmusic" => new[] { "https://www.youtube.com", "https://music.youtube.com" },
                "spotify" => new[] { "https://open.spotify.com", "https://accounts.spotify.com" },
                "bandcamp" => new[] { "https://bandcamp.com" },
                "qobuz" => new[] { "https://play.qobuz.com", "https://www.qobuz.com" },
                _ => string.IsNullOrWhiteSpace(currentUrl) ? Array.Empty<string>() : new[] { currentUrl }
            };

            var cookies = new List<CoreWebView2Cookie>();
            foreach (var uri in urisToCheck)
            {
                try
                {
                    var batch = await core.CookieManager.GetCookiesAsync(uri);
                    if (batch != null) cookies.AddRange(batch);
                }
                catch { }
            }
            if (cookies.Count == 0) return false;

            bool HasAny(params string[] exactNames) =>
                cookies.Any(c => exactNames.Any(n => c.Name.Equals(n, StringComparison.OrdinalIgnoreCase)));
            bool HasLike(params string[] substrings) =>
                cookies.Any(c => substrings.Any(s => c.Name.Contains(s, StringComparison.OrdinalIgnoreCase)));

            return serviceId switch
            {
                "netflix" => HasAny("NetflixId", "SecureNetflixId"),
                "disney" => HasLike("token", "session", "bam", "dss", "auth", "swid", "blue"),
                "primevideo" => HasAny("at-main", "at-acbbr", "x-main", "sess-at-main", "sess-at-acbbr", "x-acbbr", "lc-acbbr") || HasLike("at-main", "at-acb"),
                "max" => HasAny("st", "session", "wbd_session") || HasLike("token", "auth", "session", "entitlement", "user"),
                "crunchyroll" => HasAny("etp_rt", "c_userid", "sess_id", "session_id") || HasLike("auth", "etp", "token"),
                "globoplay" => HasAny("GLBID", "glb_uid", "GLB_SID") || HasLike("glbid", "glb_uid", "hsid", "auth"),
                "appletv" => HasLike("media-user-token", "myacinfo", "itctx", "ds01", "acn01"),
                "twitch" => HasAny("auth-token", "twilight-user", "persistent", "login"),
                "youtube" or "ytmusic" => HasAny("SAPISID", "__Secure-3PAPISID", "LOGIN_INFO", "SID"),
                "spotify" => HasAny("sp_dc", "sp_key"),
                "bandcamp" => HasAny("identity"),
                "qobuz" => HasLike("token", "user", "session", "auth"),
                "pluto" => true,
                _ => cookies.Count >= 4
            };
        }
        catch
        {
            return false;
        }
    }

    private async Task DetectPipServiceLoginAsync(CoreWebView2 core)
    {
        var sid = DetectServiceIdFromUrl(core.Source);
        if (sid == null) return;
        if (await HasActiveLoginCookieAsync(core, sid, core.Source))
            OnServiceLoginChanged?.Invoke(sid, true);
    }

    protected override void WndProc(ref Message m)
    {
        if (m.Msg == WM_NCHITTEST && !_isFullscreen)
        {
            var pt = PointToClient(new Point(m.LParam.ToInt32() & 0xFFFF, (m.LParam.ToInt32() >> 16) & 0xFFFF));
            bool left = pt.X <= ResizeGrip;
            bool right = pt.X >= Width - ResizeGrip;
            bool top = pt.Y <= ResizeGrip;
            bool bottom = pt.Y >= Height - ResizeGrip;

            if (top && left) { m.Result = (IntPtr)HTTOPLEFT; return; }
            if (top && right) { m.Result = (IntPtr)HTTOPRIGHT; return; }
            if (bottom && left) { m.Result = (IntPtr)HTBOTTOMLEFT; return; }
            if (bottom && right) { m.Result = (IntPtr)HTBOTTOMRIGHT; return; }
            if (left) { m.Result = (IntPtr)HTLEFT; return; }
            if (right) { m.Result = (IntPtr)HTRIGHT; return; }
            if (top) { m.Result = (IntPtr)HTTOP; return; }
            if (bottom) { m.Result = (IntPtr)HTBOTTOM; return; }
        }
        base.WndProc(ref m);
    }
}
