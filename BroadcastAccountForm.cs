using System.Text.Json;
using System.Text.RegularExpressions;
using Microsoft.Web.WebView2.Core;
using Microsoft.Web.WebView2.WinForms;

namespace LumeConsole;

/// <summary>
/// Integrated WebView2 account login + automatic Stream Key / RTMP URL capture & auto-config assistant
/// for YouTube Live, Twitch, Kick, Facebook Gaming, and Instagram Live.
/// Uses persistent WebView2 profile cookies (supports 2FA / Google / OAuth securely without storing plaintext passwords).
/// </summary>
public sealed class BroadcastAccountForm : Form
{
    private readonly string _platform;
    private readonly string _platformTitle;
    private readonly string _targetUrl;
    private readonly CoreWebView2Environment _env;
    private readonly Action<string, string?, string?> _onCredentialsCaptured;
    private readonly bool _studioMonitorMode;

    private readonly WebView2 _wv = new() { Dock = DockStyle.Fill };
    private readonly Label _statusLabel = new();
    private readonly Button _btnCapture = new();
    private readonly Button _btnPaste = new();
    private readonly Button _btnApplyMeta = new();
    private readonly System.Windows.Forms.Timer _autoScanTimer = new() { Interval = 2400 };

    private string? _lastCapturedKey;
    private string? _lastClipboardSeed;
    private bool _capturedNotified;
    private string? _pendingTitle;
    private string? _pendingDesc;
    private string? _pendingGame;
    private bool _autoApplyPending;
    private bool _webReady;

    public static (string Title, string StudioUrl, string LivePanelUrl, string Hint) GetPlatformMeta(string platform) => (platform ?? "youtube").Trim().ToLowerInvariant() switch
    {
        "youtube" => (
            "YouTube Live (Studio)",
            "https://studio.youtube.com/channel/UC/livestreaming",
            "https://studio.youtube.com/channel/UC/livestreaming",
            "Faça login na sua conta Google/YouTube → clique em '⚡ Capturar Chave' ou use '⚡ Aplicar Título/Desc' para atualizar a live automaticamente!"
        ),
        "twitch" => (
            "Twitch (Creator Dashboard)",
            "https://dashboard.twitch.tv/settings/stream",
            "https://dashboard.twitch.tv/stream-manager",
            "Faça login na Twitch → capture sua chave ou gerencie título/categoria automaticamente no Gerenciador de Transmissão!"
        ),
        "kick" => (
            "Kick (Stream Dashboard)",
            "https://kick.com/dashboard/settings/stream",
            "https://kick.com/dashboard/stream",
            "Faça login na Kick → capture URL/Chave ou atualize o título da live automaticamente!"
        ),
        "facebook" => (
            "Facebook Gaming (Live Producer)",
            "https://www.facebook.com/live/producer",
            "https://www.facebook.com/live/producer",
            "Faça login no Facebook → escolha 'Software de streaming' → capture a chave ou aplique título e descrição automaticamente!"
        ),
        "instagram" => (
            "Instagram Live (Live Producer)",
            "https://www.instagram.com/live/create",
            "https://www.instagram.com/live/create",
            "Faça login no Instagram → crie a sala Live Producer → capture a chave (9:16 Vertical automático)!"
        ),
        _ => (
            "Serviço de Transmissão",
            "https://studio.youtube.com/channel/UC/livestreaming",
            "https://studio.youtube.com/channel/UC/livestreaming",
            "Faça login e capture sua Chave de Transmissão."
        )
    };

