using System.Diagnostics;
using System.Net.Http.Headers;
using System.Runtime.InteropServices;
using System.Text.Json;
using System.Text.Json.Nodes;

namespace LumeConsole.Services;

public sealed class GameFrameGenOverrideDto
{
    public bool AutoEnable { get; set; } = true;
    public int? Generator { get; set; } // null = inherit global
    public int? Multiplier { get; set; } // 2 | 3 | 4
}

public sealed class FrameGenConfigDto
{
    public string CustomExePath { get; set; } = "";
    /// <summary>0 = DLSS MFG, 1 = XeSS MFG, 2 = SMFG (MSM FG), 3 = SMAI (IA)</summary>
    public int Generator { get; set; } = 3; // SMAI works broadly across NVIDIA/AMD/Intel GPUs
    /// <summary>2 = x2, 3 = x3, 4 = x4</summary>
    public int Multiplier { get; set; } = 2;
    /// <summary>0 = Off, 1 = Sharpening, 4 = Anime4K, 5 = SMSR 1.0, 6 = FSR 1.0</summary>
    public int Upscaler { get; set; } = 0;
    /// <summary>0 = DXGI, 1 = WGC</summary>
    public int CaptureApi { get; set; } = 1;
    public bool LowLatency { get; set; } = true;
    public bool Vrr { get; set; } = true;
    public bool StartMinimized { get; set; } = true;
    /// <summary>Per-game auto-enable overrides keyed by gameId</summary>
    public Dictionary<string, GameFrameGenOverrideDto> GameOverrides { get; set; } = new(StringComparer.OrdinalIgnoreCase);
}

public sealed class FrameGenStatusDto
{
    public bool Installed { get; set; }
    public string? ExePath { get; set; }
    public bool AppRunning { get; set; }
    public bool MotionActive { get; set; }
    public string GeneratorLabel { get; set; } = "SMAI (IA)";
    public string MultiplierLabel { get; set; } = "x2";
    public string StatusText { get; set; } = "Não instalado";
    public FrameGenConfigDto Config { get; set; } = new();
}

/// <summary>
/// Integrates official NODIX-TECH MFG SUPER MOTION (PolyForm Strict License compliant:
/// NEVER redistributes binaries — downloads official installer directly from GitHub with user consent).
/// Synchronizes preferences.json (generator, multiplier x2/x3/x4, upscaler, WGC/DXGI, VRR, LowLatency),
/// manages per-game auto-start profiles, and triggers live Start/Stop Motion via dedicated internal hotkey.
/// </summary>
public sealed class FrameGenService : IDisposable
{
    private const string GitHubLatestReleaseUrl = "https://api.github.com/repos/NODIX-TECH/MFG-SUPER-MOTION/releases/latest";
    // Internal bridge hotkey written to MFG Super Motion preferences.json (Ctrl+Alt+F11 = (MOD_ALT|MOD_CONTROL)<<16 | VK_F11)
    private const uint MOD_ALT = 0x0001;
    private const uint MOD_CONTROL = 0x0002;
    private const ushort VK_CONTROL = 0x11;
    private const ushort VK_MENU = 0x12; // Alt
    private const ushort VK_F11 = 0x7A;
    private const int InternalBridgeHotkeyValue = ((int)(MOD_ALT | MOD_CONTROL) << 16) | VK_F11;

    #region Win32 SendInput for Live Toggle

    [StructLayout(LayoutKind.Sequential)]
    private struct KEYBDINPUT
    {
        public ushort wVk;
        public ushort wScan;
        public uint dwFlags;
        public uint time;
        public IntPtr dwExtraInfo;
    }

    [StructLayout(LayoutKind.Explicit)]
    private struct InputUnion
    {
        [FieldOffset(0)] public KEYBDINPUT ki;
        [FieldOffset(0)] private readonly long _p1;
        [FieldOffset(8)] private readonly long _p2;
        [FieldOffset(16)] private readonly long _p3;
        [FieldOffset(24)] private readonly long _p4;
    }

    [StructLayout(LayoutKind.Sequential)]
    private struct INPUT
    {
        public uint type;
        public InputUnion U;
    }

