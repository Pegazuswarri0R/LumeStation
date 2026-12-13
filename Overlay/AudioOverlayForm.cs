using System.Drawing.Drawing2D;
using System.Runtime.InteropServices;
using LumeConsole.Services;

namespace LumeConsole.Overlay;

/// <summary>
/// Square Crystal Album-Art Always-On-Top Transparent Floating Audio Overlay.
/// Features full-bleed square album cover with configurable transparency, smooth marquee scrolling
/// for long track/artist names, subtle luminous outer glow when inside LumeStation, playback/seek/volume
/// controls, one-click restore for background audio services (Spotify/YT Music/Bandcamp/Qobuz),
/// Ghost/Click-Through mode, Compact Pill mode, and zero focus stealing over games (WS_EX_NOACTIVATE).
/// </summary>
public sealed class AudioOverlayForm : Form
{
    [DllImport("user32.dll")]
    private static extern bool ShowWindow(IntPtr hWnd, int nCmdShow);
    [DllImport("user32.dll", SetLastError = true)]
    private static extern bool SetWindowPos(IntPtr hWnd, IntPtr hWndInsertAfter, int X, int Y, int cx, int cy, uint uFlags);
    [DllImport("user32.dll", EntryPoint = "GetWindowLongPtr")]
    private static extern IntPtr GetWindowLongPtr(IntPtr hWnd, int nIndex);
    [DllImport("user32.dll", EntryPoint = "SetWindowLongPtr")]
    private static extern IntPtr SetWindowLongPtr(IntPtr hWnd, int nIndex, IntPtr dwNewLong);

    private const int SW_SHOWNOACTIVATE = 4;
    private static readonly IntPtr HWND_TOPMOST = new(-1);
    private const uint SWP_NOSIZE = 0x0001;
    private const uint SWP_NOMOVE = 0x0002;
    private const uint SWP_NOACTIVATE = 0x0010;
    private const int GWL_EXSTYLE = -20;
    private const int WS_EX_TOPMOST = 0x00000008;
    private const int WS_EX_TRANSPARENT = 0x00000020;
    private const int WS_EX_TOOLWINDOW = 0x00000080;
    private const int WS_EX_NOACTIVATE = 0x08000000;
    private const int WM_MOUSEACTIVATE = 0x0021;
    private const int MA_NOACTIVATE = 3;

    // Extra padding around the square card so the ambient glow halo paints cleanly without clipping
    private const int GlowPad = 10;

    private readonly System.Windows.Forms.Timer _tickTimer = new() { Interval = 50 };
    private MediaSessionSnapshot _snap = new();
    private Image? _thumbImg;
    private string? _thumbSource;
    private Color _artGlowColor = Color.FromArgb(56, 189, 248);

    private double _idleOpacity = 0.68;
    private bool _compact;
    private bool _ghostMode;
    private bool _ghostApplied;
    private bool _insideLume = true;
    private bool _hasBgServiceWindow;
    private bool _hovered;
    private bool _draggingWin;
    private bool _draggingSeek;
    private bool _draggingVol;
    private Point _dragStartCursor;
    private Point _dragStartLoc;
    private long _lastTopmostAt;
    private long _lastLocalTickAt;
    private double _displayPos;
    private float _marqueeOffset;
    private float _artistMarqueeOffset;
    private int _glowPhase;
    private string _hoverBtn = "";

    // Hit-test rectangles
    private Rectangle _rCard;
    private Rectangle _rSourcePill, _rRestore, _rOpac, _rGhost, _rCompact, _rClose;
    private Rectangle _rPrev, _rPlay, _rNext;
    private Rectangle _rSeekBar, _rVolBar, _rMute;

    public event Action<string>? OnMediaCommand;
    public event Action<double>? OnSeekRequested;
    public event Action<int>? OnVolumeRequested;
    public event Action? OnCycleSessionRequested;
    public event Action? OnRestoreAudioServiceRequested;
    public event Action<int, int>? OnPositionChanged;
    public event Action<double, bool, bool>? OnOverlayStyleChanged;
    public event Action? OnOverlayHiddenByUser;

    public double IdleOpacity => _idleOpacity;
    public bool IsCompact => _compact;
    public bool IsGhostMode => _ghostMode;

    public AudioOverlayForm()
    {
        FormBorderStyle = FormBorderStyle.None;
        StartPosition = FormStartPosition.Manual;
        ShowInTaskbar = false;
        TopMost = true;
        DoubleBuffered = true;
        BackColor = Color.FromArgb(1, 2, 3);
        TransparencyKey = Color.FromArgb(1, 2, 3);
        Opacity = _idleOpacity;

        ApplySizeAndLayout(initial: true);

        _tickTimer.Tick += (_, _) => OnTick();
        _tickTimer.Start();
    }

    protected override bool ShowWithoutActivation => true;

    protected override CreateParams CreateParams
    {
        get
        {
            var cp = base.CreateParams;
            cp.ExStyle |= WS_EX_NOACTIVATE | WS_EX_TOOLWINDOW | WS_EX_TOPMOST;
            return cp;
        }
    }