    public BroadcastAccountForm(
        string platform,
        CoreWebView2Environment env,
        Action<string, string?, string?> onCredentialsCaptured,
        bool studioMonitorMode = false,
        string? initialLiveTitle = null,
        string? initialLiveDesc = null,
        string? initialGameName = null,
        bool autoApplyMetadataOnLoad = false)
    {
        _platform = (platform ?? "youtube").Trim().ToLowerInvariant();
        _studioMonitorMode = studioMonitorMode;
        var meta = GetPlatformMeta(_platform);
        _platformTitle = meta.Title;
        _targetUrl = studioMonitorMode ? meta.LivePanelUrl : meta.StudioUrl;
        _env = env;
        _onCredentialsCaptured = onCredentialsCaptured;
        _pendingTitle = initialLiveTitle;
        _pendingDesc = initialLiveDesc;
        _pendingGame = initialGameName;
        _autoApplyPending = autoApplyMetadataOnLoad && !string.IsNullOrWhiteSpace(initialLiveTitle);

        Text = studioMonitorMode
            ? $"LumeStation — Painel ao Vivo · {_platformTitle}"
            : $"LumeStation — Conectar & Auto-Configurar · {_platformTitle}";
        Size = new Size(1240, 820);
        MinimumSize = new Size(920, 620);
        StartPosition = FormStartPosition.CenterParent;
        BackColor = Color.FromArgb(11, 14, 22);
        ForeColor = Color.White;

        var bar = new Panel
        {
            Dock = DockStyle.Top,
            Height = 58,
            BackColor = Color.FromArgb(15, 20, 34),
            Padding = new Padding(12, 8, 12, 8)
        };

        var titleLbl = new Label
        {
            Text = studioMonitorMode ? $"📺 {_platformTitle}" : $"🔑 Conectar {_platformTitle}",
            ForeColor = Color.White,
            Font = new Font("Segoe UI", 10.5f, FontStyle.Bold),
            AutoSize = true,
            Location = new Point(12, 8)
        };

        _statusLabel.Text = meta.Hint;
        _statusLabel.ForeColor = Color.FromArgb(148, 163, 184);
        _statusLabel.Font = new Font("Segoe UI", 8.5f, FontStyle.Regular);
        _statusLabel.AutoSize = false;
        _statusLabel.Size = new Size(640, 20);
        _statusLabel.Location = new Point(12, 31);
        _statusLabel.AutoEllipsis = true;

        var rightFlow = new FlowLayoutPanel
        {
            Dock = DockStyle.Right,
            AutoSize = true,
            FlowDirection = FlowDirection.LeftToRight,
            WrapContents = false,
            Padding = new Padding(0, 6, 0, 0),
            BackColor = Color.Transparent
        };

        _btnCapture.Text = "⚡ Capturar Chave & Auto-Configurar";
        _btnCapture.AutoSize = true;
        _btnCapture.FlatStyle = FlatStyle.Flat;
        _btnCapture.BackColor = Color.FromArgb(16, 185, 129);
        _btnCapture.ForeColor = Color.White;
        _btnCapture.Font = new Font("Segoe UI", 9f, FontStyle.Bold);
        _btnCapture.FlatAppearance.BorderSize = 0;
        _btnCapture.Padding = new Padding(10, 4, 10, 4);
        _btnCapture.Cursor = Cursors.Hand;
        _btnCapture.Click += async (_, _) => await TryCaptureFromPageAsync(manualClick: true);

        _btnPaste.Text = "📋 Usar Chave Copiada";
        _btnPaste.AutoSize = true;
        _btnPaste.FlatStyle = FlatStyle.Flat;
        _btnPaste.BackColor = Color.FromArgb(30, 41, 59);
        _btnPaste.ForeColor = Color.FromArgb(226, 232, 240);
        _btnPaste.Font = new Font("Segoe UI", 9f, FontStyle.Bold);
        _btnPaste.FlatAppearance.BorderColor = Color.FromArgb(56, 189, 248);
        _btnPaste.Padding = new Padding(8, 4, 8, 4);
        _btnPaste.Cursor = Cursors.Hand;
        _btnPaste.Click += (_, _) => TryCaptureFromClipboard(manualClick: true);

        _btnApplyMeta.Text = "⚡ Atualizar Título & Descrição";
        _btnApplyMeta.AutoSize = true;
        _btnApplyMeta.FlatStyle = FlatStyle.Flat;
        _btnApplyMeta.BackColor = Color.FromArgb(37, 99, 235);
        _btnApplyMeta.ForeColor = Color.White;
        _btnApplyMeta.Font = new Font("Segoe UI", 9f, FontStyle.Bold);
        _btnApplyMeta.FlatAppearance.BorderSize = 0;
        _btnApplyMeta.Padding = new Padding(10, 4, 10, 4);
        _btnApplyMeta.Cursor = Cursors.Hand;
        _btnApplyMeta.Visible = !string.IsNullOrWhiteSpace(_pendingTitle) || _studioMonitorMode;
        _btnApplyMeta.Click += async (_, _) =>
        {
            if (!string.IsNullOrWhiteSpace(_pendingTitle))
                await ApplyLiveMetadataAsync(_pendingTitle!, _pendingDesc ?? "", _pendingGame ?? "", autoSave: true);
            else
                SetStatus("Inicie uma transmissão ou abra um jogo para gerar o título e a descrição automaticamente.", Color.FromArgb(251, 191, 36));
        };

        var btnCopyDesc = new Button
        {
            Text = "📋 Desc.",
            AutoSize = true,
            FlatStyle = FlatStyle.Flat,
            BackColor = Color.FromArgb(30, 41, 59),
            ForeColor = Color.FromArgb(226, 232, 240),
            Font = new Font("Segoe UI", 8.5f, FontStyle.Bold),
            Padding = new Padding(7, 4, 7, 4),
            Cursor = Cursors.Hand,
            Visible = !string.IsNullOrWhiteSpace(_pendingDesc) || _studioMonitorMode
        };
        btnCopyDesc.FlatAppearance.BorderColor = Color.FromArgb(56, 189, 248);
        btnCopyDesc.Click += (_, _) =>
        {
            try
            {
                if (!string.IsNullOrWhiteSpace(_pendingDesc))
                {
                    Clipboard.SetText(_pendingDesc);
                    SetStatus("📋 Descrição (com specs do PC + link do LumeStation) copiada!", Color.FromArgb(74, 222, 128));
                }
            }
            catch { }
        };

        var btnReload = new Button
        {
            Text = "↻",
            Width = 34,
            Height = 30,
            FlatStyle = FlatStyle.Flat,
            BackColor = Color.FromArgb(30, 41, 59),
            ForeColor = Color.White,
            Cursor = Cursors.Hand
        };
        btnReload.FlatAppearance.BorderSize = 0;
        btnReload.Click += (_, _) => { try { _wv.CoreWebView2?.Reload(); } catch { } };

        rightFlow.Controls.Add(_btnApplyMeta);
        rightFlow.Controls.Add(btnCopyDesc);
        rightFlow.Controls.Add(_btnCapture);
        rightFlow.Controls.Add(_btnPaste);
        rightFlow.Controls.Add(btnReload);

        bar.Controls.Add(rightFlow);
        bar.Controls.Add(titleLbl);
        bar.Controls.Add(_statusLabel);

        Controls.Add(_wv);
        Controls.Add(bar);

        try { _lastClipboardSeed = Clipboard.ContainsText() ? Clipboard.GetText()?.Trim() : null; } catch { }

        _autoScanTimer.Tick += async (_, _) =>
        {
            if (IsDisposed || !Visible) return;
            try
            {
                // Also detect if user clicked the platform's native "Copy" button for Stream Key!
                TryCaptureFromClipboard(manualClick: false);
                if (!_capturedNotified)
                    await TryCaptureFromPageAsync(manualClick: false);
            }
            catch { }
        };

        Load += async (_, _) => { try { await InitWebViewAsync(); } catch { } };
        FormClosing += (_, _) => _autoScanTimer.Stop();
    }