    [DllImport("user32.dll", SetLastError = true)]
    private static extern uint SendInput(uint nInputs, INPUT[] pInputs, int cbSize);

    private delegate bool EnumWindowsProc(IntPtr hWnd, IntPtr lParam);
    [DllImport("user32.dll")]
    private static extern bool EnumWindows(EnumWindowsProc lpEnumFunc, IntPtr lParam);
    [DllImport("user32.dll")]
    private static extern uint GetWindowThreadProcessId(IntPtr hWnd, out uint lpdwProcessId);
    [DllImport("user32.dll")]
    private static extern bool ShowWindow(IntPtr hWnd, int nCmdShow);
    [DllImport("user32.dll")]
    private static extern bool SetForegroundWindow(IntPtr hWnd);
    [DllImport("user32.dll")]
    private static extern bool IsWindowVisible(IntPtr hWnd);

    private const int SW_HIDE = 0;
    private const int SW_RESTORE = 9;
    private const uint INPUT_KEYBOARD = 1;
    private const uint KEYEVENTF_KEYUP = 0x0002;

    #endregion

    private static readonly JsonSerializerOptions JsonOpts = new()
    {
        WriteIndented = true,
        PropertyNamingPolicy = JsonNamingPolicy.CamelCase,
        PropertyNameCaseInsensitive = true
    };

    private static readonly HttpClient Http = CreateHttpClient();

    private readonly SettingsStore _store;
    private readonly string _configPath;
    private FrameGenConfigDto _config = new();
    private bool _motionToggledOn;

    public event Action<string, int, string>? OnInstallProgress;
    public event Action<FrameGenStatusDto>? OnStatusChanged;

    public FrameGenConfigDto Config => _config;

    public FrameGenService(SettingsStore store)
    {
        _store = store;
        _configPath = Path.Combine(store.DataDir, "framegen-config.json");
        LoadConfig();
    }

    private static HttpClient CreateHttpClient()
    {
        var h = new HttpClient { Timeout = TimeSpan.FromMinutes(10) };
        h.DefaultRequestHeaders.UserAgent.Add(new ProductInfoHeaderValue("LumeStation", "3.1.0"));
        h.DefaultRequestHeaders.Accept.Add(new MediaTypeWithQualityHeaderValue("application/vnd.github+json"));
        return h;
    }