    protected override void WndProc(ref Message m)
    {
        if (m.Msg == WM_MOUSEACTIVATE)
        {
            m.Result = (IntPtr)MA_NOACTIVATE;
            return;
        }
        base.WndProc(ref m);
    }

    public void SetContextState(bool insideLumeStation, bool hasBackgroundAudioWindow)
    {
        bool changed = (_insideLume != insideLumeStation) || (_hasBgServiceWindow != hasBackgroundAudioWindow);
        _insideLume = insideLumeStation;
        _hasBgServiceWindow = hasBackgroundAudioWindow;
        if (changed && Visible) Invalidate();
    }

    public void Configure(double opacity, bool compact, bool ghost, int x = -1, int y = -1)
    {
        _idleOpacity = Math.Clamp(opacity, 0.25, 0.96);
        _compact = compact;
        _ghostMode = ghost;
        if (!_ghostMode) ApplyClickThrough(false);

        ApplySizeAndLayout(initial: false);

        var wa = Screen.PrimaryScreen?.WorkingArea ?? new Rectangle(0, 0, 1920, 1080);
        if (x >= 0 && y >= 0)
        {
            Location = new Point(
                Math.Clamp(x, wa.Left, Math.Max(wa.Left, wa.Right - Width)),
                Math.Clamp(y, wa.Top, Math.Max(wa.Top, wa.Bottom - Height))
            );
        }
        else
        {
            SnapToCorner("br");
        }

        Opacity = _hovered && !_ghostMode ? Math.Min(0.96, _idleOpacity + 0.24) : _idleOpacity;
        Invalidate();
    }

    public void SnapToCorner(string corner)
    {
        var wa = Screen.PrimaryScreen?.WorkingArea ?? new Rectangle(0, 0, 1920, 1080);
        int margin = 16;
        int x = corner.EndsWith('l') ? wa.Left + margin : wa.Right - Width - margin;
        int y = corner.StartsWith('t') ? wa.Top + margin + 52 : wa.Bottom - Height - 76;
        Location = new Point(
            Math.Clamp(x, wa.Left, Math.Max(wa.Left, wa.Right - Width)),
            Math.Clamp(y, wa.Top, Math.Max(wa.Top, wa.Bottom - Height))
        );
    }

    public void ShowOverlay()
    {
        if (IsDisposed) return;
        if (!Visible)
            ShowWindow(Handle, SW_SHOWNOACTIVATE);
        EnforceTopMost();
        Invalidate();
    }

    public void HideOverlay()
    {
        if (IsDisposed) return;
        ApplyClickThrough(false);
        Hide();
    }

    public void UpdateSnapshot(MediaSessionSnapshot snap)
    {
        if (IsDisposed) return;
        bool trackChanged = !string.Equals(_snap.Title, snap?.Title, StringComparison.Ordinal);
        _snap = snap ?? new MediaSessionSnapshot();
        if (trackChanged)
        {
            _marqueeOffset = 0;
            _artistMarqueeOffset = 0;
        }
        if (!_draggingSeek)
            _displayPos = _snap.PositionSec;
        _lastLocalTickAt = Environment.TickCount64;

        if (_snap.ThumbnailDataUrl != _thumbSource)
        {
            _thumbSource = _snap.ThumbnailDataUrl;
            _thumbImg?.Dispose();
            _thumbImg = DecodeDataUrl(_thumbSource);
            _artGlowColor = ExtractDominantAccent(_thumbImg, GetServiceAccent());
        }

        if (Visible) Invalidate();
    }

    private void ApplySizeAndLayout(bool initial)
    {
        var prevRight = Right;
        var prevBottom = Bottom;
        Size = _compact ? new Size(292 + GlowPad * 2, 48 + GlowPad * 2) : new Size(236 + GlowPad * 2, 236 + GlowPad * 2);

        if (initial)
        {
            SnapToCorner("br");
        }
        else if (prevRight > 0 && prevBottom > 0)
        {
            var wa = Screen.PrimaryScreen?.WorkingArea ?? new Rectangle(0, 0, 1920, 1080);
            Location = new Point(
                Math.Clamp(prevRight - Width, wa.Left, Math.Max(wa.Left, wa.Right - Width)),
                Math.Clamp(prevBottom - Height, wa.Top, Math.Max(wa.Top, wa.Bottom - Height))
            );
        }
        ComputeHitRects();
    }

