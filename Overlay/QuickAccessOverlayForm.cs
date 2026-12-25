using System.Drawing.Drawing2D;
using System.Runtime.InteropServices;

namespace LumeConsole.Overlay;

public sealed class QuickAccessTileState
{
    public string ActionId { get; set; } = "";
    public string Icon { get; set; } = "⚡";
    public string Title { get; set; } = "";
    public string SubLabel { get; set; } = "";
    public string Shortcut { get; set; } = "";
    public bool Active { get; set; }
    public bool Danger { get; set; }
    public Color Accent { get; set; } = Color.FromArgb(56, 189, 248);
}

public sealed class QuickAccessSnapshot
{
    public string RunningGameName { get; set; } = "";
    public bool HasRunningGame { get; set; }
    public bool GameSuspended { get; set; }
    public bool IsLive { get; set; }
    public string LiveTimer { get; set; } = "";
    public bool IsRecording { get; set; }
    public string RecTimer { get; set; } = "";
    public bool GameModeActive { get; set; }
    public bool FpsOverlayActive { get; set; }
    public bool FrameGenActive { get; set; }
    public string FrameGenLabel { get; set; } = "MFG x2";
    public bool AudioOverlayActive { get; set; }
    public bool PipGhostActive { get; set; }
    public bool HasBattery { get; set; }
    public int BatteryPercent { get; set; }
    public bool IsCharging { get; set; }
    public Dictionary<string, string> Shortcuts { get; set; } = new(StringComparer.OrdinalIgnoreCase);
}

/// <summary>
/// Xbox Game Bar-style Always-On-Top Translucent Top Quick Access Bar (QAM).
/// Opens smoothly over any borderless/windowed game on 1 tap of the Guide button or user hotkey,
/// without stealing focus from the game (WS_EX_NOACTIVATE | WS_EX_TOPMOST).
/// Fully navigable via Gamepad (D-Pad Left/Right + A confirm + B close) OR Mouse click!
/// </summary>
public sealed class QuickAccessOverlayForm : Form
{
    [DllImport("user32.dll")]
    private static extern bool ShowWindow(IntPtr hWnd, int nCmdShow);

    [DllImport("user32.dll", SetLastError = true)]
    private static extern bool SetWindowPos(IntPtr hWnd, IntPtr hWndInsertAfter, int X, int Y, int cx, int cy, uint uFlags);

    private const int SW_SHOWNOACTIVATE = 4;
    private static readonly IntPtr HWND_TOPMOST = new(-1);
    private const uint SWP_NOSIZE = 0x0001;
    private const uint SWP_NOMOVE = 0x0002;
    private const uint SWP_NOACTIVATE = 0x0010;
    private const int WS_EX_TOPMOST = 0x00000008;
    private const int WS_EX_TOOLWINDOW = 0x00000080;
    private const int WS_EX_NOACTIVATE = 0x08000000;
    private const int WM_MOUSEACTIVATE = 0x0021;
    private const int MA_NOACTIVATE = 3;

    private readonly System.Windows.Forms.Timer _animTimer = new() { Interval = 16 };
    private QuickAccessSnapshot _snap = new();
    private List<QuickAccessTileState> _tiles = new();
    private Rectangle[] _tileRects = Array.Empty<Rectangle>();
    private Rectangle _closeRect;

    private int _focusIndex = 0;
    private int _hoverIndex = -1;
    private bool _hoverClose;
    private int _targetY = 14;
    private double _currentY = -120;
    private int _pulsePhase;
    private long _lastTopmostAt;

    public event Action<string>? OnActionSelected;
    public event Action? OnClosedByUser;

