using System.Drawing.Drawing2D;
using System.Runtime.InteropServices;

namespace LumeConsole.Overlay;

/// <summary>
/// Always-On-Top Native Console Wake Overlay for Quick Resume.
/// Renders cleanly ABOVE any fullscreen/borderless game immediately after S4 Hibernate wake
/// while the game stays safely frozen (NtSuspendProcess), showing live controller reconnection
/// status and unpausing ONLY when the player presses A / Start / Enter or clicks Resume!
/// </summary>
public sealed class QuickResumeOverlayForm : Form
{
    [DllImport("user32.dll", SetLastError = true)]
    private static extern bool SetWindowPos(IntPtr hWnd, IntPtr hWndInsertAfter, int X, int Y, int cx, int cy, uint uFlags);

    private static readonly IntPtr HWND_TOPMOST = new(-1);
    private const uint SWP_NOSIZE = 0x0001;
    private const uint SWP_NOMOVE = 0x0002;
    private const uint SWP_SHOWWINDOW = 0x0040;
    private const int WS_EX_TOPMOST = 0x00000008;
    private const int WS_EX_TOOLWINDOW = 0x00000080;

    private readonly System.Windows.Forms.Timer _topTimer = new() { Interval = 350 };
    private string _gameName = "Jogo";
    private bool _gameAlive = true;
    private bool _padConnected;
    private int _padSlot;
    private int _pulseTick;

    private Rectangle _btnResumeRect;
    private Rectangle _btnBtRect;
    private Rectangle _btnCloseGameRect;
    private int _hoverBtn = -1; // 0=resume, 1=bt, 2=close

    public event Action? OnResumeConfirmed;
    public event Action? OnBluetoothClicked;
    public event Action? OnCloseGameClicked;

    public QuickResumeOverlayForm()
    {
        FormBorderStyle = FormBorderStyle.None;
        StartPosition = FormStartPosition.Manual;
        ShowInTaskbar = false;
        TopMost = true;
        DoubleBuffered = true;
        KeyPreview = true;
        Size = new Size(640, 278);
        BackColor = Color.FromArgb(10, 15, 28);
        Opacity = 0.96;

        _topTimer.Tick += (_, _) =>
        {
            if (!Visible || IsDisposed) return;
            _pulseTick++;
            try
            {
                SetWindowPos(Handle, HWND_TOPMOST, 0, 0, 0, 0, SWP_NOMOVE | SWP_NOSIZE | SWP_SHOWWINDOW);
            }
            catch { }
            Invalidate();
        };

        KeyDown += (_, e) =>
        {
            if (e.KeyCode is Keys.Enter or Keys.Space)
            {
                e.Handled = true;
                OnResumeConfirmed?.Invoke();
            }
        };

        MouseMove += (_, e) =>
        {
            int next = _btnResumeRect.Contains(e.Location) ? 0
                     : _btnBtRect.Contains(e.Location) ? 1
                     : _btnCloseGameRect.Contains(e.Location) ? 2 : -1;
            if (next != _hoverBtn)
            {
                _hoverBtn = next;
                Cursor = next >= 0 ? Cursors.Hand : Cursors.Default;
                Invalidate();
            }
        };

        MouseClick += (_, e) =>
        {
            if (_btnResumeRect.Contains(e.Location)) OnResumeConfirmed?.Invoke();
            else if (_btnBtRect.Contains(e.Location)) OnBluetoothClicked?.Invoke();
            else if (_btnCloseGameRect.Contains(e.Location)) OnCloseGameClicked?.Invoke();
        };
    }

    protected override CreateParams CreateParams
    {
        get
        {
            var cp = base.CreateParams;
            cp.ExStyle |= WS_EX_TOPMOST | WS_EX_TOOLWINDOW;
            return cp;
        }
    }

    public void ShowWakeOverlay(string gameName, bool gameAlive, bool padConnected, int padSlot)
    {
        _gameName = string.IsNullOrWhiteSpace(gameName) ? "Seu Jogo" : gameName.Trim();
        _gameAlive = gameAlive;
        _padConnected = padConnected;
        _padSlot = padSlot;
        _hoverBtn = -1;

        var scr = Screen.PrimaryScreen?.Bounds ?? new Rectangle(0, 0, 1920, 1080);
        Location = new Point(
            scr.Left + (scr.Width - Width) / 2,
            scr.Top + (scr.Height - Height) / 2);

        if (!IsHandleCreated) CreateHandle();
        ApplyRoundedRegion();
        Show();
        SetWindowPos(Handle, HWND_TOPMOST, 0, 0, 0, 0, SWP_NOMOVE | SWP_NOSIZE | SWP_SHOWWINDOW);
        Activate();
        _topTimer.Start();
        Invalidate();
    }