    private void ComputeHitRects()
    {
        _rCard = new Rectangle(GlowPad, GlowPad, Width - GlowPad * 2, Height - GlowPad * 2);
        int l = _rCard.Left;
        int t = _rCard.Top;
        int w = _rCard.Width;
        int h = _rCard.Height;

        if (_compact)
        {
            int cy = t + h / 2;
            _rClose = new Rectangle(l + w - 26, cy - 10, 20, 20);
            _rCompact = new Rectangle(l + w - 48, cy - 10, 20, 20);
            _rRestore = new Rectangle(l + w - 70, cy - 10, 20, 20);
            _rNext = new Rectangle(l + w - 98, cy - 13, 26, 26);
            _rPlay = new Rectangle(l + w - 128, cy - 14, 28, 28);
            _rPrev = new Rectangle(l + w - 156, cy - 13, 26, 26);
            _rSourcePill = Rectangle.Empty;
            _rOpac = Rectangle.Empty;
            _rGhost = Rectangle.Empty;
            _rSeekBar = Rectangle.Empty;
            _rVolBar = Rectangle.Empty;
            _rMute = Rectangle.Empty;
        }
        else
        {
            // Top bar inside square card
            _rSourcePill = new Rectangle(l + 10, t + 10, 96, 22);
            _rClose = new Rectangle(l + w - 28, t + 10, 20, 20);
            _rCompact = new Rectangle(l + w - 50, t + 10, 20, 20);
            _rGhost = new Rectangle(l + w - 72, t + 10, 20, 20);
            _rOpac = new Rectangle(l + w - 94, t + 10, 20, 20);
            _rRestore = new Rectangle(l + w - 116, t + 10, 20, 20);

            // Centered playback buttons over lower-mid glass
            int cx = l + w / 2;
            int btnY = t + h - 86;
            _rPlay = new Rectangle(cx - 19, btnY - 3, 38, 38);
            _rPrev = new Rectangle(cx - 56, btnY + 1, 30, 30);
            _rNext = new Rectangle(cx + 26, btnY + 1, 30, 30);

            // Progress bar & Volume bar near bottom edge
            _rSeekBar = new Rectangle(l + 40, t + h - 42, w - 80, 12);
            _rMute = new Rectangle(l + 10, t + h - 25, 22, 18);
            _rVolBar = new Rectangle(l + 36, t + h - 22, w - 74, 12);
        }
    }

    private void OnTick()
    {
        if (!Visible || IsDisposed) return;

        var now = Environment.TickCount64;
        bool needsRepaint = false;

        if (now - _lastTopmostAt >= 550)
        {
            _lastTopmostAt = now;
            EnforceTopMost();
        }

        // Smooth marquee scroll & gentle LumeStation ambient glow pulse
        if (_snap.HasSession)
        {
            _marqueeOffset += 1.05f;
            _artistMarqueeOffset += 0.85f;
            needsRepaint = true;
        }
        if (_insideLume)
        {
            _glowPhase = (_glowPhase + 2) % 360;
            if ((_glowPhase % 4) == 0) needsRepaint = true;
        }

        // Smooth local timeline interpolation
        if (_snap.HasSession && _snap.IsPlaying && _snap.DurationSec > 0 && !_draggingSeek)
        {
            double dt = (now - _lastLocalTickAt) / 1000.0;
            if (dt >= 0.9)
            {
                _lastLocalTickAt = now;
                _displayPos = Math.Min(_snap.DurationSec, _displayPos + dt);
                needsRepaint = true;
            }
        }

        // Global cursor check for Hover & Ghost Mode unlock corner
        var pt = Cursor.Position;
        bool inside = Bounds.Contains(pt);
        bool inUnlockZone = inside && (pt.Y - Top) <= (GlowPad + 34);

        if (_ghostMode)
        {
            ApplyClickThrough(!inUnlockZone);
        }

        bool effectiveHover = inside && (!_ghostMode || inUnlockZone);
        if (effectiveHover != _hovered)
        {
            _hovered = effectiveHover;
            Opacity = _hovered ? Math.Min(0.96, _idleOpacity + 0.24) : _idleOpacity;
            if (!_hovered) _hoverBtn = "";
            needsRepaint = true;
        }

        if (needsRepaint) Invalidate();
    }

    private void EnforceTopMost()
    {
        if (!Visible || IsDisposed || !IsHandleCreated) return;
        try
        {
            SetWindowPos(Handle, HWND_TOPMOST, 0, 0, 0, 0, SWP_NOMOVE | SWP_NOSIZE | SWP_NOACTIVATE);
        }
        catch { }
    }

    private void ApplyClickThrough(bool enable)
    {
        if (_ghostApplied == enable || IsDisposed || !IsHandleCreated) return;
        try
        {
            var ex = GetWindowLongPtr(Handle, GWL_EXSTYLE).ToInt64();
            ex = enable ? (ex | WS_EX_TRANSPARENT) : (ex & ~WS_EX_TRANSPARENT);
            SetWindowLongPtr(Handle, GWL_EXSTYLE, new IntPtr(ex));
            _ghostApplied = enable;
        }
        catch { }
    }

