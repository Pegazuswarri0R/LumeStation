using System.Drawing.Drawing2D;
using LumeConsole.Native;

namespace LumeConsole.Overlay;

/// <summary>
/// Sleek Console-OS native TopMost Alt+Tab Task Switcher Overlay.
/// Displays LumeStation + Running Game + open windows cleanly even when explorer.exe is NOT running!
/// Never steals focus (WS_EX_NOACTIVATE) and auto-commits when Alt is released.
/// </summary>
public sealed class AltTabOverlayForm : Form
{
    private const int WS_EX_TOOLWINDOW = 0x00000080;
    private const int WS_EX_NOACTIVATE = 0x08000000;
    private const int WS_EX_TOPMOST = 0x00000008;

    private List<SwitchableWindowItem> _items = new();
    private int _selectedIndex;
    private readonly System.Windows.Forms.Timer _altWatchdog = new() { Interval = 180 };

    public event Action<SwitchableWindowItem>? OnCommitSelection;
    public event Action? OnCancelled;

    public SwitchableWindowItem? SelectedItem =>
        _selectedIndex >= 0 && _selectedIndex < _items.Count ? _items[_selectedIndex] : null;

    protected override bool ShowWithoutActivation => true;

    protected override CreateParams CreateParams
    {
        get
        {
            var cp = base.CreateParams;
            cp.ExStyle |= WS_EX_TOOLWINDOW | WS_EX_NOACTIVATE | WS_EX_TOPMOST;
            return cp;
        }
    }

    public AltTabOverlayForm()
    {
        FormBorderStyle = FormBorderStyle.None;
        ShowInTaskbar = false;
        TopMost = true;
        StartPosition = FormStartPosition.Manual;
        DoubleBuffered = true;
        BackColor = Color.FromArgb(12, 16, 28);
        Opacity = 0.94;
        Width = 640;
        Height = 200;

        _altWatchdog.Tick += (_, _) =>
        {
            if (!Visible)
            {
                _altWatchdog.Stop();
                return;
            }
            // Fail-safe: if Alt was released and a fullscreen game swallowed the WM_SYSKEYUP, commit cleanly!
            if (!AltTabHookService.IsAltCurrentlyDown())
            {
                CommitAndHide();
            }
        };
    }

    public void BeginOrStep(List<SwitchableWindowItem> freshItems, bool backward)
    {
        if (!Visible)
        {
            DisposeCurrentIcons();
            _items = freshItems;
            if (_items.Count == 0) return;
            _selectedIndex = _items.Count > 1 ? (backward ? _items.Count - 1 : 1) : 0;
            LayoutAndCenter();
            Show();
            _altWatchdog.Start();
        }
        else
        {
            if (_items.Count > 0)
            {
                _selectedIndex = backward
                    ? (_selectedIndex - 1 + _items.Count) % _items.Count
                    : (_selectedIndex + 1) % _items.Count;
            }
        }
        Invalidate();
    }

    public void CommitAndHide()
    {
        _altWatchdog.Stop();
        var chosen = SelectedItem;
        if (Visible) Hide();
        if (chosen != null)
            OnCommitSelection?.Invoke(chosen);
    }

    public void CancelAndHide()
    {
        _altWatchdog.Stop();
        if (Visible) Hide();
        OnCancelled?.Invoke();
    }

    private void LayoutAndCenter()
    {
        int count = Math.Clamp(_items.Count, 1, 7);
        int cardW = 148;
        int gap = 12;
        int padX = 24;
        int w = Math.Clamp(padX * 2 + count * cardW + (count - 1) * gap, 440, 1140);
        int h = 204;

        var screen = Screen.FromPoint(Cursor.Position).Bounds;
        Width = Math.Min(w, screen.Width - 60);
        Height = h;
        Location = new Point(
            screen.X + (screen.Width - Width) / 2,
            screen.Y + (screen.Height - Height) / 2);

        using var path = RoundedRect(new Rectangle(0, 0, Width, Height), 20);
        Region = new Region(path);
    }

