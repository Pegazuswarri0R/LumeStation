using System.Runtime.InteropServices;
using System.Text.Json;
using System.Windows.Forms;

namespace LumeConsole.Services;

public sealed class HotkeyBindingDto
{
    public string ActionId { get; set; } = "";
    public string Label { get; set; } = "";
    public string Description { get; set; } = "";
    public string Icon { get; set; } = "⌨";
    public string Category { get; set; } = "gamer"; // gamer | overlay | system
    public bool Ctrl { get; set; }
    public bool Alt { get; set; }
    public bool Shift { get; set; }
    public bool Win { get; set; }
    public int Vk { get; set; } // Win32 Virtual-Key code
    public string KeyName { get; set; } = "";
    public bool Enabled { get; set; } = true;
    public bool FixedEmergency { get; set; } = false;
    public bool Registered { get; set; }
    public string? ConflictMessage { get; set; }

    public string DisplayText => BuildDisplayText();

    private string BuildDisplayText()
    {
        if (!Enabled || Vk <= 0) return "Desativado";
        var parts = new List<string>(5);
        if (Ctrl) parts.Add("Ctrl");
        if (Alt) parts.Add("Alt");
        if (Shift) parts.Add("Shift");
        if (Win) parts.Add("Win");
        parts.Add(string.IsNullOrWhiteSpace(KeyName) ? GlobalHotkeyService.VkToLabel(Vk) : KeyName);
        return string.Join(" + ", parts);
    }
}

public sealed class GlobalHotkeysConfigDto
{
    public bool GlobalEnabled { get; set; } = true;
    /// <summary>
    /// Controls how the gamepad triggers the Top Quick Access Bar during games:
    /// "lb_rb_up" (default: LB + RB + Digital D-Pad Up toggles QAM) |
    /// "guide_qam" (1 tap on Guide toggles QAM; LB+RB+Start opens full LumeStation) |
    /// "lb_rb_start" (LB+RB+Start toggles QAM; Guide opens full LumeStation) |
    /// "disabled"
    /// </summary>
    public string GamepadQamMode { get; set; } = "lb_rb_up";
    public List<HotkeyBindingDto> Bindings { get; set; } = new();
}

/// <summary>
/// Manages user-configurable global Windows hotkeys (Win32 RegisterHotKey — 0% CPU overhead, anti-cheat safe),
/// live re-registration without restarting, conflict detection, temporary suspension while recording a new shortcut,
/// and per-profile persistence in hotkeys.json.
/// </summary>
public sealed class GlobalHotkeyService : IDisposable
{
    [DllImport("user32.dll", SetLastError = true)]
    private static extern bool RegisterHotKey(IntPtr hWnd, int id, uint fsModifiers, uint vk);

    [DllImport("user32.dll", SetLastError = true)]
    private static extern bool UnregisterHotKey(IntPtr hWnd, int id);

    private const uint MOD_ALT = 0x0001;
    private const uint MOD_CONTROL = 0x0002;
    private const uint MOD_SHIFT = 0x0004;
    private const uint MOD_WIN = 0x0008;
    private const uint MOD_NOREPEAT = 0x4000;

    private const int BaseHotkeyId = 9200;

    private static readonly JsonSerializerOptions JsonOpts = new()
    {
        WriteIndented = true,
        PropertyNamingPolicy = JsonNamingPolicy.CamelCase,
        PropertyNameCaseInsensitive = true
    };

    private readonly SettingsStore _store;
    private readonly Dictionary<int, string> _idToAction = new();
    private IntPtr _hwnd = IntPtr.Zero;
    private bool _suspended;
    private GlobalHotkeysConfigDto _config = new();

    public GlobalHotkeysConfigDto Config => _config;
    public bool IsSuspended => _suspended;

    public GlobalHotkeyService(SettingsStore store)
    {
        _store = store;
        ReloadForActiveProfile();
    }