    protected override void OnMouseDown(MouseEventArgs e)
    {
        base.OnMouseDown(e);
        if (e.Button != MouseButtons.Left) return;

        var p = e.Location;
        if (_rPrev.Contains(p)) { OnMediaCommand?.Invoke("prev"); return; }
        if (_rPlay.Contains(p)) { OnMediaCommand?.Invoke("playpause"); return; }
        if (_rNext.Contains(p)) { OnMediaCommand?.Invoke("next"); return; }
        if (_rMute.Contains(p)) { OnMediaCommand?.Invoke("mute"); return; }
        if (_rRestore.Contains(p))
        {
            OnRestoreAudioServiceRequested?.Invoke();
            return;
        }
        if (_rClose.Contains(p))
        {
            HideOverlay();
            OnOverlayHiddenByUser?.Invoke();
            return;
        }
        if (_rCompact.Contains(p))
        {
            _compact = !_compact;
            ApplySizeAndLayout(initial: false);
            OnOverlayStyleChanged?.Invoke(_idleOpacity, _compact, _ghostMode);
            Invalidate();
            return;
        }
        if (_rOpac.Contains(p))
        {
            _idleOpacity = _idleOpacity switch
            {
                <= 0.42 => 0.62,
                <= 0.68 => 0.80,
                <= 0.86 => 0.94,
                _ => 0.36
            };
            Opacity = _hovered ? Math.Min(0.96, _idleOpacity + 0.16) : _idleOpacity;
            OnOverlayStyleChanged?.Invoke(_idleOpacity, _compact, _ghostMode);
            Invalidate();
            return;
        }
        if (_rGhost.Contains(p))
        {
            _ghostMode = !_ghostMode;
            if (!_ghostMode) ApplyClickThrough(false);
            OnOverlayStyleChanged?.Invoke(_idleOpacity, _compact, _ghostMode);
            Invalidate();
            return;
        }
        if (!_compact && _rSeekBar.Contains(p) && _snap.HasSession && _snap.DurationSec > 1)
        {
            _draggingSeek = true;
            UpdateSeekFromX(p.X, commit: false);
            return;
        }
        if (!_compact && _rVolBar.Contains(p))
        {
            _draggingVol = true;
            UpdateVolFromX(p.X);
            return;
        }
        if (!_compact && _snap.HasSession && _rSourcePill.Contains(p))
        {
            if (_hasBgServiceWindow)
                OnRestoreAudioServiceRequested?.Invoke();
            else
                OnCycleSessionRequested?.Invoke();
            return;
        }

        // Smooth drag anywhere on the card
        _draggingWin = true;
        _dragStartCursor = Cursor.Position;
        _dragStartLoc = Location;
    }

    protected override void OnMouseMove(MouseEventArgs e)
    {
        base.OnMouseMove(e);
        if (_draggingWin)
        {
            var cur = Cursor.Position;
            var wa = Screen.FromPoint(cur).WorkingArea;
            int nx = Math.Clamp(_dragStartLoc.X + (cur.X - _dragStartCursor.X), wa.Left, Math.Max(wa.Left, wa.Right - Width));
            int ny = Math.Clamp(_dragStartLoc.Y + (cur.Y - _dragStartCursor.Y), wa.Top, Math.Max(wa.Top, wa.Bottom - Height));
            Location = new Point(nx, ny);
            return;
        }
        if (_draggingSeek) { UpdateSeekFromX(e.X, commit: false); return; }
        if (_draggingVol) { UpdateVolFromX(e.X); return; }

        var p = e.Location;
        string hb =
            _rPrev.Contains(p) ? "prev" :
            _rPlay.Contains(p) ? "play" :
            _rNext.Contains(p) ? "next" :
            _rRestore.Contains(p) ? "restore" :
            _rCompact.Contains(p) ? "compact" :
            _rOpac.Contains(p) ? "opac" :
            _rGhost.Contains(p) ? "ghost" :
            _rClose.Contains(p) ? "close" :
            _rMute.Contains(p) ? "mute" :
            (_snap.HasSession && _rSourcePill.Contains(p)) ? "pill" : "";

        Cursor = (hb != "" || _rSeekBar.Contains(p) || _rVolBar.Contains(p)) ? Cursors.Hand : Cursors.SizeAll;
        if (hb != _hoverBtn)
        {
            _hoverBtn = hb;
            Invalidate();
        }
    }

    protected override void OnMouseUp(MouseEventArgs e)
    {
        base.OnMouseUp(e);
        if (_draggingWin)
        {
            _draggingWin = false;
            OnPositionChanged?.Invoke(Location.X, Location.Y);
        }
        if (_draggingSeek)
        {
            _draggingSeek = false;
            UpdateSeekFromX(e.X, commit: true);
        }
        if (_draggingVol) _draggingVol = false;
    }

    protected override void OnMouseDoubleClick(MouseEventArgs e)
    {
        base.OnMouseDoubleClick(e);
        if (_rPrev.Contains(e.Location) || _rPlay.Contains(e.Location) || _rNext.Contains(e.Location)) return;
        // Double-click restores background audio service window if open, else resets position
        if (_hasBgServiceWindow)
            OnRestoreAudioServiceRequested?.Invoke();
        else
        {
            SnapToCorner("br");
            OnPositionChanged?.Invoke(Location.X, Location.Y);
        }
    }

    private void UpdateSeekFromX(int x, bool commit)
    {
        if (_rSeekBar.Width <= 0 || _snap.DurationSec <= 1) return;
        double ratio = Math.Clamp((x - _rSeekBar.Left) / (double)_rSeekBar.Width, 0, 1);
        _displayPos = ratio * _snap.DurationSec;
        Invalidate();
        if (commit) OnSeekRequested?.Invoke(_displayPos);
    }