    protected override void OnPaint(PaintEventArgs e)
    {
        var g = e.Graphics;
        g.SmoothingMode = SmoothingMode.AntiAlias;
        g.TextRenderingHint = System.Drawing.Text.TextRenderingHint.ClearTypeGridFit;

        var rect = new Rectangle(0, 0, Width - 1, Height - 1);
        using var bgBrush = new LinearGradientBrush(rect, Color.FromArgb(14, 20, 36), Color.FromArgb(9, 13, 24), 45f);
        using var bgPath = RoundedRect(rect, 20);
        g.FillPath(bgBrush, bgPath);
        using var borderPen = new Pen(Color.FromArgb(140, 56, 189, 248), 1.5f);
        g.DrawPath(borderPen, bgPath);

        // Header
        using var hdrFont = new Font("Segoe UI", 9.5f, FontStyle.Bold);
        using var subFont = new Font("Segoe UI", 8f, FontStyle.Regular);
        using var hdrBrush = new SolidBrush(Color.FromArgb(186, 230, 253));
        using var mutedBrush = new SolidBrush(Color.FromArgb(148, 163, 184));
        g.DrawString("⚡ LumeStation Switcher — Alt + Tab", hdrFont, hdrBrush, 20, 12);

        // Cards
        int visibleCount = Math.Min(_items.Count, 7);
        int padX = 20;
        int gap = 12;
        int availW = Width - padX * 2;
        int cardW = visibleCount > 0 ? Math.Min(156, (availW - gap * (visibleCount - 1)) / visibleCount) : 148;
        int cardH = 118;
        int totalW = visibleCount * cardW + Math.Max(0, visibleCount - 1) * gap;
        int startX = (Width - totalW) / 2;
        int startY = 42;

        using var titleFont = new Font("Segoe UI", 8.5f, FontStyle.Bold);
        using var badgeFont = new Font("Segoe UI", 7f, FontStyle.Bold);
        var centerFmt = new StringFormat { Alignment = StringAlignment.Center, Trimming = StringTrimming.EllipsisCharacter, FormatFlags = StringFormatFlags.NoWrap };

        for (int i = 0; i < visibleCount; i++)
        {
            var item = _items[i];
            bool sel = i == _selectedIndex;
            var cardRect = new Rectangle(startX + i * (cardW + gap), startY, cardW, cardH);

            using var cPath = RoundedRect(cardRect, 14);
            using var cFill = new SolidBrush(sel ? Color.FromArgb(46, 56, 189, 248) : Color.FromArgb(20, 255, 255, 255));
            g.FillPath(cFill, cPath);
            using var cPen = new Pen(sel ? Color.FromArgb(235, 56, 189, 248) : Color.FromArgb(40, 255, 255, 255), sel ? 2f : 1f);
            g.DrawPath(cPen, cPath);

            // Badge (CONSOLE / JOGO / APP)
            Color badgeCol = item.Kind == "lume"
                ? Color.FromArgb(56, 189, 248)
                : (item.Kind == "game" ? Color.FromArgb(52, 211, 153) : Color.FromArgb(148, 163, 184));
            string badgeTxt = item.Kind == "lume" ? "CONSOLE" : (item.Kind == "game" ? "JOGO" : "APP");
            using var bBrush = new SolidBrush(badgeCol);
            g.DrawString(badgeTxt, badgeFont, bBrush, new RectangleF(cardRect.X + 6, cardRect.Y + 8, cardRect.Width - 12, 16), centerFmt);

            // Icon
            int icoSize = 38;
            var icoRect = new Rectangle(cardRect.X + (cardRect.Width - icoSize) / 2, cardRect.Y + 28, icoSize, icoSize);
            if (item.AppIcon != null)
            {
                try { g.DrawIcon(item.AppIcon, icoRect); }
                catch { DrawFallbackGlyph(g, icoRect, item.Kind); }
            }
            else
            {
                DrawFallbackGlyph(g, icoRect, item.Kind);
            }

            // Title
            using var tBrush = new SolidBrush(sel ? Color.White : Color.FromArgb(203, 213, 225));
            g.DrawString(item.Title, titleFont, tBrush, new RectangleF(cardRect.X + 8, cardRect.Y + 76, cardRect.Width - 16, 32), centerFmt);
        }

        // Footer hint
        g.DrawString("Tab: Próximo  ·  Shift+Tab: Anterior  ·  Solte Alt: Alternar  ·  Esc: Cancelar",
            subFont, mutedBrush, new RectangleF(16, Height - 30, Width - 32, 20), centerFmt);
    }

    private static void DrawFallbackGlyph(Graphics g, Rectangle r, string kind)
    {
        using var f = new Font("Segoe UI Emoji", 20f);
        using var b = new SolidBrush(Color.White);
        var fmt = new StringFormat { Alignment = StringAlignment.Center, LineAlignment = StringAlignment.Center };
        g.DrawString(kind == "lume" ? "🎮" : (kind == "game" ? "🕹" : "🪟"), f, b, r, fmt);
    }

    private static GraphicsPath RoundedRect(Rectangle r, int radius)
    {
        int d = radius * 2;
        var path = new GraphicsPath();
        path.AddArc(r.X, r.Y, d, d, 180, 90);
        path.AddArc(r.Right - d, r.Y, d, d, 270, 90);
        path.AddArc(r.Right - d, r.Bottom - d, d, d, 0, 90);
        path.AddArc(r.X, r.Bottom - d, d, d, 90, 90);
        path.CloseFigure();
        return path;
    }

    private void DisposeCurrentIcons()
    {
        foreach (var it in _items)
        {
            try { it.AppIcon?.Dispose(); } catch { }
        }
        _items.Clear();
    }

    protected override void Dispose(bool disposing)
    {
        if (disposing)
        {
            _altWatchdog.Stop();
            _altWatchdog.Dispose();
            DisposeCurrentIcons();
        }
        base.Dispose(disposing);
    }
}