    private async Task InitWebViewAsync()
    {
        try
        {
            await _wv.EnsureCoreWebView2Async(_env);
            _wv.CoreWebView2.Settings.AreDefaultContextMenusEnabled = true;
            _wv.CoreWebView2.Settings.IsStatusBarEnabled = false;
            _wv.CoreWebView2.NewWindowRequested += (_, e) =>
            {
                // Keep OAuth popups working cleanly when needed, or navigate same window for studio links
                if (!string.IsNullOrWhiteSpace(e.Uri) &&
                    !e.Uri.Contains("accounts.google", StringComparison.OrdinalIgnoreCase) &&
                    !e.Uri.Contains("oauth", StringComparison.OrdinalIgnoreCase))
                {
                    e.Handled = true;
                    _wv.CoreWebView2.Navigate(e.Uri);
                }
            };
            _wv.CoreWebView2.NavigationCompleted += async (_, _) =>
            {
                try
                {
                    _webReady = true;
                    if (_autoApplyPending && !string.IsNullOrWhiteSpace(_pendingTitle))
                    {
                        _autoApplyPending = false;
                        await Task.Delay(3200);
                        if (!IsDisposed && _wv.CoreWebView2 != null)
                            await ApplyLiveMetadataAsync(_pendingTitle!, _pendingDesc ?? "", _pendingGame ?? "", autoSave: true);
                    }
                }
                catch { }
            };
            _wv.CoreWebView2.Navigate(_targetUrl);
            _autoScanTimer.Start();
        }
        catch (Exception ex)
        {
            _statusLabel.Text = $"Erro ao abrir navegador integrado: {ex.Message}";
        }
    }

