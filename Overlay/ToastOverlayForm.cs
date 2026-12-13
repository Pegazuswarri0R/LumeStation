using System.Drawing.Drawing2D;
using System.Runtime.InteropServices;

namespace LumeConsole.Overlay;

/// <summary>
/// PS5-style click-through, always-on-top toast overlay window that renders smoothly above games
/// without ever stealing window focus or mouse input.
/// </summary>
public sealed class ToastOverlayForm : Form
{
    [DllImport("user32.dll")]
    private static extern bool ShowWindow(IntPtr hWnd, int nCmdShow);
    private const int SW_SHOWNOACTIVATE = 4;

    private readonly Queue<(string Icon, string Title, string Subtitle, Color Accent)> _queue = new();
    private readonly System.Windows.Forms.Timer _animTimer = new() { Interval = 16 };

    private string _icon = "🏆";
    private string _title = "";
    private string _subtitle = "";
    private Color _accent = Color.FromArgb(124, 92, 255);
    private int _phase; // 0 = idle, 1 = fadeIn, 2 = hold, 3 = fadeOut
    private long _phaseStart;

    public ToastOverlayForm()
    {
        FormBorderStyle = FormBorderStyle.None;
        StartPosition = FormStartPosition.Manual;
        ShowInTaskbar = false;
        TopMost = true;
        DoubleBuffered = true;
        Size = new Size(390, 86);
        BackColor = Color.FromArgb(1, 1, 2);
        TransparencyKey = Color.FromArgb(1, 1, 2);
        Opacity = 0;

        _animTimer.Tick += OnTick;
    }

    protected override bool ShowWithoutActivation => true;

    protected override CreateParams CreateParams
    {
        get
        {
            var cp = base.CreateParams;
            cp.ExStyle |= 0x08000000; // WS_EX_NOACTIVATE
            cp.ExStyle |= 0x00000020; // WS_EX_TRANSPARENT (click-through)
            cp.ExStyle |= 0x00000080; // WS_EX_TOOLWINDOW
            cp.ExStyle |= 0x00000008; // WS_EX_TOPMOST
            return cp;
        }
    }

    public void Enqueue(string title, string subtitle = "", string icon = "⚡", Color? accent = null)
    {
        if (IsDisposed) return;
        _queue.Enqueue((icon, title, subtitle, accent ?? Color.FromArgb(124, 92, 255)));
        if (_phase == 0) StartNext();
    }

    private void StartNext()
    {
        if (_queue.Count == 0)
        {
            _phase = 0;
            _animTimer.Stop();
            Hide();
            return;
        }

        (_icon, _title, _subtitle, _accent) = _queue.Dequeue();
        var screen = Screen.PrimaryScreen?.Bounds ?? new Rectangle(0, 0, 1920, 1080);
        Location = new Point(screen.Right - Width - 28, screen.Top + 28);
        Opacity = 0;
        _phase = 1;
        _phaseStart = Environment.TickCount64;
        Invalidate();

        if (!Visible)
            ShowWindow(Handle, SW_SHOWNOACTIVATE);
        TopMost = true;
        _animTimer.Start();
    }

    private void OnTick(object? sender, EventArgs e)
    {
        long elapsed = Environment.TickCount64 - _phaseStart;
        switch (_phase)
        {
            case 1: // Fade in (240ms)
                Opacity = Math.Min(0.96, elapsed / 240.0 * 0.96);
                if (elapsed >= 240)
                {
                    Opacity = 0.96;
                    _phase = 2;
                    _phaseStart = Environment.TickCount64;
                }
                break;

            case 2: // Hold (3400ms)
                if (elapsed >= 3400)
                {
                    _phase = 3;
                    _phaseStart = Environment.TickCount64;
                }
                break;

            case 3: // Fade out (260ms)
                Opacity = Math.Max(0, 0.96 * (1.0 - elapsed / 260.0));
                if (elapsed >= 260)
                {
                    Opacity = 0;
                    StartNext();
                }
                break;
        }
    }

    protected override void OnPaint(PaintEventArgs e)
    {
        var g = e.Graphics;
        g.SmoothingMode = SmoothingMode.AntiAlias;
        g.TextRenderingHint = System.Drawing.Text.TextRenderingHint.ClearTypeGridFit;

        var rect = new Rectangle(2, 2, Width - 5, Height - 5);
        using var path = RoundedRect(rect, 18);
        using var bg = new LinearGradientBrush(rect, Color.FromArgb(242, 18, 21, 32), Color.FromArgb(245, 10, 12, 18), 90f);
        g.FillPath(bg, path);

        using var border = new Pen(Color.FromArgb(75, 255, 255, 255), 1.2f);
        g.DrawPath(border, path);

        // Accent pill on left edge
        var barRect = new Rectangle(12, 16, 4, Height - 32);
        using var barPath = RoundedRect(barRect, 2);
        using var barBrush = new SolidBrush(_accent);
        g.FillPath(barBrush, barPath);

        // Icon badge
        var iconRect = new Rectangle(24, 18, 46, 46);
        using var iconBg = new SolidBrush(Color.FromArgb(40, _accent.R, _accent.G, _accent.B));
        g.FillEllipse(iconBg, iconRect);
        using var iconFont = new Font("Segoe UI Emoji", 17f, FontStyle.Regular);
        var sfCenter = new StringFormat { Alignment = StringAlignment.Center, LineAlignment = StringAlignment.Center };
        g.DrawString(_icon, iconFont, Brushes.White, iconRect, sfCenter);

        // Text
        var titleRect = new Rectangle(82, 16, Width - 96, 26);
        var subRect = new Rectangle(82, 43, Width - 96, 28);
        using var titleFont = new Font("Segoe UI", 10.5f, FontStyle.Bold);
        using var subFont = new Font("Segoe UI", 8.8f, FontStyle.Regular);
        using var subBrush = new SolidBrush(Color.FromArgb(182, 192, 210));
        var sfLeft = new StringFormat { Trimming = StringTrimming.EllipsisCharacter, FormatFlags = StringFormatFlags.NoWrap };

        g.DrawString(_title, titleFont, Brushes.White, titleRect, sfLeft);
        if (!string.IsNullOrWhiteSpace(_subtitle))
            g.DrawString(_subtitle, subFont, subBrush, subRect, sfLeft);
    }

    private static GraphicsPath RoundedRect(Rectangle r, int radius)
    {
        var gp = new GraphicsPath();
        int d = radius * 2;
        gp.AddArc(r.X, r.Y, d, d, 180, 90);
        gp.AddArc(r.Right - d, r.Y, d, d, 270, 90);
        gp.AddArc(r.Right - d, r.Bottom - d, d, d, 0, 90);
        gp.AddArc(r.X, r.Bottom - d, d, d, 90, 90);
        gp.CloseFigure();
        return gp;
    }

    protected override void Dispose(bool disposing)
    {
        if (disposing) _animTimer.Dispose();
        base.Dispose(disposing);
    }
}