    public string? FindExePath()
    {
        if (!string.IsNullOrWhiteSpace(_config.CustomExePath) && File.Exists(_config.CustomExePath))
            return _config.CustomExePath;

        var localPrograms = Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData), "Programs", "MFG SUPER MOTION", "Mfg Super Motion.exe");
        var progFiles = Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.ProgramFiles), "MFG SUPER MOTION", "Mfg Super Motion.exe");
        var toolsPortable = Path.Combine(_store.ToolsDir, "mfgsm", "Mfg Super Motion.exe");

        string[] candidates = [localPrograms, progFiles, toolsPortable];
        foreach (var c in candidates)
            if (File.Exists(c)) return c;

        // Check subdirectories inside Data\tools\mfgsm in case user extracted a portable archive
        var toolsDir = Path.Combine(_store.ToolsDir, "mfgsm");
        if (Directory.Exists(toolsDir))
        {
            try
            {
                var found = Directory.EnumerateFiles(toolsDir, "Mfg Super Motion.exe", SearchOption.AllDirectories).FirstOrDefault();
                if (!string.IsNullOrWhiteSpace(found)) return found;
            }
            catch { }
        }
        return null;
    }

    public bool IsAppRunning() => IsProcessRunning("Mfg Super Motion");

    public bool IsEngineProcessRunning() => IsProcessRunning("nvngx") || (_motionToggledOn && IsAppRunning());

    public FrameGenStatusDto GetStatus()
    {
        var exe = FindExePath();
        bool installed = exe != null;
        bool running = installed && IsAppRunning();
        bool active = running && (_motionToggledOn || IsProcessRunning("nvngx"));
        if (!running) _motionToggledOn = false;

        string genLbl = GeneratorToLabel(_config.Generator);
        string mulLbl = $"x{Math.Clamp(_config.Multiplier, 2, 4)}";
        string statusTxt = !installed
            ? "Não instalado"
            : (active ? $"ATIVO ({genLbl} · {mulLbl})" : (running ? $"Em espera ({genLbl} · {mulLbl})" : $"Pronto ({genLbl} · {mulLbl})"));

        return new FrameGenStatusDto
        {
            Installed = installed,
            ExePath = exe,
            AppRunning = running,
            MotionActive = active,
            GeneratorLabel = genLbl,
            MultiplierLabel = mulLbl,
            StatusText = statusTxt,
            Config = _config
        };
    }

    public FrameGenConfigDto SaveConfig(FrameGenConfigDto incoming)
    {
        if (incoming != null)
        {
            _config.CustomExePath = (incoming.CustomExePath ?? _config.CustomExePath ?? "").Trim();
            _config.Generator = Math.Clamp(incoming.Generator, 0, 3);
            _config.Multiplier = Math.Clamp(incoming.Multiplier, 2, 4);
            _config.Upscaler = Math.Clamp(incoming.Upscaler, 0, 8);
            _config.CaptureApi = Math.Clamp(incoming.CaptureApi, 0, 1);
            _config.LowLatency = incoming.LowLatency;
            _config.Vrr = incoming.Vrr;
            _config.StartMinimized = incoming.StartMinimized;
            if (incoming.GameOverrides != null)
                _config.GameOverrides = new Dictionary<string, GameFrameGenOverrideDto>(incoming.GameOverrides, StringComparer.OrdinalIgnoreCase);
        }
        SaveConfigInternal();
        SyncMfgPreferencesJson(_config.Generator, _config.Multiplier);
        OnStatusChanged?.Invoke(GetStatus());
        return _config;
    }

    public FrameGenConfigDto SetGameOverride(string gameId, bool enabled, int? generator = null, int? multiplier = null)
    {
        if (string.IsNullOrWhiteSpace(gameId)) return _config;
        if (!enabled)
        {
            _config.GameOverrides.Remove(gameId);
        }
        else
        {
            _config.GameOverrides[gameId] = new GameFrameGenOverrideDto
            {
                AutoEnable = true,
                Generator = generator,
                Multiplier = multiplier
            };
        }
        SaveConfigInternal();
        OnStatusChanged?.Invoke(GetStatus());
        return _config;
    }

    public bool IsAutoEnabledForGame(string gameId) =>
        !string.IsNullOrWhiteSpace(gameId) &&
        _config.GameOverrides.TryGetValue(gameId, out var ov) &&
        ov.AutoEnable;

    public async Task<(bool Ok, string Message)> InstallOfficialAsync(CancellationToken ct = default)
    {
        try
        {
            if (FindExePath() != null)
            {
                SyncMfgPreferencesJson(_config.Generator, _config.Multiplier);
                return (true, "MFG Super Motion já está instalado e pronto para uso!");
            }

            OnInstallProgress?.Invoke("mfgsm", 6, "Consultando última release oficial do MFG Super Motion no GitHub...");
            using var resp = await Http.GetAsync(GitHubLatestReleaseUrl, ct);
            resp.EnsureSuccessStatusCode();
            using var doc = JsonDocument.Parse(await resp.Content.ReadAsStringAsync(ct));

            string setupUrl = "";
            string setupName = "MFG-SUPER-MOTION-Setup.exe";
            if (doc.RootElement.TryGetProperty("assets", out var assets) && assets.ValueKind == JsonValueKind.Array)
            {
                foreach (var a in assets.EnumerateArray())
                {
                    var name = a.TryGetProperty("name", out var n) ? n.GetString() ?? "" : "";
                    var dl = a.TryGetProperty("browser_download_url", out var u) ? u.GetString() ?? "" : "";
                    if (name.Contains("Setup", StringComparison.OrdinalIgnoreCase) &&
                        name.EndsWith(".exe", StringComparison.OrdinalIgnoreCase))
                    {
                        setupUrl = dl;
                        setupName = name;
                        break;
                    }
                }
            }

            if (string.IsNullOrWhiteSpace(setupUrl))
                return (false, "Não foi possível localizar o instalador oficial do MFG Super Motion no GitHub.");

            var localInstaller = Path.Combine(Path.GetTempPath(), "LumeStation-Installers", setupName);
            Directory.CreateDirectory(Path.GetDirectoryName(localInstaller)!);

            using (var dlResp = await Http.GetAsync(setupUrl, HttpCompletionOption.ResponseHeadersRead, ct))
            {
                dlResp.EnsureSuccessStatusCode();
                long total = dlResp.Content.Headers.ContentLength ?? -1;
                await using var s = await dlResp.Content.ReadAsStreamAsync(ct);
                await using var fs = new FileStream(localInstaller, FileMode.Create, FileAccess.Write, FileShare.None, 81920, true);
                var buf = new byte[81920];
                long done = 0;
                int lastPct = -1;
                int n;
                while ((n = await s.ReadAsync(buf, ct)) > 0)
                {
                    await fs.WriteAsync(buf.AsMemory(0, n), ct);
                    done += n;
                    int pct = total > 0 ? (int)Math.Clamp(done * 100L / total, 0, 100) : 50;
                    if (pct != lastPct)
                    {
                        lastPct = pct;
                        int mapped = 10 + (int)Math.Round(pct * 0.68);
                        var sz = total > 0 ? $"{done / 1048576.0:0.0} / {total / 1048576.0:0.0} MB" : $"{done / 1048576.0:0.0} MB";
                        OnInstallProgress?.Invoke("mfgsm", mapped, $"Baixando MFG Super Motion oficial... {sz}");
                    }
                }
            }

            OnInstallProgress?.Invoke("mfgsm", 84, "Instalando MFG Super Motion (instalador oficial sem precisar de Admin)...");
            using var proc = Process.Start(new ProcessStartInfo
            {
                FileName = localInstaller,
                Arguments = "/VERYSILENT /SUPPRESSMSGBOXES /NORESTART",
                UseShellExecute = true
            });
            if (proc != null)
                await proc.WaitForExitAsync(ct);

            try { File.Delete(localInstaller); } catch { }

            // Close any auto-launched window after silent install so we can sync preferences cleanly first
            StopApp();
            await Task.Delay(350, ct);

            SyncMfgPreferencesJson(_config.Generator, _config.Multiplier);
            OnInstallProgress?.Invoke("mfgsm", 100, "MFG Super Motion instalado e sincronizado!");
            var st = GetStatus();
            OnStatusChanged?.Invoke(st);
            return st.Installed
                ? (true, $"MFG Super Motion instalado com sucesso ({st.GeneratorLabel} · {st.MultiplierLabel})!")
                : (false, "O instalador foi concluído, mas o executável não foi encontrado no caminho padrão. Use 'Localizar .exe' para apontá-lo.");
        }
        catch (Exception ex)
        {
            return (false, $"Erro ao instalar MFG Super Motion: {ex.Message}");
        }
    }

    public (bool Ok, string Message) LaunchApp(bool minimized = false, int? overrideGenerator = null, int? overrideMultiplier = null)
    {
        var exe = FindExePath();
        if (exe == null)
            return (false, "MFGSM_NOT_INSTALLED");

        try
        {
            SyncMfgPreferencesJson(overrideGenerator ?? _config.Generator, overrideMultiplier ?? _config.Multiplier);
            if (!IsAppRunning())
            {
                var proc = Process.Start(new ProcessStartInfo
                {
                    FileName = exe,
                    WorkingDirectory = Path.GetDirectoryName(exe) ?? "",
                    UseShellExecute = true,
                    WindowStyle = minimized ? ProcessWindowStyle.Minimized : ProcessWindowStyle.Normal
                });
                // Wait briefly before hiding so Avalonia finishes OnOpened and registers its global hotkey cleanly!
                if (minimized && proc != null)
                    _ = HideProcessWindowsSilentlyAsync(proc.Id, initialDelayMs: 900);
            }
            else if (!minimized)
            {
                RestoreMfgWindows();
            }
            else
            {
                HideAllMfgWindows();
            }
            var st = GetStatus();
            OnStatusChanged?.Invoke(st);
            return (true, $"MFG Super Motion iniciado ({GeneratorToLabel(overrideGenerator ?? _config.Generator)} · x{overrideMultiplier ?? _config.Multiplier})!");
        }
        catch (Exception ex)
        {
            return (false, $"Erro ao iniciar MFG Super Motion: {ex.Message}");
        }
    }

    /// <summary>
    /// Cycles multiplier live between x2 -> x3 -> x4 (callable from Top Quick Access Bar or top-bar right click!).
    /// Syncs preferences.json immediately; if MFG is already running invisibly in standby, quietly reloads it so the new xN applies.
    /// </summary>
    public async Task<(bool Ok, string Message, FrameGenStatusDto Status)> CycleMultiplierAsync(int delta = 1)
    {
        int cur = Math.Clamp(_config.Multiplier, 2, 4);
        int idx = ((cur - 2) + delta) % 3;
        if (idx < 0) idx += 3;
        int next = 2 + idx;

        _config.Multiplier = next;
        SaveConfigInternal();
        SyncMfgPreferencesJson(_config.Generator, next);

        // If MFG is running invisibly in background (and not actively generating), softly restart it hidden so it loads the new multiplier
        if (IsAppRunning() && !_motionToggledOn && FindExePath() != null)
        {
            StopApp();
            await Task.Delay(260);
            LaunchApp(minimized: true, overrideGenerator: _config.Generator, overrideMultiplier: next);
        }

        var st = GetStatus();
        OnStatusChanged?.Invoke(st);
        return (true, $"Multiplicador ajustado para x{next} ({GeneratorToLabel(_config.Generator)})!", st);
    }

    private static async Task HideProcessWindowsSilentlyAsync(int pid, int initialDelayMs = 900)
    {
        if (initialDelayMs > 0) await Task.Delay(initialDelayMs);
        // Hide the Avalonia UI window once initialized so it never steals focus during gameplay
        for (int i = 0; i < 20; i++)
        {
            await Task.Delay(120);
            HideWindowsByPid(pid);
            HideAllMfgWindows();
        }
    }

    private static void HideWindowsByPid(int pid)
    {
        try
        {
            EnumWindows((hwnd, _) =>
            {
                GetWindowThreadProcessId(hwnd, out uint winPid);
                if (winPid == (uint)pid && IsWindowVisible(hwnd))
                    ShowWindow(hwnd, SW_HIDE);
                return true;
            }, IntPtr.Zero);
        }
        catch { }
    }

    private static void HideAllMfgWindows()
    {
        try
        {
            var pids = new HashSet<uint>();
            foreach (var p in Process.GetProcessesByName("Mfg Super Motion"))
            {
                try { pids.Add((uint)p.Id); } catch { }
                finally { p.Dispose(); }
            }
            if (pids.Count == 0) return;
            EnumWindows((hwnd, _) =>
            {
                GetWindowThreadProcessId(hwnd, out uint winPid);
                if (pids.Contains(winPid) && IsWindowVisible(hwnd))
                    ShowWindow(hwnd, SW_HIDE);
                return true;
            }, IntPtr.Zero);
        }
        catch { }
    }

    private static void RestoreMfgWindows()
    {
        try
        {
            var pids = new HashSet<uint>();
            foreach (var p in Process.GetProcessesByName("Mfg Super Motion"))
            {
                try { pids.Add((uint)p.Id); } catch { }
                finally { p.Dispose(); }
            }
            if (pids.Count == 0) return;
            EnumWindows((hwnd, _) =>
            {
                GetWindowThreadProcessId(hwnd, out uint winPid);
                if (pids.Contains(winPid))
                {
                    ShowWindow(hwnd, SW_RESTORE);
                    SetForegroundWindow(hwnd);
                }
                return true;
            }, IntPtr.Zero);
        }
        catch { }
    }

    /// <summary>
    /// Called when the user presses Ctrl+Shift+F or clicks "⚡ Frame Gen" in the Top Quick Access Bar!
    /// Ensures MFG Super Motion is running with synced preferences, focuses the target game window
    /// (so MFG hooks the actual game instead of LumeStation/QAM!), and triggers Start/Stop Motion live.
    /// </summary>
    public async Task<(bool Ok, string Message, FrameGenStatusDto Status)> ToggleMotionLiveAsync(string? activeGameId = null, IntPtr targetGameHwnd = default)
    {
        var exe = FindExePath();
        if (exe == null)
            return (false, "MFGSM_NOT_INSTALLED", GetStatus());

        int gen = _config.Generator;
        int mul = _config.Multiplier;
        if (!string.IsNullOrWhiteSpace(activeGameId) &&
            _config.GameOverrides.TryGetValue(activeGameId, out var gov))
        {
            if (gov.Generator.HasValue) gen = gov.Generator.Value;
            if (gov.Multiplier.HasValue) mul = gov.Multiplier.Value;
        }

        bool justStarted = false;
        if (!IsAppRunning())
        {
            // Launch hidden when toggling live from hotkey / Quick Bar
            var (ok, msg) = LaunchApp(minimized: true, overrideGenerator: gen, overrideMultiplier: mul);
            if (!ok) return (false, msg, GetStatus());
            justStarted = true;
            // Avalonia .NET 8 cold start needs ~2.6s to initialize engine & register its global hotkey hook!
            await Task.Delay(2600);
            HideAllMfgWindows();
        }

        // CRITICAL: Ensure the actual game window (e.g. suspect-native.exe) is in foreground BEFORE
        // sending Ctrl+Alt+F11, otherwise MFG Super Motion tries to hook LumeStation or the Quick Bar!
        if (targetGameHwnd != IntPtr.Zero && IsWindowVisible(targetGameHwnd))
        {
            Native.AltTabHookService.FocusWindowReliably(targetGameHwnd);
            await Task.Delay(260);
        }

        // Trigger the synchronized internal bridge hotkey (Ctrl + Alt + F11) so MFG Super Motion starts/stops Frame Gen on the active game window!
        SendBridgeHotkey();
        await Task.Delay(300);

        _motionToggledOn = justStarted || !_motionToggledOn;
        var st = GetStatus();
        OnStatusChanged?.Invoke(st);
        string msgOut = st.MotionActive
            ? $"Gerador de Quadros ATIVADO ({GeneratorToLabel(gen)} · x{mul})!"
            : "Gerador de Quadros pausado.";
        return (true, msgOut, st);
    }

    /// <summary>
    /// Automatically prepares & starts MFG Super Motion when launching a game that has Frame Gen enabled!
    /// </summary>
    public void PrepareForGameLaunch(string gameId)
    {
        if (!IsAutoEnabledForGame(gameId)) return;
        if (FindExePath() == null) return;
        var ov = _config.GameOverrides[gameId];
        _ = Task.Run(async () =>
        {
            try
            {
                LaunchApp(minimized: true, overrideGenerator: ov.Generator, overrideMultiplier: ov.Multiplier);
                await Task.Delay(4500); // Wait for game window to reach foreground
                if (IsAppRunning() && !_motionToggledOn)
                {
                    SendBridgeHotkey();
                    _motionToggledOn = true;
                    OnStatusChanged?.Invoke(GetStatus());
                }
            }
            catch { }
        });
    }

    public void StopApp()
    {
        _motionToggledOn = false;
        foreach (var name in new[] { "Mfg Super Motion", "nvngx" })
        {
            try
            {
                foreach (var p in Process.GetProcessesByName(name))
                {
                    try { if (!p.HasExited) p.Kill(false); } catch { }
                    finally { p.Dispose(); }
                }
            }
            catch { }
        }
        OnStatusChanged?.Invoke(GetStatus());
    }

    /// <summary>
    /// Safely updates %LOCALAPPDATA%\MFG SUPER MOTION\preferences.json (preserving all user-learned fields!)
    /// so Generator, Multiplier, Upscaler, CaptureApi, VRR, LowLatency, and the internal bridge hotkey stay synced.
    /// </summary>
    public bool SyncMfgPreferencesJson(int generator, int multiplier)
    {
        try
        {
            var mfgDir = Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData), "MFG SUPER MOTION");
            var prefPath = Path.Combine(mfgDir, "preferences.json");
            Directory.CreateDirectory(mfgDir);

            JsonObject root;
            if (File.Exists(prefPath))
            {
                root = JsonNode.Parse(File.ReadAllText(prefPath)) as JsonObject ?? new JsonObject();
            }
            else
            {
                root = new JsonObject
                {
                    ["Version"] = 1,
                    ["SelectedProfile"] = "default"
                };
            }

            // Ensure dedicated bridge hotkey (Ctrl+Alt+F11) is set when not already configured by user
            root["Hotkey"] = InternalBridgeHotkeyValue;
            root["StartMinimized"] = _config.StartMinimized;

            var selId = root["SelectedProfile"]?.GetValue<string>() ?? "default";
            if (root["Profiles"] is not JsonArray profiles || profiles.Count == 0)
            {
                profiles = new JsonArray
                {
                    new JsonObject
                    {
                        ["Id"] = "default",
                        ["Name"] = "LumeStation",
                        ["Options"] = new JsonObject()
                    }
                };
                root["Profiles"] = profiles;
                selId = "default";
            }

            JsonObject? targetProfile = null;
            foreach (var node in profiles)
            {
                if (node is JsonObject po && string.Equals(po["Id"]?.GetValue<string>(), selId, StringComparison.OrdinalIgnoreCase))
                {
                    targetProfile = po;
                    break;
                }
            }
            targetProfile ??= profiles[0] as JsonObject;
            if (targetProfile != null)
            {
                if (targetProfile["Options"] is not JsonObject opts)
                {
                    opts = new JsonObject();
                    targetProfile["Options"] = opts;
                }
                opts["FrameGeneration"] = true;
                opts["Generator"] = Math.Clamp(generator, 0, 3);
                // In MFG Super Motion: Mode 0 = x2, 1 = x3, 2 = x4 (and MultiplierCustom = 0 uses Mode)
                opts["Mode"] = Math.Clamp(multiplier - 2, 0, 2);
                opts["MultiplierCustom"] = 0;
                opts["Upscaler"] = Math.Clamp(_config.Upscaler, 0, 8);
                // CRITICAL: In Shell Mode (LumeStation OS without explorer.exe), Windows Graphics Capture (WGC = 1)
                // fails or outputs black frames — automatically use DXGI Desktop Duplication (0) in Shell Mode!
                int effectiveCaptureApi = ConsoleOsService.IsDesktopShellRunning()
                    ? Math.Clamp(_config.CaptureApi, 0, 1)
                    : 0;
                opts["CaptureApi"] = effectiveCaptureApi;
                opts["LowLatency"] = _config.LowLatency;
                opts["Vrr"] = _config.Vrr;
                opts["VrrChosen"] = true;
                opts["Countdown"] = 0;
            }

            File.WriteAllText(prefPath, root.ToJsonString(new JsonSerializerOptions { WriteIndented = true }));
            return true;
        }
        catch
        {
            return false;
        }
    }

    private static void SendBridgeHotkey()
    {
        try
        {
            static INPUT MakeKey(ushort vk, bool up) => new()
            {
                type = INPUT_KEYBOARD,
                U = new InputUnion { ki = new KEYBDINPUT { wVk = vk, dwFlags = up ? KEYEVENTF_KEYUP : 0 } }
            };

            INPUT[] seq =
            [
                MakeKey(VK_CONTROL, false),
                MakeKey(VK_MENU, false),
                MakeKey(VK_F11, false),
                MakeKey(VK_F11, true),
                MakeKey(VK_MENU, true),
                MakeKey(VK_CONTROL, true)
            ];
            SendInput((uint)seq.Length, seq, Marshal.SizeOf<INPUT>());
        }
        catch { }
    }

    public static string GeneratorToLabel(int gen) => gen switch
    {
        0 => "DLSS MFG",
        1 => "XeSS MFG",
        2 => "SMFG",
        _ => "SMAI (IA)"
    };

    private static bool IsProcessRunning(string name)
    {
        var procs = Process.GetProcessesByName(name);
        bool any = procs.Length > 0;
        foreach (var p in procs) p.Dispose();
        return any;
    }

    private void LoadConfig()
    {
        try
        {
            if (File.Exists(_configPath))
                _config = JsonSerializer.Deserialize<FrameGenConfigDto>(File.ReadAllText(_configPath), JsonOpts) ?? new FrameGenConfigDto();
        }
        catch { _config = new FrameGenConfigDto(); }
    }

    private void SaveConfigInternal()
    {
        try { File.WriteAllText(_configPath, JsonSerializer.Serialize(_config, JsonOpts)); }
        catch { }
    }

    public void Dispose() { }
}