    /// <summary>
    /// Automates updating the active live stream Title, Game/Category, and Description (with PC specs + LumeStation GitHub link)
    /// directly inside the logged-in platform dashboard (YouTube Studio, Twitch Stream Manager, Kick, Facebook Gaming).
    /// </summary>
    public async Task<(bool Ok, string Message)> ApplyLiveMetadataAsync(string title, string description, string gameName, bool autoSave = true)
    {
        _pendingTitle = title;
        _pendingDesc = description;
        _pendingGame = gameName;
        _btnApplyMeta.Visible = true;

        if (!_webReady || _wv.CoreWebView2 == null || IsDisposed)
        {
            _autoApplyPending = true;
            SetStatus($"⏳ Aguardando painel carregar para aplicar \"{title}\"...", Color.FromArgb(56, 189, 248));
            return (true, "Agendado para aplicar assim que o painel carregar.");
        }

        SetStatus($"⚡ Aplicando título e descrição de \"{gameName}\" no painel...", Color.FromArgb(56, 189, 248));
        try
        {
            var payloadJson = JsonSerializer.Serialize(new { platform = _platform, title, description, gameName, autoSave });
            var script = $$"""
                (async () => {
                  const cfg = {{payloadJson}};
                  const sleep = (ms) => new Promise(r => setTimeout(r, ms));
                  const walkAll = (root, out = []) => {
                    if (!root) return out;
                    const els = root.querySelectorAll ? root.querySelectorAll('*') : [];
                    for (const el of els) {
                      out.push(el);
                      if (el.shadowRoot) walkAll(el.shadowRoot, out);
                    }
                    return out;
                  };
                  const setFieldVal = (el, val) => {
                    if (!el) return false;
                    el.focus();
                    if (el.isContentEditable || el.getAttribute('contenteditable') === 'true') {
                      el.textContent = val;
                      el.dispatchEvent(new InputEvent('input', { bubbles: true, data: val, inputType: 'insertText' }));
                      el.dispatchEvent(new Event('change', { bubbles: true }));
                      el.blur();
                      return true;
                    }
                    const proto = el.tagName === 'TEXTAREA' ? HTMLTextAreaElement.prototype : HTMLInputElement.prototype;
                    const desc = Object.getOwnPropertyDescriptor(proto, 'value');
                    if (desc && desc.set) desc.set.call(el, val);
                    else el.value = val;
                    el.dispatchEvent(new Event('input', { bubbles: true }));
                    el.dispatchEvent(new Event('change', { bubbles: true }));
                    el.blur();
                    return true;
                  };

                  let updatedTitle = false;
                  let updatedDesc = false;
                  let updatedGame = false;
                  let saved = false;

                  // 1) Open Edit Modal if needed (YouTube Studio / Twitch Stream Manager / Kick)
                  let all = walkAll(document);
                  const editBtn = all.find(el => {
                    const tag = (el.tagName || '').toLowerCase();
                    if (tag !== 'button' && tag !== 'ytcp-button' && el.getAttribute('role') !== 'button') return false;
                    const txt = ((el.textContent || '') + ' ' + (el.getAttribute('aria-label') || '') + ' ' + (el.id || '')).trim().toLowerCase();
                    if (cfg.platform === 'youtube') return el.id === 'edit-button' || txt === 'editar' || txt === 'edit' || txt.includes('editar detalhes') || txt.includes('edit stream');
                    if (cfg.platform === 'twitch') return txt.includes('editar informações da transmissão') || txt.includes('edit stream info');
                    if (cfg.platform === 'kick') return txt.includes('edit stream info') || txt.includes('editar informações') || txt.includes('editar transmissão');
                    return false;
                  });
                  if (editBtn) {
                    editBtn.click();
                    await sleep(1100);
                    all = walkAll(document);
                  }

                  // 2) Locate and fill Title, Description & Game inputs across Shadow DOM / React / Polymer
                  const candidates = all.filter(el => {
                    const tag = (el.tagName || '').toLowerCase();
                    return tag === 'input' || tag === 'textarea' || el.isContentEditable || el.getAttribute('contenteditable') === 'true';
                  });

                  for (const el of candidates) {
                    const r = el.getBoundingClientRect ? el.getBoundingClientRect() : { width: 0, height: 0 };
                    if (r.width < 20 || r.height < 12) continue;
                    const hostId = (el.closest?.('[id]')?.id || '').toLowerCase();
                    const hint = ((el.id || '') + ' ' + (el.name || '') + ' ' + (el.placeholder || '') + ' ' + (el.getAttribute('aria-label') || '') + ' ' + hostId).toLowerCase();

                    if (!updatedTitle && (hostId.includes('title-textarea') || hint.includes('título') || hint.includes('title')) && !hint.includes('game') && !hint.includes('jogo') && !hint.includes('subtitle')) {
                      updatedTitle = setFieldVal(el, cfg.title);
                    } else if (!updatedDesc && (hostId.includes('description-textarea') || hint.includes('descrição') || hint.includes('description') || hint.includes('tell viewers') || hint.includes('fale sobre'))) {
                      updatedDesc = setFieldVal(el, cfg.description);
                    } else if (!updatedGame && cfg.gameName && (hint.includes('título do jogo') || hint.includes('game title') || hint.includes('categoria') || hint.includes('category') || hint.includes('search for a category'))) {
                      updatedGame = setFieldVal(el, cfg.gameName);
                    }
                  }

                  // 3) Click Save / Done if at least Title or Description was updated
                  if (cfg.autoSave && (updatedTitle || updatedDesc || updatedGame)) {
                    await sleep(600);
                    const allAfter = walkAll(document);
                    const saveBtn = allAfter.find(el => {
                      const tag = (el.tagName || '').toLowerCase();
                      if (tag !== 'button' && tag !== 'ytcp-button' && el.getAttribute('role') !== 'button') return false;
                      if (el.disabled || el.getAttribute('aria-disabled') === 'true') return false;
                      const txt = ((el.textContent || '') + ' ' + (el.getAttribute('aria-label') || '') + ' ' + (el.id || '')).trim().toLowerCase();
                      return el.id === 'save-button' || txt === 'salvar' || txt === 'save' || txt === 'concluído' || txt === 'done' || txt === 'atualizar' || txt === 'update';
                    });
                    if (saveBtn) {
                      saveBtn.click();
                      saved = true;
                    }
                  }

                  return JSON.stringify({ updatedTitle, updatedDesc, updatedGame, saved });
                })();
                """;

            var raw = await _wv.CoreWebView2.ExecuteScriptAsync(script);
            if (!string.IsNullOrWhiteSpace(raw) && raw != "null")
            {
                var jsonStr = JsonSerializer.Deserialize<string>(raw);
                if (!string.IsNullOrWhiteSpace(jsonStr))
                {
                    using var doc = JsonDocument.Parse(jsonStr);
                    var r = doc.RootElement;
                    bool ut = r.TryGetProperty("updatedTitle", out var e1) && e1.GetBoolean();
                    bool ud = r.TryGetProperty("updatedDesc", out var e2) && e2.GetBoolean();
                    bool ug = r.TryGetProperty("updatedGame", out var e3) && e3.GetBoolean();
                    bool sv = r.TryGetProperty("saved", out var e4) && e4.GetBoolean();
                    if (ut || ud || ug)
                    {
                        var parts = new List<string>();
                        if (ut) parts.Add("Título");
                        if (ud) parts.Add("Descrição + Specs + GitHub");
                        if (ug) parts.Add("Jogo");
                        var msg = $"✅ {string.Join(", ", parts)} preenchido(s){(sv ? " e salvo(s) automaticamente!" : " — clique em Salvar no painel!")}";
                        SetStatus(msg, Color.FromArgb(74, 222, 128));
                        return (true, msg);
                    }
                }
            }

            SetStatus("ℹ Faça login ou abra a edição da live no painel e clique em '⚡ Atualizar Título & Descrição' (ou use 📋 Desc.).", Color.FromArgb(251, 191, 36));
            return (false, "Campos de edição não visíveis no momento; use o botão '⚡ Atualizar Título & Descrição' quando o painel estiver logado.");
        }
        catch (Exception ex)
        {
            SetStatus($"Erro na automação do painel: {ex.Message}", Color.FromArgb(248, 113, 113));
            return (false, ex.Message);
        }
    }