    public static List<HotkeyBindingDto> CreateDefaultBindings() =>
    [
        new()
        {
            ActionId = "qam_toggle",
            Label = "Barra Rápida Console OS",
            Description = "Abre/fecha a Barra Superior Gamer sobreposta por cima de qualquer jogo (estilo Xbox Game Bar)",
            Icon = "🎛",
            Category = "gamer",
            Ctrl = true, Shift = true, Vk = (int)Keys.G, KeyName = "G", Enabled = true
        },
        new()
        {
            ActionId = "live_toggle",
            Label = "Transmissão ao Vivo (Iniciar / Parar)",
            Description = "Inicia ou encerra sua Live (Motor OBS Zero-Copy GPU) sem dar Alt+Tab",
            Icon = "🔴",
            Category = "gamer",
            Ctrl = true, Shift = true, Vk = (int)Keys.L, KeyName = "L", Enabled = true
        },
        new()
        {
            ActionId = "record_toggle",
            Label = "Gravação Local (Iniciar / Salvar)",
            Description = "Grava sua gameplay em qualidade máxima (Zero-Copy GPU) direto na sua pasta",
            Icon = "⏺",
            Category = "gamer",
            Ctrl = true, Shift = true, Vk = (int)Keys.R, KeyName = "R", Enabled = true
        },
        new()
        {
            ActionId = "gamemode_toggle",
            Label = "Modo Jogo (Ativar / Restaurar)",
            Description = "Ativa ou desativa a otimização reversível de CPU/processos durante a partida",
            Icon = "🚀",
            Category = "gamer",
            Ctrl = true, Shift = true, Vk = (int)Keys.M, KeyName = "M", Enabled = true
        },
        new()
        {
            ActionId = "framegen_toggle",
            Label = "Gerador de Quadros (MFG Super Motion)",
            Description = "Liga ou desliga o gerador de quadros MFG Super Motion (x2/x3/x4) ao vivo por cima do jogo",
            Icon = "⚡",
            Category = "gamer",
            Ctrl = true, Shift = true, Vk = (int)Keys.F, KeyName = "F", Enabled = true
        },
        new()
        {
            ActionId = "ram_clean",
            Label = "Limpar Memória RAM Agora",
            Description = "Libera memória RAM e Standby List (estilo ISLC) instantaneamente durante a partida",
            Icon = "🧹",
            Category = "gamer",
            Ctrl = true, Shift = true, Vk = (int)Keys.B, KeyName = "B", Enabled = true
        },
        new()
        {
            ActionId = "screenshot_capture",
            Label = "Capturar Tela (Screenshot → Galeria)",
            Description = "Salva uma foto instantânea da tela/jogo na Galeria organizada por jogo (também: Guide + RB)",
            Icon = "📸",
            Category = "gamer",
            Ctrl = true, Shift = true, Vk = (int)Keys.S, KeyName = "S", Enabled = true
        },
        new()
        {
            ActionId = "fps_toggle",
            Label = "Overlay de FPS & Hardware",
            Description = "Liga ou desliga o HUD transparente de FPS / Benchmarks por cima de qualquer jogo (F9 / Shift+F9 troca estilo)",
            Icon = "📊",
            Category = "overlay",
            Ctrl = false, Shift = false, Vk = (int)Keys.F9, KeyName = "F9", Enabled = true
        },
        new()
        {
            ActionId = "audio_overlay_toggle",
            Label = "Player de Música Sobreposto",
            Description = "Mostra ou oculta o mini player transparente de música por cima dos jogos",
            Icon = "🎵",
            Category = "overlay",
            Ctrl = true, Shift = true, Vk = (int)Keys.F10, KeyName = "F10", Enabled = true
        },
        new()
        {
            ActionId = "pip_ghost_toggle",
            Label = "PIP Modo Fantasma (Click-Through)",
            Description = "Faz cliques passarem direto pelo vídeo PIP para o jogo sem perder o controle",
            Icon = "👻",
            Category = "overlay",
            Ctrl = true, Shift = true, Vk = (int)Keys.P, KeyName = "P", Enabled = true
        },
        new()
        {
            ActionId = "close_game",
            Label = "Encerrar Jogo Atual",
            Description = "Fecha o jogo em execução com segurança e retorna automaticamente ao LumeStation",
            Icon = "⏹",
            Category = "system",
            Ctrl = true, Shift = true, Vk = (int)Keys.End, KeyName = "End", Enabled = true
        },
        new()
        {
            ActionId = "return_desktop",
            Label = "Voltar à Área de Trabalho do Windows",
            Description = "Atalho de emergência do Modo Console OS: minimiza o console e libera o Windows imediatamente",
            Icon = "🖥",
            Category = "system",
            Ctrl = true, Alt = true, Shift = true, Vk = (int)Keys.D, KeyName = "D", Enabled = true,
            FixedEmergency = true
        }
    ];