    private void UpdateVolFromX(int x)
    {
        if (_rVolBar.Width <= 0) return;
        double ratio = Math.Clamp((x - _rVolBar.Left) / (double)_rVolBar.Width, 0, 1);
        int pct = (int)Math.Round(ratio * 100);
        _snap.VolumePercent = pct;
        if (pct > 0) _snap.IsMuted = false;
        Invalidate();
        OnVolumeRequested?.Invoke(pct);
    }

    private Color GetServiceAccent() => _snap.SourceKind switch
    {
        "spotify" => Color.FromArgb(29, 185, 84),
        "ytmusic" => Color.FromArgb(248, 82, 92),
        "bandcamp" => Color.FromArgb(29, 160, 195),
        "qobuz" => Color.FromArgb(96, 165, 250),
        "local" => Color.FromArgb(167, 139, 250),
        _ => Color.FromArgb(56, 189, 248)
    };

    protected override void OnPaint(PaintEventArgs e)
    {
        var g = e.Graphics;
        g.SmoothingMode = SmoothingMode.AntiAlias;
        g.InterpolationMode = InterpolationMode.HighQualityBicubic;
        g.TextRenderingHint = System.Drawing.Text.TextRenderingHint.ClearTypeGridFit;

        Color accent = GetServiceAccent();
        Color glowColor = _thumbImg != null ? _artGlowColor : accent;
        int radius = _compact ? 22 : 22;

        // Subtle luminous outer light halo when inside LumeStation!
        if (_insideLume)
        {
            double pulse = 0.72 + 0.28 * Math.Sin(_glowPhase * Math.PI / 180.0);
            for (int ring = 4; ring >= 1; ring--)
            {
                int inflate = ring * 2;
                var gr = Rectangle.Inflate(_rCard, inflate, inflate);
                using var gp = RoundedRect(gr, radius + inflate);
                int alpha = (int)Math.Clamp((48 - ring * 9) * pulse, 8, 52);
                using var gPen = new Pen(Color.FromArgb(alpha, glowColor), 2.4f);
                g.DrawPath(gPen, gp);
            }
        }

        using var cardPath = RoundedRect(_rCard, radius);

        if (_compact)
        {
            PaintCompact(g, cardPath, accent);
            return;
        }

        // 1) Square Full-Bleed Album Cover Art (or sleek dark crystal gradient when idle)
        var savedClip = g.Save();
        g.SetClip(cardPath);

        if (_thumbImg != null && _snap.HasSession)
        {
            // Cover-fit crop to square
            float imgRatio = (float)_thumbImg.Width / Math.Max(1, _thumbImg.Height);
            RectangleF dst = _rCard;
            if (imgRatio > 1f)
            {
                float newW = _rCard.Height * imgRatio;
                dst = new RectangleF(_rCard.Left - (newW - _rCard.Width) / 2f, _rCard.Top, newW, _rCard.Height);
            }
            else if (imgRatio < 1f)
            {
                float newH = _rCard.Width / Math.Max(0.1f, imgRatio);
                dst = new RectangleF(_rCard.Left, _rCard.Top - (newH - _rCard.Height) / 2f, _rCard.Width, newH);
            }
            g.DrawImage(_thumbImg, dst);

            // Top vignette for icons + smooth dark bottom glass scrim for marquee text & controls
            using (var topGrad = new LinearGradientBrush(
                new Rectangle(_rCard.Left, _rCard.Top, _rCard.Width, 56),
                Color.FromArgb(175, 8, 11, 18), Color.FromArgb(0, 8, 11, 18), 90f))
            {
                g.FillRectangle(topGrad, _rCard.Left, _rCard.Top, _rCard.Width, 56);
            }
            using (var botGrad = new LinearGradientBrush(
                new Rectangle(_rCard.Left, _rCard.Top + 64, _rCard.Width, _rCard.Height - 64),
                Color.FromArgb(15, 8, 11, 18), Color.FromArgb(242, 8, 11, 18), 90f))
            {
                g.FillRectangle(botGrad, _rCard.Left, _rCard.Top + 64, _rCard.Width, _rCard.Height - 64);
            }
        }
        else
        {
            using (var bg = new LinearGradientBrush(_rCard, Color.FromArgb(238, 14, 20, 34), Color.FromArgb(246, 8, 12, 22), 135f))
                g.FillRectangle(bg, _rCard);

            // Center subtle music emblem when idle or local track without cover
            var icoRect = new Rectangle(_rCard.Left + _rCard.Width / 2 - 28, _rCard.Top + 34, 56, 56);
            using (var icoBg = new SolidBrush(Color.FromArgb(32, accent)))
                g.FillEllipse(icoBg, icoRect);
            using var icoPen = new Pen(Color.FromArgb(95, accent), 1.4f);
            g.DrawEllipse(icoPen, icoRect);
            using var icoFont = new Font("Segoe UI Symbol", 22f, FontStyle.Bold);
            using var icoBrush = new SolidBrush(accent);
            var sfC = new StringFormat { Alignment = StringAlignment.Center, LineAlignment = StringAlignment.Center };
            g.DrawString("♪", icoFont, icoBrush, icoRect, sfC);
        }

        // 2) Top Strip: Clean 1-line Service Pill (ONLY when active!) + Utility Mini-Icons
        using var fTiny = new Font("Segoe UI", 7.0f, FontStyle.Bold);
        using var fTitle = new Font("Segoe UI", 10.0f, FontStyle.Bold);
        using var fArtist = new Font("Segoe UI", 8.2f, FontStyle.Regular);
        using var fTime = new Font("Segoe UI", 7.0f, FontStyle.Bold);

        if (_snap.HasSession)
        {
            var srcTxt = (_snap.SourceName ?? "Áudio").ToUpperInvariant();
            var sz = g.MeasureString(srcTxt, fTiny);
            int pw = Math.Min(104, (int)sz.Width + 14);
            _rSourcePill = new Rectangle(_rCard.Left + 10, _rCard.Top + 10, pw, 20);
            using var pp = RoundedRect(_rSourcePill, 10);
            using var pBg = new SolidBrush(Color.FromArgb(_hoverBtn == "pill" ? 210 : 165, 10, 14, 24));
            using var pPen = new Pen(Color.FromArgb(190, accent), 1.1f);
            g.FillPath(pBg, pp);
            g.DrawPath(pPen, pp);
            using var pFg = new SolidBrush(Color.White);
            var sfP = new StringFormat { Alignment = StringAlignment.Center, LineAlignment = StringAlignment.Center };
            g.DrawString(srcTxt, fTiny, pFg, _rSourcePill, sfP);
        }

        // Utility buttons (always subtle, crisp on hover)
        DrawMiniIcon(g, _rRestore, "↗", _hoverBtn == "restore", _hasBgServiceWindow);
        DrawMiniIcon(g, _rOpac, "◐", _hoverBtn == "opac", false);
        DrawMiniIcon(g, _rGhost, "◎", _hoverBtn == "ghost", _ghostMode);
        DrawMiniIcon(g, _rCompact, "▾", _hoverBtn == "compact", false);
        DrawMiniIcon(g, _rClose, "✕", _hoverBtn == "close", false);

        // 3) Marquee Track Title & Artist (NO service names when idle!)
        string title = _snap.HasSession
            ? (string.IsNullOrWhiteSpace(_snap.Title) ? "Reproduzindo" : _snap.Title)
            : "Sem reprodução";
        string artist = _snap.HasSession
            ? (string.IsNullOrWhiteSpace(_snap.Artist) ? (_snap.IsPlaying ? "Tocando agora" : "Pausado") : _snap.Artist)
            : "Arraste · F5 · F6 · F7";

        var titleClip = new Rectangle(_rCard.Left + 12, _rCard.Bottom - 134, _rCard.Width - 24, 22);
        var artistClip = new Rectangle(_rCard.Left + 12, _rCard.Bottom - 113, _rCard.Width - 24, 18);

        DrawMarqueeText(g, title, fTitle, Color.White, titleClip, _marqueeOffset, centerIfFits: true);
        DrawMarqueeText(g, artist, fArtist, Color.FromArgb(204, 214, 230), artistClip, _artistMarqueeOffset, centerIfFits: true);

        // 4) Playback buttons (Prev / Play-Pause / Next)
        DrawCircleBtn(g, _rPrev, "⏮", accent, filled: false, hovered: _hoverBtn == "prev");
        DrawCircleBtn(g, _rPlay, _snap.IsPlaying ? "⏸" : "▶", accent, filled: true, hovered: _hoverBtn == "play");
        DrawCircleBtn(g, _rNext, "⏭", accent, filled: false, hovered: _hoverBtn == "next");

        // 5) Seek bar
        double dur = Math.Max(0, _snap.DurationSec);
        double pos = Math.Clamp(_displayPos, 0, Math.Max(dur, 0));
        double seekRatio = dur > 0 ? pos / dur : 0;

        using var dimBrush = new SolidBrush(Color.FromArgb(196, 208, 224));
        g.DrawString(FormatTime(pos), fTime, dimBrush, _rCard.Left + 10, _rSeekBar.Top - 1);
        g.DrawString(FormatTime(dur), fTime, dimBrush, _rCard.Right - 36, _rSeekBar.Top - 1);
        DrawSlider(g, _rSeekBar, seekRatio, accent);

        // 6) Volume bar
        string volIcon = (_snap.IsMuted || _snap.VolumePercent == 0) ? "🔇" : (_snap.VolumePercent < 45 ? "🔉" : "🔊");
        using var fVolIco = new Font("Segoe UI Emoji", 8.0f);
        using var volBrush = new SolidBrush(_hoverBtn == "mute" ? Color.White : Color.FromArgb(204, 216, 232));
        g.DrawString(volIcon, fVolIco, volBrush, _rMute.X, _rMute.Y);

        double volRatio = _snap.IsMuted ? 0 : Math.Clamp(_snap.VolumePercent / 100.0, 0, 1);
        DrawSlider(g, _rVolBar, volRatio, accent);
        g.DrawString(_snap.IsMuted ? "0%" : $"{_snap.VolumePercent}%", fTime, dimBrush, _rCard.Right - 34, _rVolBar.Top - 1);

        g.Restore(savedClip);

        // Crisp crystal glass border around the square
        using (var borderPen = new Pen(Color.FromArgb(_insideLume ? 165 : 90, glowColor), 1.4f))
            g.DrawPath(borderPen, cardPath);
        using (var innerShine = new Pen(Color.FromArgb(65, 255, 255, 255), 0.9f))
        {
            using var ip = RoundedRect(Rectangle.Inflate(_rCard, -1, -1), radius - 1);
            g.DrawPath(innerShine, ip);
        }
    }