    private void TryCaptureFromClipboard(bool manualClick)
    {
        try
        {
            if (!Clipboard.ContainsText())
            {
                if (manualClick) SetStatus("Copie a Chave de Transmissão no site primeiro e clique novamente.", Color.FromArgb(251, 191, 36));
                return;
            }
            var txt = (Clipboard.GetText() ?? "").Trim();
            if (string.IsNullOrWhiteSpace(txt)) return;
            if (!manualClick && string.Equals(txt, _lastClipboardSeed, StringComparison.Ordinal)) return;

            if (LooksLikeStreamKey(_platform, txt) || (manualClick && txt.Length >= 8 && txt.Length <= 220 && !txt.Contains(' ') && !txt.StartsWith("http", StringComparison.OrdinalIgnoreCase)))
            {
                _lastClipboardSeed = txt;
                ApplyCaptured(txt, null, "Chave detectada da área de transferência");
            }
            else if (manualClick && txt.StartsWith("rtmp", StringComparison.OrdinalIgnoreCase))
            {
                _lastClipboardSeed = txt;
                ApplyCaptured(null, txt, "URL RTMP detectada da área de transferência");
            }
            else if (manualClick)
            {
                SetStatus("O texto copiado não parece uma Chave de Transmissão válida. Clique em 'Copiar' na chave do site.", Color.FromArgb(251, 191, 36));
            }
        }
        catch { }
    }