    public void ReloadForActiveProfile()
    {
        var defaults = CreateDefaultBindings();
        try
        {
            if (File.Exists(_store.HotkeysConfigPath))
            {
                var loaded = JsonSerializer.Deserialize<GlobalHotkeysConfigDto>(
                    File.ReadAllText(_store.HotkeysConfigPath), JsonOpts);
                if (loaded != null)
                {
                    var byId = (loaded.Bindings ?? new())
                        .Where(b => !string.IsNullOrWhiteSpace(b.ActionId))
                        .GroupBy(b => b.ActionId, StringComparer.OrdinalIgnoreCase)
                        .ToDictionary(g => g.Key, g => g.First(), StringComparer.OrdinalIgnoreCase);

                    // Merge with defaults so newly added actions always appear while keeping user edits
                    var merged = new List<HotkeyBindingDto>(defaults.Count);
                    foreach (var def in defaults)
                    {
                        if (byId.TryGetValue(def.ActionId, out var user))
                        {
                            def.Ctrl = user.Ctrl;
                            def.Alt = user.Alt;
                            def.Shift = user.Shift;
                            def.Win = user.Win;
                            def.Vk = user.Vk;
                            def.KeyName = string.IsNullOrWhiteSpace(user.KeyName) ? VkToLabel(user.Vk) : user.KeyName;
                            def.Enabled = def.FixedEmergency ? true : user.Enabled;
                        }
                        merged.Add(def);
                    }

                    loaded.Bindings = merged;
                    if (string.IsNullOrWhiteSpace(loaded.GamepadQamMode))
                        loaded.GamepadQamMode = "guide_qam";
                    _config = loaded;
                    if (_hwnd != IntPtr.Zero) ApplyRegistration();
                    return;
                }
            }
        }
        catch { }

        _config = new GlobalHotkeysConfigDto
        {
            GlobalEnabled = true,
            GamepadQamMode = "guide_qam",
            Bindings = defaults
        };
        if (_hwnd != IntPtr.Zero) ApplyRegistration();
    }

    public void AttachWindow(IntPtr hwnd)
    {
        _hwnd = hwnd;
        ApplyRegistration();
    }

    public void SetSuspended(bool suspended)
    {
        if (_suspended == suspended) return;
        _suspended = suspended;
        if (_suspended) UnregisterAll();
        else ApplyRegistration();
    }

    public GlobalHotkeysConfigDto SaveConfig(GlobalHotkeysConfigDto incoming)
    {
        var defaults = CreateDefaultBindings();
        var byId = (incoming?.Bindings ?? new())
            .Where(b => !string.IsNullOrWhiteSpace(b.ActionId))
            .GroupBy(b => b.ActionId, StringComparer.OrdinalIgnoreCase)
            .ToDictionary(g => g.Key, g => g.First(), StringComparer.OrdinalIgnoreCase);

        var merged = new List<HotkeyBindingDto>(defaults.Count);
        foreach (var def in defaults)
        {
            if (byId.TryGetValue(def.ActionId, out var user))
            {
                if (!def.FixedEmergency)
                {
                    def.Ctrl = user.Ctrl;
                    def.Alt = user.Alt;
                    def.Shift = user.Shift;
                    def.Win = user.Win;
                    def.Vk = user.Vk;
                    def.KeyName = string.IsNullOrWhiteSpace(user.KeyName) ? VkToLabel(user.Vk) : user.KeyName;
                    def.Enabled = user.Enabled && user.Vk > 0;
                }
                else
                {
                    def.Enabled = true;
                }
            }
            merged.Add(def);
        }

        _config = new GlobalHotkeysConfigDto
        {
            GlobalEnabled = incoming?.GlobalEnabled ?? true,
            GamepadQamMode = string.IsNullOrWhiteSpace(incoming?.GamepadQamMode) ? "guide_qam" : incoming!.GamepadQamMode,
            Bindings = merged
        };

        Persist();
        _suspended = false;
        ApplyRegistration();
        return _config;
    }

    public GlobalHotkeysConfigDto ResetDefaults()
    {
        _config = new GlobalHotkeysConfigDto
        {
            GlobalEnabled = true,
            GamepadQamMode = "guide_qam",
            Bindings = CreateDefaultBindings()
        };
        Persist();
        _suspended = false;
        ApplyRegistration();
        return _config;
    }

    public bool TryResolveHotkeyId(int hotkeyId, out string actionId) =>
        _idToAction.TryGetValue(hotkeyId, out actionId!);

    public string GetDisplayShortcut(string actionId)
    {
        var b = _config.Bindings.FirstOrDefault(x => x.ActionId.Equals(actionId, StringComparison.OrdinalIgnoreCase));
        return b == null ? "" : b.DisplayText;
    }