    public void UpdateGamepadState(bool connected, int slot)
    {
        _padConnected = connected;
        _padSlot = slot;
        if (Visible) Invalidate();
    }

    public void HideOverlay()
    {
        _topTimer.Stop();
        if (Visible) Hide();
    }

    /// <summary>
    /// Handles native XInput actions routed directly from XInputBridge while this overlay is visible.
    /// Returns true if consumed.
    /// </summary>
    public bool HandleGamepadAction(string action)
    {
        if (!Visible) return false;
        switch (action)
        {
            case "confirm": // A / Cross
            case "menu":    // Start / Options
                OnResumeConfirmed?.Invoke();
                return true;
            case "y":
                OnBluetoothClicked?.Invoke();
                return true;
            default:
                return true; // swallow all other pad presses while game is safely paused!
        }
    }

    private void ApplyRoundedRegion()
    {
        try
        {
            using var path = BuildRoundRect(new Rectangle(0, 0, Width, Height), 22);
            Region = new Region(path);
        }
        catch { }
    }

    protected override void OnPaint(PaintEventArgs e)
    {
        var g = e.Graphics;
        g.SmoothingMode = SmoothingMode.AntiAlias;
        g.TextRenderingHint = System.Drawing.Text.TextRenderingHint.ClearTypeGridFit;

        var full = new Rectangle(0, 0, Width - 1, Height - 1);
        using (var bg = new LinearGradientBrush(full, Color.FromArgb(16, 26, 48), Color.FromArgb(8, 12, 22), 135f))
        using (var path = BuildRoundRect(full, 22))
        {
            g.FillPath(bg, path);
            var borderColor = _padConnected ? Color.FromArgb(190, 74, 222, 128) : Color.FromArgb(150, 56, 189, 248);
            using var pen = new Pen(borderColor, 2.2f);
            g.DrawPath(pen, path);
        }

        // Top-left badge: QUICK RESUME · PAUSADO
        var badgeRect = new Rectangle(24, 22, 232, 28);
        using (var bp = BuildRoundRect(badgeRect, 14))
        using (var bFill = new SolidBrush(Color.FromArgb(42, 250, 204, 21)))
        using (var bPen = new Pen(Color.FromArgb(140, 250, 204, 21), 1f))
        {
            g.FillPath(bFill, bp);
            g.DrawPath(bPen, bp);
        }
        using (var fBadge = new Font("Segoe UI", 8.5f, FontStyle.Bold))
        using (var bTxt = new SolidBrush(Color.FromArgb(253, 224, 71)))
            g.DrawString("⚡ QUICK RESUME · JOGO PAUSADO", fBadge, bTxt, new PointF(34, 29));

        // Top-right live controller status pill
        var padRect = new Rectangle(Width - 284, 22, 260, 28);
        bool pulseDim = !_padConnected && (_pulseTick % 2 == 1);
        var padBg = _padConnected
            ? Color.FromArgb(52, 34, 197, 94)
            : Color.FromArgb(pulseDim ? 32 : 55, 239, 68, 68);
        var padBorder = _padConnected ? Color.FromArgb(170, 74, 222, 128) : Color.FromArgb(160, 248, 113, 113);
        var padFg = _padConnected ? Color.FromArgb(74, 222, 128) : Color.FromArgb(252, 165, 165);
        using (var pp = BuildRoundRect(padRect, 14))
        using (var pFill = new SolidBrush(padBg))
        using (var pPen = new Pen(padBorder, 1.2f))
        {
            g.FillPath(pFill, pp);
            g.DrawPath(pPen, pp);
        }
        var padText = _padConnected
            ? $"🟢 Controle #{_padSlot + 1} Conectado — Pronto!"
            : "🔴 Aguardando reconexão do controle...";
        using (var fPad = new Font("Segoe UI", 8.5f, FontStyle.Bold))
        using (var pTxt = new SolidBrush(padFg))
            g.DrawString(padText, fPad, pTxt, new RectangleF(padRect.X + 8, padRect.Y + 6, padRect.Width - 16, 20),
                new StringFormat { Alignment = StringAlignment.Center });

        // Game Title
        using (var fTitle = new Font("Segoe UI", 20f, FontStyle.Bold))
        using (var wBrush = new SolidBrush(Color.White))
            g.DrawString(_gameName, fTitle, wBrush, new RectangleF(24, 68, Width - 48, 40),
                new StringFormat { Trimming = StringTrimming.EllipsisCharacter, FormatFlags = StringFormatFlags.NoWrap });

        // Clear Instructions
        string desc = !_gameAlive
            ? "O jogo foi encerrado pelo Windows durante a hibernação. Conecte seu controle e aperte A / Start (ou clique abaixo) para reabrir."
            : (_padConnected
                ? "Controle conectado e reconhecido! Aperte A ou Start no controle (ou clique no botão verde) para despausar e voltar exatamente de onde parou."
                : "Seu jogo está pausado com segurança (0% CPU) para evitar travamentos. Ligue seu controle agora — assim que conectar, aperte A ou Start para despausar!");
        using (var fDesc = new Font("Segoe UI", 10f, FontStyle.Regular))
        using (var dBrush = new SolidBrush(Color.FromArgb(215, 226, 232, 240)))
            g.DrawString(desc, fDesc, dBrush, new RectangleF(24, 114, Width - 48, 66));

        // Action Buttons Row
        _btnResumeRect = new Rectangle(24, 198, 358, 52);
        _btnBtRect = new Rectangle(394, 198, 108, 52);
        _btnCloseGameRect = new Rectangle(512, 198, 104, 52);

        // Button 1: Resume (Bright Emerald when controller connected, Slate Blue when waiting)
        using (var rp = BuildRoundRect(_btnResumeRect, 14))
        {
            Color c1 = _padConnected ? Color.FromArgb(34, 197, 94) : Color.FromArgb(37, 99, 235);
            Color c2 = _padConnected ? Color.FromArgb(16, 185, 129) : Color.FromArgb(2, 132, 199);
            if (_hoverBtn == 0) { c1 = ControlPaint.Light(c1, 0.12f); c2 = ControlPaint.Light(c2, 0.12f); }
            using var rBrush = new LinearGradientBrush(_btnResumeRect, c1, c2, 0f);
            g.FillPath(rBrush, rp);
        }
        var resumeLabel = !_gameAlive
            ? (_padConnected ? "▶ Reabrir Jogo (A / Start)" : "▶ Reabrir Jogo (Enter / Clique)")
            : (_padConnected ? "▶ Despausar e Voltar ao Jogo (A / Start)" : "⏳ Aguardando Controle (ou Enter / Clique)");
        using (var fBtn = new Font("Segoe UI", 10.5f, FontStyle.Bold))
        using (var rTxt = new SolidBrush(_padConnected ? Color.FromArgb(4, 22, 12) : Color.White))
            g.DrawString(resumeLabel, fBtn, rTxt, _btnResumeRect,
                new StringFormat { Alignment = StringAlignment.Center, LineAlignment = StringAlignment.Center });

        // Button 2: Bluetooth
        DrawGhostButton(g, _btnBtRect, "🦷 Bluetooth", _hoverBtn == 1, danger: false);
        // Button 3: Close Game
        DrawGhostButton(g, _btnCloseGameRect, "⏹ Encerrar", _hoverBtn == 2, danger: true);
    }