    private async Task TryCaptureFromPageAsync(bool manualClick)
    {
        if (_wv.CoreWebView2 == null || IsDisposed) return;
        try
        {
            // Deep DOM + Shadow DOM scanner (works on YouTube Studio Web Components, Twitch, Kick, Facebook & Instagram!)
            const string script = """
                (() => {
                  const found = { key: '', server: '', loggedIn: false, url: location.href };
                  const host = location.hostname.toLowerCase();
                  if (host.includes('studio.youtube.com') && !location.href.includes('accounts.google')) found.loggedIn = true;
                  if (host.includes('dashboard.twitch.tv') && !location.pathname.includes('login')) found.loggedIn = true;
                  if (host.includes('kick.com') && location.pathname.includes('dashboard')) found.loggedIn = true;
                  if (host.includes('facebook.com') && location.pathname.includes('live/producer')) found.loggedIn = true;
                  if (host.includes('instagram.com') && location.pathname.includes('live')) found.loggedIn = true;

                  const inputs = [];
                  function walk(root) {
                    if (!root) return;
                    const els = root.querySelectorAll ? root.querySelectorAll('input, textarea') : [];
                    for (const el of els) inputs.push(el);
                    const all = root.querySelectorAll ? root.querySelectorAll('*') : [];
                    for (const el of all) {
                      if (el.shadowRoot) walk(el.shadowRoot);
                    }
                  }
                  walk(document);

                  const ytKeyRe = /^[a-z0-9]{4}-[a-z0-9]{4}-[a-z0-9]{4}-[a-z0-9]{4}(-[a-z0-9]{4})?$/i;
                  const twitchKeyRe = /^live_[0-9]+_[A-Za-z0-9]{15,}$/;
                  const kickKeyRe = /^sk_[A-Za-z0-9_\-]{12,}$/;
                  const fbKeyRe = /^FB-[A-Za-z0-9_\-]{12,}$/;
                  const rtmpRe = /^rtmps?:\/\/[^\s"']+$/i;

                  for (const inp of inputs) {
                    const val = String(inp.value || '').trim();
                    if (!val || val.length < 8 || val.length > 260) continue;
                    if (!found.server && rtmpRe.test(val)) {
                      found.server = val;
                      continue;
                    }
                    const hint = ((inp.name || '') + ' ' + (inp.id || '') + ' ' + (inp.placeholder || '') + ' ' + (inp.getAttribute('aria-label') || '')).toLowerCase();
                    if (ytKeyRe.test(val) || twitchKeyRe.test(val) || kickKeyRe.test(val) || fbKeyRe.test(val)) {
                      found.key = val;
                    } else if (!found.key && (hint.includes('stream key') || hint.includes('chave') || hint.includes('stream_key') || hint.includes('streamkey')) && !val.includes(' ') && !val.startsWith('http')) {
                      found.key = val;
                    }
                  }
                  return JSON.stringify(found);
                })();
                """;

            var raw = await _wv.CoreWebView2.ExecuteScriptAsync(script);
            if (string.IsNullOrWhiteSpace(raw) || raw == "null") return;
            var jsonStr = JsonSerializer.Deserialize<string>(raw);
            if (string.IsNullOrWhiteSpace(jsonStr)) return;

            using var doc = JsonDocument.Parse(jsonStr);
            var root = doc.RootElement;
            var key = root.TryGetProperty("key", out var kEl) ? (kEl.GetString() ?? "").Trim() : "";
            var srv = root.TryGetProperty("server", out var sEl) ? (sEl.GetString() ?? "").Trim() : "";
            var loggedIn = root.TryGetProperty("loggedIn", out var lEl) && lEl.GetBoolean();

            if (!string.IsNullOrWhiteSpace(key))
            {
                if (!string.Equals(key, _lastCapturedKey, StringComparison.Ordinal) || manualClick)
                {
                    ApplyCaptured(key, string.IsNullOrWhiteSpace(srv) ? null : srv, "Chave capturada automaticamente da página");
                }
                return;
            }

            if (manualClick)
            {
                if (loggedIn)
                    SetStatus("Logado! Clique no botão 'Copiar' da Chave de Transmissão na página — o LumeStation detecta na hora!", Color.FromArgb(56, 189, 248));
                else
                    SetStatus("Faça login na sua conta na página abaixo e depois clique em '⚡ Capturar Chave' ou em 'Copiar' no site.", Color.FromArgb(251, 191, 36));
            }
        }
        catch { }
    }