    private void PaintCompact(Graphics g, GraphicsPath cardPath, Color accent)
    {
        using (var bg = new LinearGradientBrush(_rCard, Color.FromArgb(236, 10, 14, 24), Color.FromArgb(242, 16, 22, 36), 35f))
            g.FillPath(bg, cardPath);

        // Tiny square album art on left
        var miniArt = new Rectangle(_rCard.Left + 8, _rCard.Top + 8, 32, 32);
        using (var mp = RoundedRect(miniArt, 8))
        {
            if (_thumbImg != null && _snap.HasSession)
            {
                var st = g.Save();
                g.SetClip(mp);
                g.DrawImage(_thumbImg, miniArt);
                g.Restore(st);
            }
            else
            {
                using var ab = new SolidBrush(Color.FromArgb(44, accent));
                g.FillPath(ab, mp);
                using var f = new Font("Segoe UI Symbol", 11f, FontStyle.Bold);
                using var fg = new SolidBrush(accent);
                var sf = new StringFormat { Alignment = StringAlignment.Center, LineAlignment = StringAlignment.Center };
                g.DrawString("♪", f, fg, miniArt, sf);
            }
        }

        string title = _snap.HasSession
            ? (string.IsNullOrWhiteSpace(_snap.Title) ? "Reproduzindo" : _snap.Title)
            : "Sem reprodução";
        using var fTitle = new Font("Segoe UI", 8.6f, FontStyle.Bold);
        var textClip = new Rectangle(_rCard.Left + 46, _rCard.Top + 12, _rPrev.Left - (_rCard.Left + 52), 24);
        DrawMarqueeText(g, title, fTitle, Color.White, textClip, _marqueeOffset, centerIfFits: false);

        DrawCircleBtn(g, _rPrev, "⏮", accent, filled: false, hovered: _hoverBtn == "prev");
        DrawCircleBtn(g, _rPlay, _snap.IsPlaying ? "⏸" : "▶", accent, filled: true, hovered: _hoverBtn == "play");
        DrawCircleBtn(g, _rNext, "⏭", accent, filled: false, hovered: _hoverBtn == "next");
        DrawMiniIcon(g, _rRestore, "↗", _hoverBtn == "restore", _hasBgServiceWindow);
        DrawMiniIcon(g, _rCompact, "▴", _hoverBtn == "compact", false);
        DrawMiniIcon(g, _rClose, "✕", _hoverBtn == "close", false);

        using var borderPen = new Pen(Color.FromArgb(120, accent), 1.2f);
        g.DrawPath(borderPen, cardPath);
    }