    private static void DrawGhostButton(Graphics g, Rectangle rect, string text, bool hovered, bool danger)
    {
        using var path = BuildRoundRect(rect, 13);
        var bg = danger
            ? Color.FromArgb(hovered ? 70 : 34, 239, 68, 68)
            : Color.FromArgb(hovered ? 42 : 20, 255, 255, 255);
        var border = danger
            ? Color.FromArgb(140, 248, 113, 113)
            : Color.FromArgb(70, 255, 255, 255);
        using var fill = new SolidBrush(bg);
        using var pen = new Pen(border, 1.2f);
        g.FillPath(fill, path);
        g.DrawPath(pen, path);

        using var f = new Font("Segoe UI", 9.2f, FontStyle.Bold);
        using var txt = new SolidBrush(danger ? Color.FromArgb(254, 202, 202) : Color.FromArgb(226, 232, 240));
        g.DrawString(text, f, txt, rect, new StringFormat { Alignment = StringAlignment.Center, LineAlignment = StringAlignment.Center });
    }

    private static GraphicsPath BuildRoundRect(Rectangle r, int radius)
    {
        int d = radius * 2;
        var p = new GraphicsPath();
        p.AddArc(r.X, r.Y, d, d, 180, 90);
        p.AddArc(r.Right - d, r.Y, d, d, 270, 90);
        p.AddArc(r.Right - d, r.Bottom - d, d, d, 0, 90);
        p.AddArc(r.X, r.Bottom - d, d, d, 90, 90);
        p.CloseFigure();
        return p;
    }

    protected override void Dispose(bool disposing)
    {
        if (disposing) _topTimer.Dispose();
        base.Dispose(disposing);
    }
}