    private void ApplyCaptured(string? key, string? serverUrl, string sourceMsg)
    {
        if (!string.IsNullOrWhiteSpace(key)) _lastCapturedKey = key;
        _capturedNotified = true;
        _onCredentialsCaptured(_platform, key, serverUrl);
        SetStatus($"✅ {sourceMsg}! {_platformTitle} conectado e auto-configurado para o seu PC!", Color.FromArgb(74, 222, 128));
        _btnCapture.Text = "✅ Conectado & Auto-Configurado!";
        _btnCapture.BackColor = Color.FromArgb(22, 163, 74);
    }

    private void SetStatus(string text, Color color)
    {
        if (IsDisposed) return;
        _statusLabel.Text = text;
        _statusLabel.ForeColor = color;
    }

    private static bool LooksLikeStreamKey(string platform, string txt)
    {
        if (string.IsNullOrWhiteSpace(txt) || txt.Length < 10 || txt.Length > 240 || txt.Contains(' ') || txt.Contains('\n'))
            return false;
        if (txt.StartsWith("http://", StringComparison.OrdinalIgnoreCase) || txt.StartsWith("https://", StringComparison.OrdinalIgnoreCase))
            return false;
        return platform switch
        {
            "youtube" => Regex.IsMatch(txt, @"^[a-z0-9]{4}-[a-z0-9]{4}-[a-z0-9]{4}-[a-z0-9]{4}(-[a-z0-9]{4})?$", RegexOptions.IgnoreCase),
            "twitch" => txt.StartsWith("live_", StringComparison.OrdinalIgnoreCase),
            "kick" => txt.StartsWith("sk_", StringComparison.OrdinalIgnoreCase),
            "facebook" => txt.StartsWith("FB-", StringComparison.OrdinalIgnoreCase),
            "instagram" => txt.Length >= 16 && !txt.StartsWith("rtmp", StringComparison.OrdinalIgnoreCase),
            _ => txt.Length >= 14
        };
    }
}
