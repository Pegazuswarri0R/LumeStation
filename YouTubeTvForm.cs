using Microsoft.Web.WebView2.Core;
using Microsoft.Web.WebView2.WinForms;

namespace LumeConsole;

/// <summary>
/// Clean borderless/fullscreen YouTube TV console player (youtube.com/tv with Smart TV User-Agent).
/// Press Esc or Alt+F4 to return directly to LUME CONSOLE.
/// </summary>
internal sealed class YouTubeTvForm : Form
{
    private readonly string _userDataDir;
    private readonly WebView2 _web = new();
    private bool _closing;

    public YouTubeTvForm(string userDataDir, Icon? icon)
    {
        _userDataDir = userDataDir;
        Text = "LUME CONSOLE — YouTube TV";
        BackColor = Color.Black;
        FormBorderStyle = FormBorderStyle.None;
        StartPosition = FormStartPosition.Manual;
        Bounds = Screen.PrimaryScreen?.Bounds ?? new Rectangle(0, 0, 1920, 1080);
        if (icon != null) Icon = icon;

        var closeBtn = new Button
        {
            Text = "✕ Voltar ao LUME (Esc)",
            Width = 175,
            Height = 36,
            Top = 14,
            Left = Bounds.Width - 195,
            Anchor = AnchorStyles.Top | AnchorStyles.Right,
            FlatStyle = FlatStyle.Flat,
            BackColor = Color.FromArgb(20, 22, 32),
            ForeColor = Color.White,
            Font = new Font("Segoe UI", 9f, FontStyle.Bold),
            Cursor = Cursors.Hand
        };
        closeBtn.FlatAppearance.BorderColor = Color.FromArgb(75, 255, 255, 255);
        closeBtn.Click += (_, _) => Close();

        _web.Dock = DockStyle.Fill;
        _web.DefaultBackgroundColor = Color.Black;

        Controls.Add(closeBtn);
        Controls.Add(_web);
        closeBtn.BringToFront();

        FormClosing += (_, _) => _closing = true;
        Shown += async (_, _) => await InitAsync();
    }

    private async Task InitAsync()
    {
        try
        {
            Directory.CreateDirectory(_userDataDir);
            var env = await CoreWebView2Environment.CreateAsync(null, _userDataDir);
            if (_closing || IsDisposed) return;

            await _web.EnsureCoreWebView2Async(env);
            if (_closing || IsDisposed || _web.CoreWebView2 == null) return;

            var core = _web.CoreWebView2;
            // Smart TV User-Agent unlocks the 10-foot YouTube TV interface
            core.Settings.UserAgent = "Mozilla/5.0 (SMART-TV; LINUX; Tizen 7.0) AppleWebKit/537.36 (KHTML, like Gecko) 94.0.4606.31/7.0 TV Safari/537.36";
            core.Settings.AreDefaultContextMenusEnabled = false;

            _web.KeyDown += (_, e) =>
            {
                if (e.KeyCode == Keys.F12 || (e.Alt && e.KeyCode == Keys.F4))
                    Close();
            };

            core.Navigate("https://www.youtube.com/tv");
        }
        catch { }
    }
}