    private static void DrawMarqueeText(Graphics g, string text, Font font, Color color, Rectangle clip, float offset, bool centerIfFits)
    {
        if (string.IsNullOrEmpty(text)) return;
        var st = g.Save();
        g.SetClip(clip);

        var sfMeasure = StringFormat.GenericTypographic;
        float textW = g.MeasureString(text, font, 2000, sfMeasure).Width;
        using var brush = new SolidBrush(color);

        if (textW <= clip.Width)
        {
            float x = centerIfFits ? clip.Left + (clip.Width - textW) / 2f : clip.Left;
            g.DrawString(text, font, brush, x, clip.Top, sfMeasure);
        }
        else
        {
            const float gap = 42f;
            float span = textW + gap;
            float shift = offset % span;
            float x1 = clip.Left - shift;
            float x2 = x1 + span;
            g.DrawString(text, font, brush, x1, clip.Top, sfMeasure);
            g.DrawString(text, font, brush, x2, clip.Top, sfMeasure);
        }

        g.Restore(st);
    }

    private static void DrawCircleBtn(Graphics g, Rectangle r, string glyph, Color accent, bool filled, bool hovered)
    {
        using var bg = new SolidBrush(filled
            ? (hovered ? ControlPaint.Light(accent, 0.16f) : accent)
            : Color.FromArgb(hovered ? 120 : 75, 10, 14, 24));
        g.FillEllipse(bg, r);
        using (var pen = new Pen(Color.FromArgb(filled ? 140 : (hovered ? 160 : 90), Color.White), 1.1f))
            g.DrawEllipse(pen, r);

        using var f = new Font("Segoe UI Symbol", filled ? 11.5f : 8.8f, FontStyle.Bold);
        using var fg = new SolidBrush(filled ? Color.FromArgb(8, 14, 24) : Color.White);
        var sf = new StringFormat { Alignment = StringAlignment.Center, LineAlignment = StringAlignment.Center };
        g.DrawString(glyph, f, fg, r, sf);
    }