    private void Persist()
    {
        try
        {
            Directory.CreateDirectory(Path.GetDirectoryName(_store.HotkeysConfigPath)!);
            File.WriteAllText(_store.HotkeysConfigPath, JsonSerializer.Serialize(_config, JsonOpts));
        }
        catch { }
    }

    public void ApplyRegistration()
    {
        UnregisterAll();
        if (_hwnd == IntPtr.Zero || _suspended) return;

        var usedCombos = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        int nextId = BaseHotkeyId;

        foreach (var b in _config.Bindings)
        {
            b.Registered = false;
            b.ConflictMessage = null;

            bool shouldReg = b.FixedEmergency || (_config.GlobalEnabled && b.Enabled);
            if (!shouldReg || b.Vk <= 0) continue;

            string comboKey = $"{b.Ctrl}:{b.Alt}:{b.Shift}:{b.Win}:{b.Vk}";
            if (!usedCombos.Add(comboKey))
            {
                b.ConflictMessage = "Conflito com outro atalho do LumeStation";
                continue;
            }

            uint mods = MOD_NOREPEAT;
            if (b.Ctrl) mods |= MOD_CONTROL;
            if (b.Alt) mods |= MOD_ALT;
            if (b.Shift) mods |= MOD_SHIFT;
            if (b.Win) mods |= MOD_WIN;

            int id = nextId++;
            if (RegisterHotKey(_hwnd, id, mods, (uint)b.Vk))
            {
                _idToAction[id] = b.ActionId;
                b.Registered = true;
            }
            else
            {
                b.ConflictMessage = "Já em uso pelo Windows ou outro aplicativo";
            }
        }

        // Always keep plain F9 (toggle FPS overlay) & Shift+F9 (cycle Benchmarks/LUME style) working globally
        // inside any game, even if an older hotkeys.json still binds fps_toggle to Ctrl+Shift+F9.
        var fpsBinding = _config.Bindings.FirstOrDefault(x => x.ActionId.Equals("fps_toggle", StringComparison.OrdinalIgnoreCase));
        if (_config.GlobalEnabled && (fpsBinding == null || fpsBinding.Enabled))
        {
            string plainF9Key = $"False:False:False:False:{(int)Keys.F9}";
            if (usedCombos.Add(plainF9Key))
            {
                int idF9 = nextId++;
                if (RegisterHotKey(_hwnd, idF9, MOD_NOREPEAT, (uint)Keys.F9))
                    _idToAction[idF9] = "fps_toggle";
            }

            string shiftF9Key = $"False:False:True:False:{(int)Keys.F9}";
            if (usedCombos.Add(shiftF9Key))
            {
                int idShiftF9 = nextId++;
                if (RegisterHotKey(_hwnd, idShiftF9, MOD_SHIFT | MOD_NOREPEAT, (uint)Keys.F9))
                    _idToAction[idShiftF9] = "fps_style_cycle";
            }
        }
    }

    public void UnregisterAll()
    {
        if (_hwnd != IntPtr.Zero)
        {
            foreach (var id in _idToAction.Keys)
            {
                try { UnregisterHotKey(_hwnd, id); } catch { }
            }
        }
        _idToAction.Clear();
    }

    public static string VkToLabel(int vk)
    {
        if (vk <= 0) return "";
        if (vk >= (int)Keys.A && vk <= (int)Keys.Z) return ((char)vk).ToString();
        if (vk >= (int)Keys.D0 && vk <= (int)Keys.D9) return ((char)vk).ToString();
        if (vk >= (int)Keys.F1 && vk <= (int)Keys.F12) return $"F{vk - (int)Keys.F1 + 1}";
        return (Keys)vk switch
        {
            Keys.Space => "Space",
            Keys.Return => "Enter",
            Keys.Escape => "Esc",
            Keys.Tab => "Tab",
            Keys.Back => "Backspace",
            Keys.Delete => "Delete",
            Keys.Insert => "Insert",
            Keys.Home => "Home",
            Keys.End => "End",
            Keys.PageUp => "PageUp",
            Keys.PageDown => "PageDown",
            Keys.Up => "↑",
            Keys.Down => "↓",
            Keys.Left => "←",
            Keys.Right => "→",
            Keys.Pause => "Pause",
            Keys.PrintScreen => "PrtSc",
            Keys.Oemtilde => "`",
            Keys.OemMinus => "-",
            Keys.Oemplus => "=",
            _ => ((Keys)vk).ToString()
        };
    }

    public void Dispose()
    {
        UnregisterAll();
        _hwnd = IntPtr.Zero;
    }
}
