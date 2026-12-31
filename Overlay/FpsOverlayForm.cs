using System.Drawing.Drawing2D;
using System.Runtime.InteropServices;

namespace LumeConsole.Overlay;

public sealed class FpsTelemetrySnapshot
{
    public double Fps { get; set; }
    public double AvgFps { get; set; }
    public double Low1Fps { get; set; }
    public double Low01Fps { get; set; }
    public double FrameTimeMs { get; set; }
    public double[] FrameTimeHistory { get; set; } = Array.Empty<double>();

    public string GpuName { get; set; } = "GPU";
    public double GpuUsage { get; set; }
    public double GpuCoreClockMhz { get; set; }
    public double GpuVramUsedMb { get; set; }
    public double GpuTempC { get; set; }
    public double GpuPowerW { get; set; }
    public double GpuFanPercent { get; set; }

    public string CpuName { get; set; } = "CPU";
    public double CpuPercent { get; set; }
    public double CpuClockMhz { get; set; }
    public double CpuTempC { get; set; }
    public double CpuPowerW { get; set; }

    public double RamPercent { get; set; }
    public double RamUsedMb { get; set; }
    public double RamUsedGb { get; set; }
    public double RamTotalGb { get; set; }

    public string ActiveApp { get; set; } = "";
    public bool PresentMonActive { get; set; }
    public bool EtwAccessDenied { get; set; }
    public bool RtssActive { get; set; }
    public bool NvmlActive { get; set; }
}