    public QuickAccessOverlayForm()
    {
        FormBorderStyle = FormBorderStyle.None;
        StartPosition = FormStartPosition.Manual;
        ShowInTaskbar = false;
        TopMost = true;
        DoubleBuffered = true;
        BackColor = Color.FromArgb(1, 2, 3);
        TransparencyKey = Color.FromArgb(1, 2, 3);
        Opacity = 0.96;

        RebuildTiles();
        LayoutBarGeometry();

        _animTimer.Tick += (_, _) => OnAnimTick();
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

    public void UpdateSnapshot(QuickAccessSnapshot snap)
    {
        _snap = snap ?? new QuickAccessSnapshot();
        RebuildTiles();
        LayoutBarGeometry();
        if (Visible) Invalidate();
    }

    public void ShowBar()
    {
        RebuildTiles();
        LayoutBarGeometry();
        if (_focusIndex < 0 || _focusIndex >= _tiles.Count) _focusIndex = 0;

        var wa = Screen.PrimaryScreen?.Bounds ?? new Rectangle(0, 0, 1920, 1080);
        int x = wa.Left + (wa.Width - Width) / 2;
        _targetY = wa.Top + 14;
        _currentY = wa.Top - Height;
        Location = new Point(x, (int)_currentY);

        if (!IsHandleCreated) CreateHandle();
        ShowWindow(Handle, SW_SHOWNOACTIVATE);
        SetWindowPos(Handle, HWND_TOPMOST, 0, 0, 0, 0, SWP_NOMOVE | SWP_NOSIZE | SWP_NOACTIVATE);
        _lastTopmostAt = Environment.TickCount64;
        _animTimer.Start();
        Invalidate();
    }

    public void HideBar()
    {
        _animTimer.Stop();
        if (Visible) Hide();
    }

    public void ToggleBar()
    {
        if (Visible) HideBar();
        else ShowBar();
    }

    /// <summary>
    /// Handles Gamepad navigation while the Top Bar is open over a game (Left/Right/LB/RB, A confirm, B close).
    /// </summary>
    public bool HandleGamepadNav(string action)
    {
        if (!Visible || _tiles.Count == 0) return false;
        switch (action)
        {
            case "left":
            case "lb":
                _focusIndex = (_focusIndex - 1 + _tiles.Count) % _tiles.Count;
                Invalidate();
                return true;
            case "right":
            case "rb":
                _focusIndex = (_focusIndex + 1) % _tiles.Count;
                Invalidate();
                return true;
            case "up":
            case "y":
                if (_focusIndex >= 0 && _focusIndex < _tiles.Count && _tiles[_focusIndex].ActionId == "framegen_toggle")
                {
                    OnActionSelected?.Invoke("framegen_cycle_mul");
                    return true;
                }
                return false;
            case "down":
                if (_focusIndex >= 0 && _focusIndex < _tiles.Count && _tiles[_focusIndex].ActionId == "framegen_toggle")
                {
                    OnActionSelected?.Invoke("framegen_cycle_mul_down");
                    return true;
                }
                return false;
            case "confirm":
                if (_focusIndex >= 0 && _focusIndex < _tiles.Count)
                {
                    var actId = _tiles[_focusIndex].ActionId;
                    OnActionSelected?.Invoke(actId);
                }
                return true;
            case "cancel":
            case "menu":
                HideBar();
                OnClosedByUser?.Invoke();
                return true;
            default:
                return false;
        }
    }

    private string Sc(string actionId) =>
        _snap.Shortcuts.TryGetValue(actionId, out var s) && !string.IsNullOrWhiteSpace(s) && s != "Desativado" ? s : "";

    private void RebuildTiles()
    {
        var list = new List<QuickAccessTileState>
        {
            new()
            {
                ActionId = "live_toggle",
                Icon = "🔴",
                Title = _snap.IsLive ? "Parar Live" : "Live",
                SubLabel = _snap.IsLive ? (string.IsNullOrEmpty(_snap.LiveTimer) ? "AO VIVO" : _snap.LiveTimer) : "OBS GPU",
                Shortcut = Sc("live_toggle"),
                Active = _snap.IsLive,
                Danger = _snap.IsLive,
                Accent = Color.FromArgb(239, 68, 68)
            },
            new()
            {
                ActionId = "record_toggle",
                Icon = "⏺",
                Title = _snap.IsRecording ? "Parar Rec" : "Gravar",
                SubLabel = _snap.IsRecording ? (string.IsNullOrEmpty(_snap.RecTimer) ? "GRAVANDO" : _snap.RecTimer) : "60 FPS",
                Shortcut = Sc("record_toggle"),
                Active = _snap.IsRecording,
                Danger = _snap.IsRecording,
                Accent = Color.FromArgb(244, 63, 94)
            },
            new()
            {
                ActionId = "gamemode_toggle",
                Icon = "🚀",
                Title = "Modo Jogo",
                SubLabel = _snap.GameModeActive ? "ATIVO" : "Normal",
                Shortcut = Sc("gamemode_toggle"),
                Active = _snap.GameModeActive,
                Accent = Color.FromArgb(34, 197, 94)
            },
            new()
            {
                ActionId = "fps_toggle",
                Icon = "📊",
                Title = "FPS HUD",
                SubLabel = _snap.FpsOverlayActive ? "ATIVO" : "Oculto",
                Shortcut = Sc("fps_toggle"),
                Active = _snap.FpsOverlayActive,
                Accent = Color.FromArgb(56, 189, 248)
            },
            new()
            {
                ActionId = "framegen_toggle",
                Icon = "⚡",
                Title = "Frame Gen",
                SubLabel = _snap.FrameGenActive ? $"ATIVO · {_snap.FrameGenLabel} ▾" : $"{_snap.FrameGenLabel} ▾",
                Shortcut = Sc("framegen_toggle"),
                Active = _snap.FrameGenActive,
                Accent = Color.FromArgb(168, 85, 247)
            },
            new()
            {
                ActionId = "ram_clean",
                Icon = "🧹",
                Title = "Limpar RAM",
                SubLabel = "Otimizar",
                Shortcut = Sc("ram_clean"),
                Active = false,
                Accent = Color.FromArgb(20, 184, 166)
            },
            new()
            {
                ActionId = "screenshot_capture",
                Icon = "📸",
                Title = "Captura",
                SubLabel = "Galeria",
                Shortcut = Sc("screenshot_capture"),
                Active = false,
                Accent = Color.FromArgb(56, 189, 248)
            },
            new()
            {
                ActionId = "audio_overlay_toggle",
                Icon = "🎵",
                Title = "Música",
                SubLabel = _snap.AudioOverlayActive ? "Visível" : "Oculto",
                Shortcut = Sc("audio_overlay_toggle"),
                Active = _snap.AudioOverlayActive,
                Accent = Color.FromArgb(16, 185, 129)
            },
            new()
            {
                ActionId = "pip_ghost_toggle",
                Icon = "👻",
                Title = "PIP Ghost",
                SubLabel = _snap.PipGhostActive ? "Fantasma" : "Interativo",
                Shortcut = Sc("pip_ghost_toggle"),
                Active = _snap.PipGhostActive,
                Accent = Color.FromArgb(139, 92, 246)
            },
            new()
            {
                ActionId = "focus_lume",
                Icon = "🏠",
                Title = "LumeStation",
                SubLabel = "Abrir App",
                Shortcut = "",
                Active = false,
                Accent = Color.FromArgb(99, 102, 241)
            }
        };

        if (_snap.HasRunningGame)
        {
            list.Add(new QuickAccessTileState
            {
                ActionId = "quickresume_suspend",
                Icon = _snap.GameSuspended ? "▶" : "⏸",
                Title = _snap.GameSuspended ? "Retomar" : "Pausar 0%",
                SubLabel = _snap.GameSuspended ? "Descongelar" : "Congelar CPU",
                Shortcut = "",
                Active = _snap.GameSuspended,
                Accent = Color.FromArgb(250, 204, 21)
            });
            list.Add(new QuickAccessTileState
            {
                ActionId = "quickresume_hibernate",
                Icon = "⚡",
                Title = "Quick Resume",
                SubLabel = "Hibernar S4",
                Shortcut = "",
                Active = false,
                Accent = Color.FromArgb(34, 197, 94)
            });
            list.Add(new QuickAccessTileState
            {
                ActionId = "close_game",
                Icon = "⏹",
                Title = "Fechar Jogo",
                SubLabel = "Encerrar",
                Shortcut = Sc("close_game"),
                Active = false,
                Danger = true,
                Accent = Color.FromArgb(239, 68, 68)
            });
        }

        list.Add(new QuickAccessTileState
        {
            ActionId = "return_desktop",
            Icon = "🖥",
            Title = "Windows",
            SubLabel = "Desktop",
            Shortcut = "Ctrl+Alt+Shift+D",
            Active = false,
            Accent = Color.FromArgb(148, 163, 184)
        });

        _tiles = list;
    }

    private void LayoutBarGeometry()
    {
        var wa = Screen.PrimaryScreen?.Bounds ?? new Rectangle(0, 0, 1920, 1080);
        int count = Math.Max(1, _tiles.Count);
        const int padX = 14;
        const int gap = 7;
        const int headerH = 28;
        const int tileH = 68;
        const int bottomPad = 11;

        int maxW = Math.Min(1220, wa.Width - 28);
        int tileW = Math.Clamp((maxW - padX * 2 - gap * (count - 1)) / count, 76, 106);
        int totalW = padX * 2 + count * tileW + (count - 1) * gap;
        int totalH = headerH + tileH + bottomPad;

        if (Width != totalW || Height != totalH)
            Size = new Size(totalW, totalH);

        _tileRects = new Rectangle[count];
        int curX = padX;
        int tileY = headerH + 2;
        for (int i = 0; i < count; i++)
        {
            _tileRects[i] = new Rectangle(curX, tileY, tileW, tileH);
            curX += tileW + gap;
        }
        _closeRect = new Rectangle(Width - 30, 5, 22, 18);
    }

    private void OnAnimTick()
    {
        if (!Visible) { _animTimer.Stop(); return; }

        _pulsePhase = (_pulsePhase + 1) % 60;
        if (Math.Abs(_currentY - _targetY) > 0.8)
        {
            _currentY += (_targetY - _currentY) * 0.34;
            Location = new Point(Location.X, (int)Math.Round(_currentY));
        }
        else if (Location.Y != _targetY)
        {
            _currentY = _targetY;
            Location = new Point(Location.X, _targetY);
        }

        long now = Environment.TickCount64;
        if (now - _lastTopmostAt >= 450)
        {
            _lastTopmostAt = now;
            if (IsHandleCreated)
                SetWindowPos(Handle, HWND_TOPMOST, 0, 0, 0, 0, SWP_NOMOVE | SWP_NOSIZE | SWP_NOACTIVATE);
        }

        if (_snap.IsLive || _snap.IsRecording || _pulsePhase % 15 == 0)
            Invalidate();
    }

    protected override void OnMouseMove(MouseEventArgs e)
    {
        base.OnMouseMove(e);
        int prevHover = _hoverIndex;
        bool prevClose = _hoverClose;
        _hoverClose = _closeRect.Contains(e.Location);
        _hoverIndex = -1;
        for (int i = 0; i < _tileRects.Length; i++)
        {
            if (_tileRects[i].Contains(e.Location))
            {
                _hoverIndex = i;
                _focusIndex = i;
                break;
            }
        }
        Cursor = (_hoverIndex >= 0 || _hoverClose) ? Cursors.Hand : Cursors.Default;
        if (prevHover != _hoverIndex || prevClose != _hoverClose)
            Invalidate();
    }

    protected override void OnMouseLeave(EventArgs e)
    {
        base.OnMouseLeave(e);
        _hoverIndex = -1;
        _hoverClose = false;
        Invalidate();
    }

    protected override void OnMouseDown(MouseEventArgs e)
    {
        base.OnMouseDown(e);
        if (e.Button == MouseButtons.Right)
        {
            for (int i = 0; i < _tileRects.Length && i < _tiles.Count; i++)
            {
                if (_tileRects[i].Contains(e.Location) && _tiles[i].ActionId == "framegen_toggle")
                {
                    _focusIndex = i;
                    OnActionSelected?.Invoke("framegen_cycle_mul");
                    return;
                }
            }
            return;
        }
        if (e.Button != MouseButtons.Left) return;

        if (_closeRect.Contains(e.Location))
        {
            HideBar();
            OnClosedByUser?.Invoke();
            return;
        }

        for (int i = 0; i < _tileRects.Length && i < _tiles.Count; i++)
        {
            if (_tileRects[i].Contains(e.Location))
            {
                _focusIndex = i;
                // Clicking the lower multiplier pill ("MFG x2 ▾") inside the Frame Gen tile cycles x2 -> x3 -> x4 directly!
                if (_tiles[i].ActionId == "framegen_toggle" && e.Location.Y >= _tileRects[i].Top + 40)
                {
                    OnActionSelected?.Invoke("framegen_cycle_mul");
                    return;
                }
                OnActionSelected?.Invoke(_tiles[i].ActionId);
                return;
            }
        }
    }

    protected override void OnPaint(PaintEventArgs e)
    {
        var g = e.Graphics;
        g.SmoothingMode = SmoothingMode.AntiAlias;
        g.TextRenderingHint = System.Drawing.Text.TextRenderingHint.ClearTypeGridFit;

        var outer = new Rectangle(1, 1, Width - 3, Height - 3);
        using var bgPath = CreateRoundedRect(outer, 16);
        using (var bgBrush = new LinearGradientBrush(
            outer,
            Color.FromArgb(245, 13, 18, 30),
            Color.FromArgb(242, 8, 11, 20),
            LinearGradientMode.Vertical))
        {
            g.FillPath(bgBrush, bgPath);
        }

        // Top luminous aurora hairline
        using (var accentPen = new Pen(Color.FromArgb(140, 56, 189, 248), 1.4f))
            g.DrawPath(accentPen, bgPath);

        // Header strip
        using var fBrand = new Font("Segoe UI", 8.5f, FontStyle.Bold);
        using var fHint = new Font("Segoe UI", 7.6f, FontStyle.Regular);
        using var fClock = new Font("Segoe UI", 8.5f, FontStyle.Bold);

        string leftText = _snap.HasRunningGame && !string.IsNullOrWhiteSpace(_snap.RunningGameName)
            ? $"⚡ LumeStation OS  ·  🎮 {Truncate(_snap.RunningGameName, 26)}"
            : "⚡ LumeStation OS  ·  Barra Rápida Gamer";
        TextRenderer.DrawText(g, leftText, fBrand, new Point(14, 6), Color.FromArgb(236, 244, 255));

        bool fgFocused = _focusIndex >= 0 && _focusIndex < _tiles.Count && _tiles[_focusIndex].ActionId == "framegen_toggle";
        string hintText = fgFocused
            ? "◀ ▶ Navegar  ·  ▲ ▼ / Clique Dir. Trocar x2/x3/x4  ·  Ⓐ Ativar  ·  Ⓑ Fechar"
            : "◀ ▶ Navegar  ·  Ⓐ Confirmar  ·  Ⓑ / Guide Fechar";
        var hintSize = TextRenderer.MeasureText(hintText, fHint);
        int hintX = (Width - hintSize.Width) / 2;
        if (hintX > 280 && hintX + hintSize.Width < Width - 140)
            TextRenderer.DrawText(g, hintText, fHint, new Point(hintX, 7), Color.FromArgb(148, 163, 184));

        string rightText = DateTime.Now.ToString("HH:mm");
        if (_snap.HasBattery)
            rightText = $"{(_snap.IsCharging ? "⚡" : "🔋")}{_snap.BatteryPercent}%  ·  {rightText}";
        var rSize = TextRenderer.MeasureText(rightText, fClock);
        TextRenderer.DrawText(g, rightText, fClock, new Point(_closeRect.Left - rSize.Width - 10, 6), Color.FromArgb(214, 228, 248));

        // Close button
        using (var closeBg = new SolidBrush(_hoverClose ? Color.FromArgb(180, 239, 68, 68) : Color.FromArgb(40, 255, 255, 255)))
        using (var closePath = CreateRoundedRect(_closeRect, 6))
            g.FillPath(closeBg, closePath);
        TextRenderer.DrawText(g, "✕", fHint, _closeRect, Color.White,
            TextFormatFlags.HorizontalCenter | TextFormatFlags.VerticalCenter);

        // Action tiles
        using var fIcon = new Font("Segoe UI Emoji", 12.5f, FontStyle.Regular);
        using var fTitle = new Font("Segoe UI", 7.8f, FontStyle.Bold);
        using var fSub = new Font("Segoe UI", 6.8f, FontStyle.Regular);
        using var fKey = new Font("Segoe UI", 6.1f, FontStyle.Regular);

        float pulse = 0.55f + 0.45f * MathF.Sin(_pulsePhase / 60f * MathF.PI * 2f);

        for (int i = 0; i < _tiles.Count && i < _tileRects.Length; i++)
        {
            var t = _tiles[i];
            var r = _tileRects[i];
            bool focused = (i == _focusIndex) || (i == _hoverIndex);

            using var path = CreateRoundedRect(r, 11);
            Color fillTop = t.Active
                ? Color.FromArgb((int)(75 + 35 * pulse), t.Accent.R, t.Accent.G, t.Accent.B)
                : (focused ? Color.FromArgb(58, t.Accent.R, t.Accent.G, t.Accent.B) : Color.FromArgb(26, 255, 255, 255));
            Color fillBot = t.Active
                ? Color.FromArgb(45, t.Accent.R, t.Accent.G, t.Accent.B)
                : Color.FromArgb(14, 255, 255, 255);

            using (var br = new LinearGradientBrush(r, fillTop, fillBot, LinearGradientMode.Vertical))
                g.FillPath(br, path);

            Color borderCol = focused
                ? Color.FromArgb(235, t.Accent.R, t.Accent.G, t.Accent.B)
                : (t.Active ? Color.FromArgb(170, t.Accent.R, t.Accent.G, t.Accent.B) : Color.FromArgb(38, 255, 255, 255));
            using (var pen = new Pen(borderCol, focused ? 1.8f : 1f))
                g.DrawPath(pen, path);

            // Active status dot (top-right corner)
            if (t.Active)
            {
                using var dotBr = new SolidBrush(Color.FromArgb((int)(160 + 95 * pulse), t.Accent));
                g.FillEllipse(dotBr, r.Right - 11, r.Top + 6, 6, 6);
            }

            // Icon
            var iconRect = new Rectangle(r.Left, r.Top + 4, r.Width, 24);
            TextRenderer.DrawText(g, t.Icon, fIcon, iconRect, Color.White,
                TextFormatFlags.HorizontalCenter | TextFormatFlags.VerticalCenter | TextFormatFlags.NoPadding);

            // Title
            var titleRect = new Rectangle(r.Left + 2, r.Top + 28, r.Width - 4, 15);
            TextRenderer.DrawText(g, t.Title, fTitle, titleRect, Color.White,
                TextFormatFlags.HorizontalCenter | TextFormatFlags.VerticalCenter | TextFormatFlags.EndEllipsis | TextFormatFlags.NoPadding);

            // SubLabel (state/timer)
            var subRect = new Rectangle(r.Left + 2, r.Top + 42, r.Width - 4, 13);
            Color subCol = t.Active ? Color.FromArgb(255, 240, 248, 255) : Color.FromArgb(160, 178, 204);
            TextRenderer.DrawText(g, t.SubLabel, fSub, subRect, subCol,
                TextFormatFlags.HorizontalCenter | TextFormatFlags.VerticalCenter | TextFormatFlags.EndEllipsis | TextFormatFlags.NoPadding);

            // Shortcut micro-label
            if (!string.IsNullOrEmpty(t.Shortcut))
            {
                var keyRect = new Rectangle(r.Left + 2, r.Top + 54, r.Width - 4, 11);
                string shortKey = t.Shortcut.Replace("Ctrl + Shift + ", "C+S+").Replace("Ctrl + Alt + Shift + ", "C+A+S+").Replace(" + ", "+");
                TextRenderer.DrawText(g, shortKey, fKey, keyRect, Color.FromArgb(120, 148, 180),
                    TextFormatFlags.HorizontalCenter | TextFormatFlags.VerticalCenter | TextFormatFlags.EndEllipsis | TextFormatFlags.NoPadding);
            }
        }
    }

    private static string Truncate(string s, int max) =>
        s.Length <= max ? s : s[..(max - 1)] + "…";

    private static GraphicsPath CreateRoundedRect(Rectangle bounds, int radius)
    {
        int d = radius * 2;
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
        if (disposing) _animTimer.Dispose();
        base.Dispose(disposing);
    }
}