    private static void DrawMiniIcon(Graphics g, Rectangle r, string glyph, bool hovered, bool active)
    {
        if (r.IsEmpty) return;
        using var bg = new SolidBrush(active
            ? Color.FromArgb(165, 16, 185, 129)
            : Color.FromArgb(hovered ? 185 : 115, 10, 14, 24));
        g.FillEllipse(bg, r);
        using var f = new Font("Segoe UI Symbol", 7.8f, FontStyle.Bold);
        using var fg = new SolidBrush(active || hovered ? Color.White : Color.FromArgb(200, 212, 228));
        var sf = new StringFormat { Alignment = StringAlignment.Center, LineAlignment = StringAlignment.Center };
        g.DrawString(glyph, f, fg, r, sf);
    }

    private static void DrawSlider(Graphics g, Rectangle r, double ratio, Color accent)
    {
        int cy = r.Top + r.Height / 2;
        var track = new Rectangle(r.Left, cy - 2, r.Width, 4);
        using (var tPath = RoundedRect(track, 2))
        using (var tBg = new SolidBrush(Color.FromArgb(72, 255, 255, 255)))
            g.FillPath(tBg, tPath);

        int fillW = Math.Max(0, (int)Math.Round(r.Width * Math.Clamp(ratio, 0, 1)));
        if (fillW > 2)
        {
            var fill = new Rectangle(r.Left, cy - 2, fillW, 4);
            using var fPath = RoundedRect(fill, 2);
            using var fBg = new SolidBrush(accent);
            g.FillPath(fBg, fPath);
        }

        int kx = Math.Clamp(r.Left + fillW, r.Left + 4, r.Right - 4);
        var knob = new Rectangle(kx - 4, cy - 4, 8, 8);
        using var kb = new SolidBrush(Color.White);
        using var kp = new Pen(accent, 1.6f);
        g.FillEllipse(kb, knob);
        g.DrawEllipse(kp, knob);
    }

    private static Color ExtractDominantAccent(Image? img, Color fallback)
    {
        if (img == null) return fallback;
        try
        {
            using var bmp = new Bitmap(img, new Size(16, 16));
            long rSum = 0, gSum = 0, bSum = 0, count = 0;
            for (int y = 0; y < 16; y++)
            {
                for (int x = 0; x < 16; x++)
                {
                    var c = bmp.GetPixel(x, y);
                    int max = Math.Max(c.R, Math.Max(c.G, c.B));
                    int min = Math.Min(c.R, Math.Min(c.G, c.B));
                    if (max < 45 || (max - min) < 22) continue;
                    rSum += c.R; gSum += c.G; bSum += c.B; count++;
                }
            }
            if (count == 0) return fallback;
            int r = (int)Math.Clamp(rSum / count * 1.15, 50, 255);
            int g = (int)Math.Clamp(gSum / count * 1.15, 50, 255);
            int b = (int)Math.Clamp(bSum / count * 1.15, 50, 255);
            return Color.FromArgb(r, g, b);
        }
        catch { return fallback; }
    }

    private static string FormatTime(double sec)
    {
        if (sec <= 0 || double.IsNaN(sec) || double.IsInfinity(sec)) return "0:00";
        int total = (int)Math.Floor(sec);
        return $"{total / 60}:{total % 60:00}";
    }

    private static Image? DecodeDataUrl(string? dataUrl)
    {
        if (string.IsNullOrWhiteSpace(dataUrl)) return null;
        try
        {
            int comma = dataUrl.IndexOf(',');
            if (comma < 0) return null;
            var bytes = Convert.FromBase64String(dataUrl[(comma + 1)..]);
            using var ms = new MemoryStream(bytes);
            using var tmp = Image.FromStream(ms);
            return new Bitmap(tmp);
        }
        catch { return null; }
    }

    private static GraphicsPath RoundedRect(Rectangle bounds, int radius)
    {
        int d = Math.Max(2, radius * 2);
        var path = new GraphicsPath();
        path.AddArc(bounds.X, bounds.Y, d, d, 180, 90);
        path.AddArc(bounds.Right - d, bounds.Y, d, d, 270, 90);
        path.AddArc(bounds.Right - d, bounds.Bottom - d, d, d, 0, 90);
        path.AddArc(bounds.X, bounds.Bottom - d, d, d, 90, 90);
        path.CloseFigure();
        return path;
    }

    protected override void Dispose(bool disposing)
    {
        if (disposing)
        {
            _tickTimer.Stop();
            _tickTimer.Dispose();
            _thumbImg?.Dispose();
        }
        base.Dispose(disposing);
    }
}