/// <summary>
/// Click-through, always-on-top FPS &amp; Hardware Telemetry HUD overlay rendered natively via GDI+
/// with zero game injection. Supports compact HUD modes (lume, bar, classic, minimal) AND the full
/// RTSS-inspired "benchmarks" layout (modeled on overlay maior.ovl with 3 arc gauges + live frametime graph).
/// </summary>
public sealed class FpsOverlayForm : Form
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

    private FpsTelemetrySnapshot _snap = new();
    private string _style = "lume"; // lume | benchmarks | bar | classic | minimal
    private string _corner = "tl";  // tl | tr | bl | br
    private float _scale = 1.0f;    // 0.60 .. 1.60
    private double _opacity = 0.94; // 0.30 .. 1.00
    private int _baseW = 340;
    private int _baseH = 56;

    public string CurrentStyle => _style;

    public FpsOverlayForm()
    {
        FormBorderStyle = FormBorderStyle.None;
        StartPosition = FormStartPosition.Manual;
        ShowInTaskbar = false;
        TopMost = true;
        DoubleBuffered = true;
        BackColor = Color.FromArgb(1, 1, 2);
        TransparencyKey = Color.FromArgb(1, 1, 2);
        Opacity = 0.94;
        ApplyLayout();
    }

    protected override bool ShowWithoutActivation => true;

    protected override CreateParams CreateParams
    {
        get
        {
            var cp = base.CreateParams;
            cp.ExStyle |= 0x08000000; // WS_EX_NOACTIVATE
            cp.ExStyle |= 0x00000020; // WS_EX_TRANSPARENT
            cp.ExStyle |= 0x00000080; // WS_EX_TOOLWINDOW
            cp.ExStyle |= 0x00000008; // WS_EX_TOPMOST
            return cp;
        }
    }

    public void Configure(string style, string corner, double scale = 1.0, double opacity = 0.94)
    {
        _style = string.IsNullOrWhiteSpace(style) ? "lume" : style.ToLowerInvariant();
        _corner = string.IsNullOrWhiteSpace(corner) ? "tl" : corner.ToLowerInvariant();
        _scale = (float)Math.Clamp(scale <= 0.05 ? 1.0 : scale, 0.60, 1.60);
        _opacity = Math.Clamp(opacity <= 0.05 ? 0.94 : opacity, 0.30, 1.00);
        Opacity = _opacity;
        ApplyLayout();
        Invalidate();
    }

    public void UpdateTelemetry(FpsTelemetrySnapshot snap)
    {
        _snap = snap;
        if (Visible)
        {
            // Do NOT spam SetWindowPos(HWND_TOPMOST) on every tick — WS_EX_TOPMOST is already set
            // on ShowOverlay(), and repeated Z-order calls can disturb Windows 11 DWM / MPO Independent Flip.
            Invalidate();
        }
    }

    public void ShowOverlay()
    {
        ApplyLayout();
        if (!Visible)
            ShowWindow(Handle, SW_SHOWNOACTIVATE);
        SetWindowPos(Handle, HWND_TOPMOST, 0, 0, 0, 0, SWP_NOMOVE | SWP_NOSIZE | SWP_NOACTIVATE);
        Invalidate();
    }

    private void ApplyLayout()
    {
        var bounds = Screen.PrimaryScreen?.Bounds ?? new Rectangle(0, 0, 1920, 1080);
        (_baseW, _baseH) = _style switch
        {
            "benchmarks" => (376, 446),
            "minimal" => (156, 44),
            "bar" => (476, 42),
            "classic" => (236, 104),
            _ => (376, 56) // lume
        };

        int scaledW = Math.Max(80, (int)Math.Round(_baseW * _scale));
        int scaledH = Math.Max(28, (int)Math.Round(_baseH * _scale));
        Size = new Size(scaledW, scaledH);

        const int margin = 18;
        int x = _corner.EndsWith('r') ? bounds.Right - Width - margin : bounds.Left + margin;
        int y = _corner.StartsWith('b') ? bounds.Bottom - Height - margin : bounds.Top + margin;
        Location = new Point(x, y);
    }

    protected override void OnPaint(PaintEventArgs e)
    {
        var g = e.Graphics;
        g.SmoothingMode = SmoothingMode.AntiAlias;
        g.TextRenderingHint = System.Drawing.Text.TextRenderingHint.ClearTypeGridFit;
        if (Math.Abs(_scale - 1.0f) > 0.005f)
            g.ScaleTransform(_scale, _scale);

        if (_style == "benchmarks")
        {
            PaintBenchmarksOverlay(g);
            return;
        }

        var rect = new Rectangle(1, 1, _baseW - 3, _baseH - 3);
        int radius = _style == "classic" ? 10 : 14;
        using var path = RoundedRect(rect, radius);

        Color bgColor = _style switch
        {
            "classic" => Color.FromArgb(205, 8, 8, 10),
            "minimal" => Color.FromArgb(185, 10, 12, 18),
            _ => Color.FromArgb(228, 12, 14, 22)
        };
        using var bg = new SolidBrush(bgColor);
        g.FillPath(bg, path);

        using var border = new Pen(Color.FromArgb(72, 255, 255, 255), 1f);
        g.DrawPath(border, path);

        string fpsText = _snap.Fps > 0.5 ? $"{Math.Round(_snap.Fps)}" : "--";
        string msText = _snap.FrameTimeMs > 0.1
            ? $"{_snap.FrameTimeMs:F1}ms"
            : (_snap.EtwAccessDenied ? "ETW🔒" : "ETW");
        string cpuText = $"{Math.Round(_snap.CpuPercent)}%";
        string ramText = _snap.RamTotalGb > 0.5 ? $"{_snap.RamUsedGb:F1}/{Math.Round(_snap.RamTotalGb):0}GB" : $"{_snap.RamUsedGb:F1}GB";

        Color fpsColor = _snap.Fps >= 58 ? Color.FromArgb(74, 222, 128)
            : _snap.Fps >= 30 ? Color.FromArgb(251, 191, 36)
            : _snap.Fps > 0.5 ? Color.FromArgb(251, 113, 133)
            : Color.FromArgb(148, 163, 184);

        using var valFont = new Font("Segoe UI", _style == "classic" ? 10.5f : 12.5f, FontStyle.Bold);
        using var lblFont = new Font("Segoe UI", 7.8f, FontStyle.Bold);
        using var mutedBrush = new SolidBrush(Color.FromArgb(156, 163, 175));
        using var fpsBrush = new SolidBrush(fpsColor);
        using var accentBrush = new SolidBrush(Color.FromArgb(56, 189, 248));

        if (_style == "minimal")
        {
            g.DrawString("FPS", lblFont, mutedBrush, 14, 15);
            g.DrawString(fpsText, valFont, fpsBrush, 44, 10);
            g.DrawString($"CPU {cpuText}", lblFont, accentBrush, 88, 15);
            return;
        }

        if (_style == "classic")
        {
            g.DrawString("FPS", lblFont, mutedBrush, 14, 12);
            g.DrawString($"{fpsText}  ({msText})", valFont, fpsBrush, 72, 8);
            g.DrawString("CPU", lblFont, mutedBrush, 14, 40);
            g.DrawString(cpuText, valFont, Brushes.White, 72, 36);
            g.DrawString("RAM", lblFont, mutedBrush, 14, 68);
            g.DrawString(ramText, valFont, accentBrush, 72, 64);
            return;
        }

        // LUME & BAR horizontal pill layouts
        int yLbl = _style == "bar" ? 13 : 10;
        int yVal = _style == "bar" ? 10 : 25;

        if (_style == "bar")
        {
            g.DrawString($"FPS {fpsText}", valFont, fpsBrush, 14, 9);
            g.DrawString($"FT {msText}", lblFont, mutedBrush, 104, 13);
            g.DrawString($"CPU {cpuText}", valFont, Brushes.White, 178, 9);
            g.DrawString($"RAM {ramText}", valFont, accentBrush, 266, 9);
            g.DrawString(DateTime.Now.ToString("HH:mm"), lblFont, mutedBrush, 418, 13);
        }
        else
        {
            g.DrawString("FPS", lblFont, mutedBrush, 16, yLbl);
            g.DrawString(fpsText, valFont, fpsBrush, 16, yVal);

            g.DrawString("FRAME", lblFont, mutedBrush, 78, yLbl);
            g.DrawString(msText, valFont, Brushes.White, 78, yVal);

            g.DrawString("CPU", lblFont, mutedBrush, 164, yLbl);
            g.DrawString(cpuText, valFont, Brushes.White, 164, yVal);

            g.DrawString("RAM", lblFont, mutedBrush, 232, yLbl);
            g.DrawString(ramText, valFont, accentBrush, 232, yVal);
        }
    }

    /// <summary>
    /// Full RTSS-style "Benchmarks" layout modeled directly on overlay maior.ovl:
    /// Left column: 3 segmented semicircular arc gauges (GPU, CPU, RAM) + giant FPS counter.
    /// Right column: "Benchmarks" header, GPU/CPU/RAM detailed telemetry, live Frametime graph, and MEDIA FPS.
    /// </summary>
    private void PaintBenchmarksOverlay(Graphics g)
    {
        var panelRect = new Rectangle(1, 1, _baseW - 3, _baseH - 3);
        using var panelPath = RoundedRect(panelRect, 12);
        using var bgBrush = new SolidBrush(Color.FromArgb(204, 6, 8, 12));
        using var borderPen = new Pen(Color.FromArgb(55, 255, 255, 255), 1f);
        g.FillPath(bgBrush, panelPath);
        g.DrawPath(borderPen, panelPath);

        // Exact palette from overlay maior.ovl
        Color cBenchRed = Color.FromArgb(255, 20, 20);
        Color cGpuGreen = Color.FromArgb(74, 234, 0);      // #4AEA00
        Color cLimeGreen = Color.FromArgb(99, 255, 15);    // #63FF0F
        Color cFtLabel = Color.FromArgb(128, 255, 128);    // #80FF80
        Color cCpuRed = Color.FromArgb(226, 28, 28);       // #E21C1C
        Color cOrange = Color.FromArgb(255, 140, 0);       // #FF8C00
        Color cRamOrange = Color.FromArgb(234, 117, 0);    // #EA7500
        Color cTrackDark = Color.FromArgb(58, 62, 70);
        Color cDivider = Color.FromArgb(38, 255, 255, 255);

        using var fBench = new Font("Segoe UI", 12.5f, FontStyle.Bold);
        using var fRowLbl = new Font("Segoe UI", 8.2f, FontStyle.Bold);
        using var fRowVal = new Font("Segoe UI", 9.6f, FontStyle.Bold);
        using var fPwrLbl = new Font("Segoe UI", 10.2f, FontStyle.Bold);
        using var fPwrVal = new Font("Segoe UI", 13.5f, FontStyle.Bold);
        using var fGaugePct = new Font("Segoe UI", 15.5f, FontStyle.Bold);
        using var fGaugeSub = new Font("Segoe UI", 7.4f, FontStyle.Bold);
        using var fHwName = new Font("Segoe UI", 10.0f, FontStyle.Bold);
        using var fHwSmall = new Font("Segoe UI", 8.2f, FontStyle.Bold);
        using var fFpsLbl = new Font("Segoe UI", 12.0f, FontStyle.Bold);
        using var fFpsBig = new Font("Segoe UI", 24.0f, FontStyle.Bold);
        using var fMediaLbl = new Font("Segoe UI", 9.4f, FontStyle.Bold);
        using var fMediaVal = new Font("Segoe UI", 11.2f, FontStyle.Bold);
        using var fFtSmall = new Font("Segoe UI", 8.0f, FontStyle.Bold);

        using var bWhite = new SolidBrush(Color.White);
        using var bRed = new SolidBrush(cBenchRed);
        using var bGpu = new SolidBrush(cGpuGreen);
        using var bLime = new SolidBrush(cLimeGreen);
        using var bFtLbl = new SolidBrush(cFtLabel);
        using var bCpu = new SolidBrush(cCpuRed);
        using var bOrange = new SolidBrush(cOrange);
        using var bRam = new SolidBrush(cRamOrange);
        using var divPen = new Pen(cDivider, 1f);

        using var sfCenter = new StringFormat { Alignment = StringAlignment.Center, LineAlignment = StringAlignment.Center };
        using var sfRight = new StringFormat { Alignment = StringAlignment.Far, LineAlignment = StringAlignment.Center };
        using var sfLeft = new StringFormat { Alignment = StringAlignment.Near, LineAlignment = StringAlignment.Center };

        int leftColW = 148;
        int rightX = leftColW + 10;
        int rightW = _baseW - rightX - 12;

        // Subtle column divider
        g.DrawLine(divPen, leftColW + 4, 12, leftColW + 4, _baseH - 12);

        // ── LEFT COLUMN: 3 Segmented 11-block Arc Gauges + Giant FPS ──
        DrawArcGauge(g, new RectangleF(14, 16, 124, 92), _snap.GpuUsage, cGpuGreen, cTrackDark,
            "GPU USAGE", fGaugePct, fGaugeSub, bWhite);
        g.DrawString(_snap.GpuName, _snap.GpuName.Length > 13 ? fHwSmall : fHwName, bGpu,
            new RectangleF(8, 106, 136, 24), sfCenter);

        DrawArcGauge(g, new RectangleF(14, 136, 124, 92), _snap.CpuPercent, cCpuRed, cTrackDark,
            "CPU USAGE", fGaugePct, fGaugeSub, bWhite);
        g.DrawString(_snap.CpuName, _snap.CpuName.Length > 13 ? fHwSmall : fHwName, bCpu,
            new RectangleF(8, 226, 136, 24), sfCenter);

        DrawArcGauge(g, new RectangleF(14, 256, 124, 92), _snap.RamPercent, cOrange, cTrackDark,
            "RAM USAGE", fGaugePct, fGaugeSub, bWhite);
        var ramTitle = _snap.RamTotalGb > 0 ? $"{Math.Round(_snap.RamTotalGb):0}GB RAM" : "RAM";
        g.DrawString(ramTitle, fHwName, bRam, new RectangleF(8, 346, 136, 24), sfCenter);

        // Bottom-left giant FPS
        g.DrawString("FPS", fFpsLbl, bGpu, new RectangleF(12, 396, 48, 32), sfLeft);
        string fpsBigStr = _snap.Fps > 0.5 ? $"{Math.Round(_snap.Fps):0}" : "--";
        g.DrawString(fpsBigStr, fFpsBig, bWhite, new RectangleF(54, 386, 92, 46), sfRight);

        // ── RIGHT COLUMN: Benchmarks Header + Telemetry Rows + Frametime Graph ──
        g.DrawString("Benchmarks", fBench, bRed, new RectangleF(rightX, 10, rightW, 22), sfCenter);

        void DrawMetricRow(int y, string label, string value, Brush valBrush)
        {
            g.DrawString(label, fRowLbl, bWhite, new RectangleF(rightX, y, rightW * 0.52f, 18), sfLeft);
            g.DrawString(value, fRowVal, valBrush, new RectangleF(rightX + rightW * 0.44f, y, rightW * 0.56f, 18), sfRight);
        }

        // GPU Block
        string gpuClk = _snap.GpuCoreClockMhz > 1 ? $"{Math.Round(_snap.GpuCoreClockMhz):0} MHz" : "-- MHz";
        string vramMb = _snap.GpuVramUsedMb > 1 ? $"{Math.Round(_snap.GpuVramUsedMb):0} MB" : "-- MB";
        string gpuTmp = _snap.GpuTempC > 1 ? $"{Math.Round(_snap.GpuTempC):0} °C" : "-- °C";
        string gpuPwr = _snap.GpuPowerW > 0.5 ? $"{Math.Round(_snap.GpuPowerW):0}W" : "--W";

        DrawMetricRow(38, "CORE CLOCK", gpuClk, bOrange);
        DrawMetricRow(58, "VRAM Usage", vramMb, bOrange);
        DrawMetricRow(78, "GPU TEMP", gpuTmp, bOrange);

        g.DrawString("GPU PWR", fPwrLbl, bLime, new RectangleF(rightX, 102, 86, 26), sfLeft);
        g.DrawString(gpuPwr, fPwrVal, bWhite, new RectangleF(rightX + 86, 100, rightW - 86, 28), sfRight);
        g.DrawLine(divPen, rightX, 134, rightX + rightW, 134);

        // CPU Block
        string cpuClk = _snap.CpuClockMhz > 1 ? $"{Math.Round(_snap.CpuClockMhz):0}MHz" : "-- MHz";
        string fanSpd = _snap.GpuFanPercent >= 0 && (_snap.NvmlActive || _snap.RtssActive) ? $"{Math.Round(_snap.GpuFanPercent):0} %" : "-- %";
        string cpuTmp = _snap.CpuTempC > 1 ? $"{Math.Round(_snap.CpuTempC):0} °C" : "-- °C";
        string cpuPwr = _snap.CpuPowerW > 0.5 ? $"{Math.Round(_snap.CpuPowerW):0}W" : "--W";

        DrawMetricRow(144, "CPU Clock", cpuClk, bOrange);
        DrawMetricRow(164, "FAN SPEED", fanSpd, bOrange);
        DrawMetricRow(184, "CPU TEMP", cpuTmp, bOrange);

        g.DrawString("CPU PWR", fPwrLbl, bCpu, new RectangleF(rightX, 212, 86, 26), sfLeft);
        g.DrawString(cpuPwr, fPwrVal, bWhite, new RectangleF(rightX + 86, 210, rightW - 86, 28), sfRight);
        g.DrawLine(divPen, rightX, 246, rightX + rightW, 246);

        // RAM & Lows Block
        string ramMb = _snap.RamUsedMb > 1 ? $"{Math.Round(_snap.RamUsedMb):0} MB" : "-- MB";
        string low01 = _snap.Low01Fps > 0.5 ? $"{Math.Round(_snap.Low01Fps):0} FPS" : "-- FPS";
        string low1 = _snap.Low1Fps > 0.5 ? $"{Math.Round(_snap.Low1Fps):0} FPS" : "-- FPS";

        DrawMetricRow(256, "RAM USAGE", ramMb, bOrange);
        DrawMetricRow(276, "0.1% Low", low01, bLime);
        DrawMetricRow(296, "1% Low", low1, bLime);

        // Live Frametime Graph (exact match to overlay maior.ovl)
        var graphRect = new RectangleF(rightX, 326, rightW, 64);
        using var graphBg = new SolidBrush(Color.FromArgb(145, 0, 0, 0));
        using var graphBorder = new Pen(Color.FromArgb(55, 255, 255, 255), 1f);
        g.FillRectangle(graphBg, graphRect);
        g.DrawRectangle(graphBorder, graphRect.X, graphRect.Y, graphRect.Width, graphRect.Height);

        g.DrawString("Frametime", fFtSmall, bFtLbl, new RectangleF(graphRect.X + 5, graphRect.Y + 3, 90, 14), sfLeft);
        string ftStr = _snap.FrameTimeMs > 0.1 ? $"{_snap.FrameTimeMs:F1} ms" : "-- ms";
        g.DrawString(ftStr, fFtSmall, bOrange, new RectangleF(graphRect.X + 95, graphRect.Y + 3, graphRect.Width - 100, 14), sfRight);

        // Subtle mid guide line
        float plotTop = graphRect.Y + 20;
        float plotH = graphRect.Height - 25;
        float plotMidY = plotTop + plotH * 0.5f;
        using var guidePen = new Pen(Color.FromArgb(30, 255, 255, 255), 1f);
        g.DrawLine(guidePen, graphRect.X + 4, plotMidY, graphRect.Right - 4, plotMidY);

        var hist = _snap.FrameTimeHistory;
        using var linePen = new Pen(cLimeGreen, 1.6f);
        if (hist != null && hist.Length >= 2)
        {
            var pts = new PointF[hist.Length];
            double maxMs = Math.Max(35.0, hist.Max() * 1.25);
            for (int i = 0; i < hist.Length; i++)
            {
                float px = graphRect.X + 4 + (float)i / (hist.Length - 1) * (graphRect.Width - 8);
                float norm = (float)Math.Clamp(hist[i] / maxMs, 0.0, 1.0);
                float py = plotTop + plotH - norm * plotH;
                pts[i] = new PointF(px, py);
            }
            g.DrawLines(linePen, pts);
        }
        else
        {
            g.DrawLine(linePen, graphRect.X + 4, plotMidY, graphRect.Right - 4, plotMidY);
        }

        // Bottom-right MEDIA FPS
        g.DrawString("MEDIA FPS", fMediaLbl, bWhite, new RectangleF(rightX, 404, 98, 24), sfLeft);
        string avgStr = _snap.AvgFps > 0.5 ? $"{Math.Round(_snap.AvgFps):0} FPS" : "-- FPS";
        g.DrawString(avgStr, fMediaVal, bGpu, new RectangleF(rightX + 96, 403, rightW - 96, 26), sfRight);
    }

    /// <summary>
    /// Draws an 11-segment semicircular arc gauge faithfully replicating RTSS OverlayEditor's animated arc sprite.
    /// </summary>
    private static void DrawArcGauge(
        Graphics g, RectangleF box, double percent, Color activeColor, Color inactiveColor,
        string subLabel, Font pctFont, Font subFont, Brush textBrush)
    {
        const int segments = 11;
        double clamped = Math.Clamp(percent, 0, 100);
        int litCount = (int)Math.Round(clamped / 100.0 * segments);

        float diameter = Math.Min(box.Width - 14, (box.Height - 10) * 1.48f);
        float cx = box.X + box.Width / 2f;
        float cy = box.Y + diameter / 2f + 10;
        var arcRect = new RectangleF(cx - diameter / 2f, cy - diameter / 2f, diameter, diameter);

        // 180-degree sweep from left (180 deg) to right (360 deg), divided into 11 crisp blocks
        float totalSweep = 198f;
        float startBase = 171f;
        float gap = 3.2f;
        float segSweep = (totalSweep - gap * (segments - 1)) / segments;

        using var activePen = new Pen(activeColor, 8.5f) { StartCap = LineCap.Flat, EndCap = LineCap.Flat };
        using var inactivePen = new Pen(inactiveColor, 8.5f) { StartCap = LineCap.Flat, EndCap = LineCap.Flat };

        for (int i = 0; i < segments; i++)
        {
            float segStart = startBase + i * (segSweep + gap);
            g.DrawArc(i < litCount ? activePen : inactivePen, arcRect, segStart, segSweep);
        }

        using var sf = new StringFormat { Alignment = StringAlignment.Center, LineAlignment = StringAlignment.Center };
        string pctStr = $"{Math.Round(clamped):0}%";
        g.DrawString(pctStr, pctFont, textBrush, new RectangleF(box.X, cy - 16, box.Width, 26), sf);
        g.DrawString(subLabel, subFont, textBrush, new RectangleF(box.X, cy + 12, box.Width, 16), sf);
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
}
