using System.Diagnostics;
using System.Runtime.InteropServices;
using System.Text.Json;
using LumeConsole.Native;
using LumeConsole.Overlay;
using LumeConsole.Services;
using Microsoft.Web.WebView2.Core;
using Microsoft.Web.WebView2.WinForms;

namespace LumeConsole;

internal static class Program
{
    [STAThread]
    private static void Main(string[] args)
    {
        // When launched by Windows Winlogon (Shell Mode), CurrentDirectory defaults to C:\Windows\System32.
        // Force working directory to the LumeStation executable directory immediately!
        try { Directory.SetCurrentDirectory(AppContext.BaseDirectory); } catch { }

        // Headless SYSTEM CPU sensor daemon (PawnIO WHQL -> Global\LumeCpuSensorsV1, ~0.1% CPU, 0 UI)
        if (args.Contains("--cpu-sensor-daemon", StringComparer.OrdinalIgnoreCase))
        {
            CpuSensorService.RunDaemonLoop();
            return;
        }

        bool startWindowed = args.Contains("--windowed", StringComparer.OrdinalIgnoreCase);
        bool startOneShotShell = args.Contains("--one-shot-shell", StringComparer.OrdinalIgnoreCase);
        bool startShellMode = startOneShotShell || args.Contains("--shell-mode", StringComparer.OrdinalIgnoreCase);
        bool startConsoleOs = startShellMode || args.Contains("--console-os", StringComparer.OrdinalIgnoreCase);

        // One-shot Console OS boot: immediately clear the temporary HKCU Shell override BEFORE
        // even creating UI/WebView2, guaranteeing the next boot returns to normal Windows Desktop!
        if (startOneShotShell)
            ConsoleOsService.ConsumeOneShotShellFlagStatic();

        // Anti-black-screen safety net: if LumeStation was booted as the Windows Shell and encounters
        // any fatal unhandled exception, log it safely and immediately restore explorer.exe before exiting.
        AppDomain.CurrentDomain.UnhandledException += (_, ev) =>
        {
            try
            {
                var logDir = Path.Combine(AppContext.BaseDirectory, "Data");
                Directory.CreateDirectory(logDir);
                File.AppendAllText(Path.Combine(logDir, "crash.log"),
                    $"[{DateTime.Now:yyyy-MM-dd HH:mm:ss}] FATAL: {ev.ExceptionObject}\r\n\r\n");
            }
            catch { }
            if (startShellMode) ConsoleOsService.EnsureExplorerRunningStatic();
        };

        TaskScheduler.UnobservedTaskException += (_, ev) =>
        {
            // Prevent unobserved background Task exceptions from crashing the process on GC finalization
            ev.SetObserved();
        };

        ApplicationConfiguration.Initialize();
        Application.SetUnhandledExceptionMode(UnhandledExceptionMode.CatchException);
        Application.ThreadException += (_, _) => { /* Prevent transient COM/WebView2 abort dialogs */ };
        Application.Run(new MainForm(startWindowed, startConsoleOs, startShellMode, startOneShotShell));
    }
}

internal sealed class MainForm : Form
{
    private static readonly JsonSerializerOptions JsonOpts = new()
    {
        PropertyNamingPolicy = JsonNamingPolicy.CamelCase,
        PropertyNameCaseInsensitive = true
    };

    private readonly ProfileManager _profiles = new();
    private readonly SettingsStore _store;
    private readonly LibraryScanner _scanner;
    private readonly SystemInfoService _sysInfo;
    private readonly ArtworkColorService _artColors;
    private readonly RecompCatalogService _recomps;
    private readonly PcDeepScanner _pcScanner = new();
    private readonly SteamGridDbService _covers;
    private readonly StoreAccountsService _accounts;
    private readonly TrophyService _trophies;
    private readonly EmulatorService _emulators;
    private readonly FpsOverlayService _fpsOverlay;
    private readonly SystemOptimizerService _optimizer;
    private readonly GameModeService _gameMode;
    private readonly StoreDealsService _deals = new();
    private readonly IptvService _iptv;
    private readonly RemotePlayService _remotePlay;
    private readonly LiveBroadcastService _broadcast;
    private readonly VirtualDisplayService _virtualDisplay = new();
    private readonly GameSynopsisService _synopsis;
    private readonly HandheldOptimizerService _handheld;
    private readonly AutoUpdateService _updater;
    private readonly MediaControlService _media = new();
    private readonly LocalAudioPlayerService _localAudio;
    private readonly AudioCdAndTaggerService _audioCd;
    private readonly GlobalHotkeyService _hotkeys;
    private readonly ConsoleOsService _consoleOs;
    private readonly QuickResumeService _quickResume;
    private readonly FrameGenService _frameGen;
    private readonly ScreenshotService _screenshots;
    private readonly PlaytimeStatsService _playtime;
    private readonly SteamShortcutService _steamShortcuts = new();
    private readonly EmulatorInstallerService _emuInstaller;
    private readonly GameModsService _mods;
    private readonly CrashDoctorService _crashDoctor = new();
    private readonly VirtualMemoryService _virtualMemory = new();
    private readonly SaveBackupService _saveBackups;
    private readonly CloudSyncService _cloudSync;
    private readonly AudioOverlayForm _audioOverlay = new();
    private readonly QuickAccessOverlayForm _qamOverlay = new();
    private readonly QuickResumeOverlayForm _qrOverlay = new();
    private readonly AltTabOverlayForm _altTabOverlay = new();
    private AltTabHookService? _altTabHook;
    private IntPtr _lastNonLumeHwnd = IntPtr.Zero;
    private IntPtr _lastAutoFocusedGameHwnd = IntPtr.Zero;
    private bool _lastAutoFocusedWasLauncher;
    private bool _userFocusedLumeViaAltTab;
    private readonly System.Windows.Forms.Timer _postLaunchFocusTimer = new() { Interval = 500 };
    private DateTime _postLaunchWatchUntilUtc = DateTime.MinValue;
    private string? _qrPendingGameId;
    private bool _qrPendingGameAlive = true;
    private int _batteryTickCounter;
    private bool _wasGameRunning;
    private readonly ToastOverlayForm _toastOverlay = new();
    private PipPlayerForm? _pipPlayer;
    private AudioServiceForm? _audioServiceForm;
    private StoreBrowserForm? _storeBrowser;
    private readonly Dictionary<string, BroadcastAccountForm> _studioForms = new(StringComparer.OrdinalIgnoreCase);
    private string? _lastLiveGameSynced;
    private readonly XInputBridge _xinput = new();
    private readonly WebView2 _web = new();
    private readonly System.Windows.Forms.Timer _runningTimer = new() { Interval = 1000 };

    private readonly Dictionary<string, CoreWebView2Environment> _profileWebEnvs = new(StringComparer.OrdinalIgnoreCase);
    private readonly Dictionary<string, CoreWebView2Environment> _mediaWebEnvs = new(StringComparer.OrdinalIgnoreCase);

    private LumePrefs _prefs;
    private CancellationTokenSource? _autoCoversCts;
    private bool _isFullscreen;
    private bool _perfSuspended;
    private bool _lightBgMode;
    private bool _skipExplorerRestoreOnExit;
    private int _gameForegroundTicks;
    private int _unfocusedTicks;
    private long _lastFpsToggleTick;
    private long _lastFpsStyleTick;

    [DllImport("user32.dll")]
    private static extern IntPtr GetForegroundWindow();

    [DllImport("user32.dll")]
    private static extern bool SetForegroundWindow(IntPtr hWnd);

    [DllImport("user32.dll")]
    private static extern bool IsChild(IntPtr hWndParent, IntPtr hWnd);

    [DllImport("user32.dll")]
    private static extern bool IsWindowVisible(IntPtr hWnd);

    [DllImport("user32.dll")]
    private static extern bool ShowWindow(IntPtr hWnd, int nCmdShow);

    private const int SW_RESTORE = 9;

    [DllImport("user32.dll")]
    private static extern uint GetWindowThreadProcessId(IntPtr hWnd, out uint lpdwProcessId);
    [DllImport("user32.dll", SetLastError = true)]
    private static extern bool SetWindowPos(IntPtr hWnd, IntPtr hWndInsertAfter, int X, int Y, int cx, int cy, uint uFlags);

    private static readonly IntPtr HWND_TOP = IntPtr.Zero;
    private const uint SWP_FRAMECHANGED = 0x0020;
    private const uint SWP_SHOWWINDOW = 0x0040;
    private const uint SWP_NOOWNERZORDER = 0x0200;

    [ComImport, Guid("602D4995-B13A-429b-A66E-1935E44F4317"), InterfaceType(ComInterfaceType.InterfaceIsIUnknown)]
    private interface ITaskbarList2
    {
        void HrInit();
        void AddTab(IntPtr hwnd);
        void DeleteTab(IntPtr hwnd);
        void ActivateTab(IntPtr hwnd);
        void SetActiveAlt(IntPtr hwnd);
        void MarkFullscreenWindow(IntPtr hwnd, [MarshalAs(UnmanagedType.Bool)] bool fFullscreen);
    }

    private static readonly Guid CLSID_TaskbarList = new("56FDF344-FD6D-11d0-958A-006097C9A090");

    private const int WM_HOTKEY = 0x0312;
    private const int WM_POWERBROADCAST = 0x0218;
    private const int WM_DEVICECHANGE = 0x0219;
    private const int PBT_APMRESUMESUSPEND = 0x0007;
    private const int PBT_APMRESUMEAUTOMATIC = 0x0012;
    private long _lastWakeHandledMs;
    private Rectangle _savedBounds = new(100, 60, 1440, 860);
    private FormWindowState _savedWindowState = FormWindowState.Normal;
    private string _lastRunningJson = "";
    private List<GameItem>? _startupGamesCache;

    public MainForm(bool forceWindowed, bool startConsoleOs = false, bool startShellMode = false, bool startOneShotShell = false)
    {
        _store = new SettingsStore(_profiles);
        _scanner = new LibraryScanner(_store);
        _sysInfo = new SystemInfoService(_store);
        _artColors = new ArtworkColorService(_store);
        _recomps = new RecompCatalogService(_store);
        _covers = new SteamGridDbService(_store, _artColors);
        _accounts = new StoreAccountsService(_store, _profiles);
        _trophies = new TrophyService(_store);
        _emulators = new EmulatorService(_store);
        _fpsOverlay = new FpsOverlayService(_store);
        _optimizer = new SystemOptimizerService(_store);
        _gameMode = new GameModeService(_store, _optimizer);
        _optimizer.OnAutoRamCleaned += res =>
        {
            SafeBeginInvoke(() =>
            {
                SendEvent("optimizer:ram-update", new { ram = res.Snapshot, config = _optimizer.Config });
                if (_prefs?.NativeToastsEnabled == true)
                    _toastOverlay.Enqueue("Auto-Otimizador RAM 🧹", res.Message, "🧹", Color.FromArgb(20, 184, 166));
            });
        };
        AppDomain.CurrentDomain.ProcessExit += (_, _) => _gameMode.RestoreOnExit();
        _iptv = new IptvService(_store);
        _remotePlay = new RemotePlayService(_store, _sysInfo);
        _broadcast = new LiveBroadcastService(_store, _remotePlay);
        _synopsis = new GameSynopsisService(_store);
        _handheld = new HandheldOptimizerService(_sysInfo);
        _updater = new AutoUpdateService(_profiles);
        _localAudio = new LocalAudioPlayerService(_store);
        _audioCd = new AudioCdAndTaggerService(_store);
        _hotkeys = new GlobalHotkeyService(_store);
        _consoleOs = new ConsoleOsService(startConsoleOs, startShellMode, startOneShotShell);
        _quickResume = new QuickResumeService(_store);
        Microsoft.Win32.SystemEvents.PowerModeChanged += OnPowerModeChanged;
        _frameGen = new FrameGenService(_store);
        _screenshots = new ScreenshotService(_store);
        _playtime = new PlaytimeStatsService(_store);
        _emuInstaller = new EmulatorInstallerService(_store, _emulators);
        _mods = new GameModsService(_store);
        _saveBackups = new SaveBackupService(_store);
        _cloudSync = new CloudSyncService(_store, _saveBackups);
        _emuInstaller.OnInstallProgress += (emuId, pct, msg) =>
        {
            if (!IsDisposed && IsHandleCreated)
                BeginInvoke(() => SendEvent("emu:install-progress", new { id = emuId, pct, message = msg }));
        };
        _frameGen.OnInstallProgress += (appId, pct, msg) =>
        {
            if (!IsDisposed && IsHandleCreated)
                BeginInvoke(() => SendEvent("stream:install-progress", new { appId, pct, message = msg }));
        };
        _frameGen.OnStatusChanged += st =>
        {
            if (!IsDisposed && IsHandleCreated)
                BeginInvoke(() =>
                {
                    SendEvent("framegen:status", st);
                    if (_qamOverlay.Visible) RefreshQamSnapshot();
                });
        };
        _prefs = _store.LoadPrefs();
        if (startConsoleOs)
        {
            _prefs.ConsoleOsMode = true;
            _prefs.BigPicture = true;
            _prefs.Fullscreen = true;
        }
        else if (_prefs.ConsoleOsMode)
        {
            _prefs.BigPicture = true;
            _prefs.Fullscreen = true;
        }
        _handheld.ApplyPreference(_prefs.HandheldMode, _prefs.HandheldPowerProfile);

        _qamOverlay.OnActionSelected += actionId =>
        {
            if (!IsDisposed && IsHandleCreated)
                BeginInvoke(() => _ = ExecuteGlobalActionAsync(actionId, fromQam: true));
        };
        _qamOverlay.OnClosedByUser += () => _xinput.SetOverlayNavActive(false);

        _audioOverlay.OnMediaCommand += act =>
        {
            SafeBeginInvoke(async () =>
            {
                try { await HandleUnifiedMediaCommandAsync(act); PublishUnifiedMediaUpdate(); } catch { }
            });
        };
        _audioOverlay.OnSeekRequested += pos =>
        {
            SafeBeginInvoke(async () =>
            {
                try { await HandleUnifiedSeekAsync(pos); PublishUnifiedMediaUpdate(); } catch { }
            });
        };
        _audioOverlay.OnVolumeRequested += pct =>
        {
            SafeBeginInvoke(() =>
            {
                try { HandleUnifiedVolume(pct); PublishUnifiedMediaUpdate(); } catch { }
            });
        };
        _audioOverlay.OnCycleSessionRequested += () =>
        {
            SafeBeginInvoke(async () =>
            {
                try { await _media.CycleSessionAsync(); PublishUnifiedMediaUpdate(); } catch { }
            });
        };
        _audioOverlay.OnRestoreAudioServiceRequested += () => SafeBeginInvoke(RestoreAudioServiceWindow);

        // Native Console OS Alt+Tab Task Switcher (works EVEN in Shell Mode without explorer.exe!)
        _altTabHook = new AltTabHookService(() =>
            !ConsoleOsService.IsExplorerRunning() || _wasGameRunning || (_prefs?.ConsoleOsMode == true));
        _altTabHook.OnAltTabStep += backward => SafeBeginInvoke(() => HandleAltTabStep(backward));
        _altTabHook.OnAltReleased += () => SafeBeginInvoke(() => _altTabOverlay.CommitAndHide());
        _altTabHook.OnCancelRequested += () => SafeBeginInvoke(() => _altTabOverlay.CancelAndHide());
        _altTabOverlay.OnCommitSelection += chosen =>
        {
            _altTabHook?.MarkSessionEnded();
            SwitchToAltTabTarget(chosen);
        };
        _altTabOverlay.OnCancelled += () => _altTabHook?.MarkSessionEnded();
        AppDomain.CurrentDomain.ProcessExit += (_, _) => { try { _altTabHook?.Dispose(); } catch { } };
        _audioOverlay.OnPositionChanged += (x, y) =>
        {
            _prefs.AudioOverlayX = x;
            _prefs.AudioOverlayY = y;
            _store.SavePrefs(_prefs);
        };
        _audioOverlay.OnOverlayStyleChanged += (opac, compact, ghost) =>
        {
            _prefs.AudioOverlayOpacity = opac;
            _prefs.AudioOverlayCompact = compact;
            _prefs.AudioOverlayGhost = ghost;
            _store.SavePrefs(_prefs);
            if (!IsDisposed && IsHandleCreated)
                BeginInvoke(() => SendEvent("audio-overlay:state", BuildAudioOverlayState()));
        };
        _audioOverlay.OnOverlayHiddenByUser += () =>
        {
            _prefs.AudioOverlayEnabled = false;
            _store.SavePrefs(_prefs);
            if (!IsDisposed && IsHandleCreated)
                BeginInvoke(() => SendEvent("audio-overlay:state", BuildAudioOverlayState()));
        };

        _updater.OnDownloadProgress += (pct, msg) =>
        {
            if (!IsDisposed && IsHandleCreated)
                BeginInvoke(() => SendEvent("update:progress", new { pct, message = msg }));
        };

        _remotePlay.OnInstallProgress += (appId, pct, msg) =>
        {
            if (!IsDisposed && IsHandleCreated)
                BeginInvoke(() => SendEvent("stream:install-progress", new { appId, pct, message = msg }));
        };
        _virtualDisplay.OnInstallProgress += (appId, pct, msg) =>
        {
            if (!IsDisposed && IsHandleCreated)
                BeginInvoke(() => SendEvent("stream:install-progress", new { appId, pct, message = msg }));
        };
        _broadcast.OnInstallProgress += (appId, pct, msg) =>
        {
            if (!IsDisposed && IsHandleCreated)
                BeginInvoke(() => SendEvent("stream:install-progress", new { appId, pct, message = msg }));
        };
        _broadcast.OnStatsChanged += stats =>
        {
            if (!IsDisposed && IsHandleCreated)
                BeginInvoke(() =>
                {
                    SendEvent("broadcast:stats", stats);
                    if (_qamOverlay.Visible) RefreshQamSnapshot();
                });
        };
        _broadcast.OnObsStateChanged += obs =>
        {
            if (!IsDisposed && IsHandleCreated)
                BeginInvoke(() => SendEvent("broadcast:obs-state", obs));
        };
        _broadcast.OnHandBrakeProgress += hb =>
        {
            if (!IsDisposed && IsHandleCreated)
                BeginInvoke(() => SendEvent("handbrake:progress", hb));
        };

        Text = "LumeStation";
        BackColor = Color.FromArgb(7, 8, 12);
        StartPosition = FormStartPosition.CenterScreen;
        Size = new Size(1440, 860);
        MinimumSize = new Size(960, 560);
        KeyPreview = true;

        try
        {
            var icoPath = Path.Combine(AppContext.BaseDirectory, "assets", "lume.ico");
            Icon = File.Exists(icoPath)
                ? new Icon(icoPath)
                : Icon.ExtractAssociatedIcon(Application.ExecutablePath);
        }
        catch { }

        _web.Dock = DockStyle.Fill;
        _web.DefaultBackgroundColor = Color.FromArgb(7, 8, 12);
        Controls.Add(_web);

        ApplyFullscreen(!forceWindowed && _prefs.Fullscreen, persist: false);

        Load += async (_, _) => { try { await InitAsync(); } catch { } };
        Shown += (_, _) =>
        {
            if (_isFullscreen)
                EnforceFullscreenOverTaskbar();
            if (_consoleOs.LaunchedInShellMode)
            {
                try { Activate(); BringToFront(); SetForegroundWindow(Handle); _web.Focus(); } catch { }
            }
        };
        Activated += (_, _) =>
        {
            ResumeFromPerformanceMode();
            if (_isFullscreen)
                EnforceFullscreenOverTaskbar();
        };
        MouseDown += (_, _) => ResumeFromPerformanceMode();
        Resize += async (_, _) =>
        {
            try
            {
                if (WindowState == FormWindowState.Minimized && _prefs.AutoPerformanceMode && !_perfSuspended)
                    await EnterPerformanceModeAsync("Minimizado", minimizeWindow: false, showToast: false);
                else if (WindowState != FormWindowState.Minimized && (_perfSuspended || _lightBgMode || !_web.Visible))
                    ResumeFromPerformanceMode();
            }
            catch { }
        };
        FormClosing += (_, _) =>
        {
            static void Safe(Action a) { try { a(); } catch { } }
            Safe(() => _altTabHook?.Dispose());
            Safe(() => _altTabOverlay.Dispose());
            Safe(() => _postLaunchFocusTimer.Stop());
            Safe(() => _postLaunchFocusTimer.Dispose());
            Safe(() => _hotkeys.Dispose());
            Safe(() => _qamOverlay.Dispose());
            Safe(() => _qrOverlay.Dispose());
            Safe(() => _runningTimer.Stop());
            Safe(() => _fpsOverlay.Dispose());
            Safe(() => _audioOverlay.Dispose());
            Safe(() => _localAudio.Dispose());
            Safe(() => _audioCd.Dispose());
            Safe(() => _gameMode.RestoreOnExit());
            Safe(() => _gameMode.Dispose());
            Safe(() => _optimizer.Dispose());
            Safe(() => _frameGen.Dispose());
            Safe(() => _broadcast.Dispose());
            Safe(() =>
            {
                if (_virtualDisplay.GetStatus().PcMonitorPoweredOff)
                    _ = _virtualDisplay.RestorePcMonitorAsync();
            });
            Safe(() => _media.Dispose());
            Safe(() => _playtime.RecordSessionEnd());
            Safe(() => Microsoft.Win32.SystemEvents.PowerModeChanged -= OnPowerModeChanged);
            Safe(() => _quickResume.ResumeOnExit());
            Safe(() =>
            {
                if (_consoleOs.LaunchedInShellMode && !_skipExplorerRestoreOnExit)
                    _consoleOs.EnsureExplorerRunningIfNeeded();
            });
            Safe(() => _pipPlayer?.ForceDispose());
            Safe(() => _audioServiceForm?.ForceDispose());
            Safe(() => _storeBrowser?.ForceDispose());
            Safe(() => IptvStreamProxy.Stop());
            Safe(() => _toastOverlay.Dispose());
            Safe(() => _xinput.Dispose());
        };
    }

    protected override void OnHandleCreated(EventArgs e)
    {
        base.OnHandleCreated(e);
        _hotkeys.AttachWindow(Handle);
        _altTabHook?.Install();
    }

    protected override void WndProc(ref Message m)
    {
        if (m.Msg == WM_HOTKEY)
        {
            int id = m.WParam.ToInt32();
            if (_hotkeys.TryResolveHotkeyId(id, out var actionId))
            {
                _ = ExecuteGlobalActionAsync(actionId, fromQam: false);
                return;
            }
        }
        else if (m.Msg == WM_POWERBROADCAST)
        {
            int wp = m.WParam.ToInt32();
            if (wp == PBT_APMRESUMEAUTOMATIC || wp == PBT_APMRESUMESUSPEND)
            {
                SchedulePowerResumeHandling();
            }
        }
        else if (m.Msg == WM_DEVICECHANGE)
        {
            // Trigger immediate XInput/HID rescan the exact moment any USB/Bluetooth controller reconnects!
            _xinput.RefreshAfterWake(resetConnectedState: false);
        }
        base.WndProc(ref m);
    }

    protected override bool ProcessCmdKey(ref Message msg, Keys keyData)
    {
        if (keyData == Keys.F5)
        {
            _ = HandleUnifiedMediaCommandAsync("prev");
            SendEvent("hotkey:media", new { action = "prev" });
            return true;
        }
        if (keyData == Keys.F6)
        {
            _ = HandleUnifiedMediaCommandAsync("playpause");
            SendEvent("hotkey:media", new { action = "playpause" });
            return true;
        }
        if (keyData == Keys.F7)
        {
            _ = HandleUnifiedMediaCommandAsync("next");
            SendEvent("hotkey:media", new { action = "next" });
            return true;
        }
        if (keyData == Keys.F8)
        {
            SendEvent("hotkey:skin", new { });
            return true;
        }
        if (keyData == Keys.F9)
        {
            _ = ExecuteGlobalActionAsync("fps_toggle", fromQam: false);
            return true;
        }
        if (keyData == (Keys.F9 | Keys.Shift))
        {
            _ = ExecuteGlobalActionAsync("fps_style_cycle", fromQam: false);
            return true;
        }
        if (keyData == Keys.F10)
        {
            if (_prefs.AudioOverlayEnabled || _audioOverlay.Visible)
            {
                SetAudioOverlayEnabled(!_audioOverlay.Visible);
            }
            else
            {
                SendEvent("hotkey:player", new { });
            }
            return true;
        }
        if (keyData == Keys.F11)
        {
            ApplyFullscreen(!_isFullscreen, persist: true);
            return true;
        }
        if (keyData == (Keys.Enter | Keys.Alt))
        {
            SendEvent("hotkey:bigpicture", new { });
            return true;
        }
        return base.ProcessCmdKey(ref msg, keyData);
    }

    private async Task InitAsync()
    {
        var userDataDir = Path.Combine(_store.DataDir, "WebView2");
        Directory.CreateDirectory(userDataDir);

        // In Windows Shell Mode (--shell-mode), Winlogon launches LumeStation while DWM/GPU/WebView2
        // are still initializing. Give a brief settle + retry loop so cold boot never lands on a blank window!
        if (_consoleOs.LaunchedInShellMode)
            await Task.Delay(350);

        CoreWebView2Environment? env = null;
        Exception? lastWebErr = null;
        for (int attempt = 0; attempt < 4; attempt++)
        {
            try
            {
                env = await CoreWebView2Environment.CreateAsync(null, userDataDir, MemoryOptimizer.CreateLeanWebViewOptions());
                _profileWebEnvs["__main__"] = env;
                await _web.EnsureCoreWebView2Async(env);
                lastWebErr = null;
                break;
            }
            catch (Exception ex)
            {
                lastWebErr = ex;
                await Task.Delay(600 * (attempt + 1));
            }
        }
        if (lastWebErr != null || _web.CoreWebView2 == null)
        {
            if (_consoleOs.LaunchedInShellMode)
                _consoleOs.EnsureExplorerRunningIfNeeded();
            throw lastWebErr ?? new InvalidOperationException("WebView2 não pôde ser inicializado.");
        }

        var core = _web.CoreWebView2;
        core.MemoryUsageTargetLevel = CoreWebView2MemoryUsageTargetLevel.Low;
        core.Settings.AreDefaultContextMenusEnabled = false;
        core.Settings.AreDevToolsEnabled = false;
        core.Settings.IsStatusBarEnabled = false;
        core.Settings.IsZoomControlEnabled = false;

        // Pre-scan library once so Steam cache directory is discovered before virtual host mapping (reused by bootstrap)
        _startupGamesCache = _scanner.ScanAll(_accounts, _emulators);
        _playtime.ApplyPlaytimeToCatalog(_startupGamesCache, _saveBackups, _emulators);

        var wwwroot = Path.Combine(AppContext.BaseDirectory, "wwwroot");
        if (!Directory.Exists(wwwroot))
            wwwroot = Path.Combine(Directory.GetCurrentDirectory(), "wwwroot");

        core.SetVirtualHostNameToFolderMapping(
            "lume.app",
            wwwroot,
            CoreWebView2HostResourceAccessKind.Allow);

        core.SetVirtualHostNameToFolderMapping(
            "lume-art.local",
            _store.CustomArtDir,
            CoreWebView2HostResourceAccessKind.Allow);

        core.SetVirtualHostNameToFolderMapping(
            "lume-shots.local",
            _screenshots.ScreenshotsDir,
            CoreWebView2HostResourceAccessKind.Allow);

        IptvStreamProxy.EnsureStarted();

        if (!string.IsNullOrWhiteSpace(_scanner.SteamLibraryCacheDir) &&
            Directory.Exists(_scanner.SteamLibraryCacheDir))
        {
            core.SetVirtualHostNameToFolderMapping(
                "lume-steam.local",
                _scanner.SteamLibraryCacheDir,
                CoreWebView2HostResourceAccessKind.Allow);
        }

        core.WebMessageReceived += OnWebMessage;
        core.ProcessFailed += (_, args) =>
        {
            // Auto-recover if Chromium renderer/GPU process ever crashes (e.g. GPU driver TDR or video decode error)
            if (IsDisposed || !IsHandleCreated) return;
            BeginInvoke(() =>
            {
                try
                {
                    if (!_web.Visible && WindowState != FormWindowState.Minimized)
                        _web.Visible = true;
                    if (args.ProcessFailedKind == CoreWebView2ProcessFailedKind.RenderProcessExited ||
                        args.ProcessFailedKind == CoreWebView2ProcessFailedKind.BrowserProcessExited)
                    {
                        _web.CoreWebView2?.Reload();
                    }
                }
                catch { }
            });
        };

        // Wire native XInput -> WebView2 events + Right Stick Virtual Mouse (only when LumeStation is foreground)
        _xinput.ShouldEmulateMouse = () =>
        {
            if (IsDisposed || !IsHandleCreated) return false;
            var fg = GetForegroundWindow();
            if (fg == IntPtr.Zero) return false;
            GetWindowThreadProcessId(fg, out uint fgPid);
            return fgPid == (uint)Environment.ProcessId;
        };
        _xinput.OnRightStickMouseActive += () =>
        {
            if (IsDisposed || !IsHandleCreated) return;
            BeginInvoke(() => SendEvent("gamepad:mouse-active", new { }));
        };
        _qrOverlay.OnResumeConfirmed += () =>
        {
            if (IsDisposed || !IsHandleCreated) return;
            BeginInvoke(async () => await CompleteQuickResumeUnpauseAsync());
        };
        _qrOverlay.OnBluetoothClicked += () =>
        {
            ConsoleOsService.OpenWindowsSettings("bluetooth");
        };
        _qrOverlay.OnCloseGameClicked += () =>
        {
            if (IsDisposed || !IsHandleCreated) return;
            BeginInvoke(async () =>
            {
                _qrOverlay.HideOverlay();
                _xinput.SetOverlayNavActive(false);
                _quickResume.ConfirmUserUnpause();
                await Task.Delay(220);
                var (_, msg) = await Task.Run(() => _scanner.CloseRunningGame(false));
                _toastOverlay.Enqueue("⏹ Jogo Encerrado", msg, "⏹", Color.FromArgb(248, 113, 113));
                BringLumeStationToFront();
            });
        };

        _xinput.OnAction += action =>
        {
            if (IsDisposed || !IsHandleCreated) return;
            BeginInvoke(() =>
            {
                if (_qrOverlay.Visible && _qrOverlay.HandleGamepadAction(action))
                    return;
                if (_qamOverlay.Visible && _qamOverlay.HandleGamepadNav(action))
                    return;
                if (ActiveForm == this || (_consoleOs.LaunchedInShellMode && WindowState != FormWindowState.Minimized && IsAppWindowForeground()))
                    SendEvent("gamepad:action", new { action });
            });
        };

        _xinput.OnQamUpComboPressed += () =>
        {
            if (IsDisposed || !IsHandleCreated) return;
            BeginInvoke(() =>
            {
                var padMode = _hotkeys.Config.GamepadQamMode ?? "lb_rb_up";
                if (padMode.Equals("disabled", StringComparison.OrdinalIgnoreCase)) return;
                ToggleQamOverlay();
            });
        };

        _xinput.OnGuidePressed += () =>
        {
            if (IsDisposed || !IsHandleCreated) return;
            BeginInvoke(() =>
            {
                bool fg = WindowState != FormWindowState.Minimized && IsAppWindowForeground();
                var padMode = _hotkeys.Config.GamepadQamMode ?? "lb_rb_up";
                if (padMode.Equals("guide_qam", StringComparison.OrdinalIgnoreCase) && !fg)
                {
                    ToggleQamOverlay();
                    return;
                }
                if (_qamOverlay.Visible)
                {
                    _qamOverlay.HideBar();
                    _xinput.SetOverlayNavActive(false);
                }
                BringLumeStationToFront();
                SendEvent("gamepad:guide", new { at = DateTimeOffset.UtcNow.ToUnixTimeMilliseconds() });
            });
        };

        _xinput.OnScreenshotComboPressed += () =>
        {
            if (IsDisposed || !IsHandleCreated) return;
            BeginInvoke(() => _ = ExecuteGlobalActionAsync("screenshot_capture", fromQam: false));
        };

        _xinput.OnQuickComboPressed += () =>
        {
            if (IsDisposed || !IsHandleCreated) return;
            BeginInvoke(() =>
            {
                var padMode = _hotkeys.Config.GamepadQamMode ?? "lb_rb_up";
                if (padMode.Equals("lb_rb_start", StringComparison.OrdinalIgnoreCase))
                {
                    ToggleQamOverlay();
                }
                else
                {
                    if (_qamOverlay.Visible)
                    {
                        _qamOverlay.HideBar();
                        _xinput.SetOverlayNavActive(false);
                    }
                    BringLumeStationToFront();
                }
            });
        };

        _xinput.OnConnectionChanged += (connected, slot, battery) =>
        {
            if (IsDisposed || !IsHandleCreated) return;
            BeginInvoke(() =>
            {
                if (_qrOverlay.Visible)
                    _qrOverlay.UpdateGamepadState(connected, slot);
                SendEvent("gamepad:connection", new { connected, slot, battery });
                if (_prefs.NativeToastsEnabled)
                {
                    _toastOverlay.Enqueue(
                        connected ? $"Controle #{slot + 1} conectado" : "Controle desconectado",
                        connected ? $"Bateria: {TranslateBattery(battery)}" : "Navegação via teclado/mouse",
                        "🎮",
                        connected ? Color.FromArgb(74, 222, 128) : Color.FromArgb(148, 163, 184));
                }
            });
        };

        _xinput.Start();
        _media.OnMediaChanged += _ =>
        {
            if (IsDisposed || !IsHandleCreated) return;
            BeginInvoke(PublishUnifiedMediaUpdate);
        };
        _localAudio.OnStateChanged += localSnap =>
        {
            if (IsDisposed || !IsHandleCreated) return;
            BeginInvoke(() => SendEvent("local-audio:update", localSnap));
        };
        _localAudio.OnMediaSnapshotChanged += _ =>
        {
            if (IsDisposed || !IsHandleCreated) return;
            BeginInvoke(PublishUnifiedMediaUpdate);
        };
        _audioCd.OnCdStateChanged += cdState =>
        {
            if (IsDisposed || !IsHandleCreated) return;
            BeginInvoke(() => SendEvent("audiocd:state", cdState));
        };
        _audioCd.OnMediaSnapshotChanged += _ =>
        {
            if (IsDisposed || !IsHandleCreated) return;
            BeginInvoke(PublishUnifiedMediaUpdate);
        };
        _audioCd.OnRipProgress += ripProg =>
        {
            if (IsDisposed || !IsHandleCreated) return;
            BeginInvoke(() => SendEvent("audiocd:rip-progress", ripProg));
        };
        _ = _media.StartAsync();

        // Configure & show Always-On-Top Transparent Audio Overlay if enabled
        _audioOverlay.Configure(
            _prefs.AudioOverlayOpacity,
            _prefs.AudioOverlayCompact,
            _prefs.AudioOverlayGhost,
            _prefs.AudioOverlayX,
            _prefs.AudioOverlayY);
        if (_prefs.AudioOverlayEnabled)
            _audioOverlay.ShowOverlay();

        // Apply saved FPS overlay state
        _fpsOverlay.ApplySettings(_prefs.FpsOverlayEnabled, _prefs.FpsOverlayStyle, _prefs.FpsOverlayCorner, _prefs.FpsOverlayScale, _prefs.FpsOverlayOpacity);

        // Link any shared Recomp/Game AppData folders from Host Windows (<HostDrive>:\LumeSharedAppData\*)
        // into %LOCALAPPDATA%\* via NTFS Junctions (zero disk duplication + shared saves across Dual Boot!)
        ConsoleOsService.SyncSharedHostAppDataJunctions();

        // In Console OS / Shell Mode (e.g., fresh LumeStation OS VHDX), Windows defaults high-Hz monitors
        // (120/144/165/180/240 Hz) to 60 Hz! Automatically unlock the monitor's max native refresh rate.
        if (_consoleOs.LaunchedInShellMode || !ConsoleOsService.IsExplorerRunning())
        {
            var hz = ConsoleOsService.EnsureMaxNativeRefreshRate();
            if (hz.Changed)
            {
                _toastOverlay.Enqueue(
                    "Taxa de Atualização Desbloqueada",
                    $"Monitor ajustado de {hz.OldHz} Hz → {hz.NewHz} Hz ({hz.Width}×{hz.Height})",
                    "⚡",
                    Color.FromArgb(56, 189, 248));
            }
        }

        // Fast 500ms post-launch handoff timer: brings the launched Game or Launcher straight to foreground
        // (essential in Console OS Shell Mode without Explorer, and handles Launcher -> Game handoff!)
        _postLaunchFocusTimer.Tick += (_, _) =>
        {
            if (IsDisposed || DateTime.UtcNow > _postLaunchWatchUntilUtc)
            {
                _postLaunchFocusTimer.Stop();
                return;
            }
            TryAutoFocusRunningGameWindow(forceEvenIfLauncher: true);
        };

        _runningTimer.Tick += async (_, _) =>
        {
            if (IsDisposed) return;
            try
            {
            var running = _scanner.GetRunningGame();
            bool justStartedGame = !_wasGameRunning && running.Running;
            bool justClosedGame = _wasGameRunning && !running.Running;
            _wasGameRunning = running.Running;

            if (justStartedGame)
            {
                _playtime.RecordSessionStart(running.GameId, running.Name, running.Platform, running.Platform);
                if (_broadcast.IsLive && _broadcast.Config.AutoUpdateLiveMetadata &&
                    !string.IsNullOrWhiteSpace(running.Name) &&
                    !string.Equals(running.Name, _lastLiveGameSynced, StringComparison.OrdinalIgnoreCase))
                {
                    _lastLiveGameSynced = running.Name;
                    _ = SyncLiveMetadataToPlatformsAsync(running.Name, openIfClosed: false);
                }
            }
            else if (running.Running)
            {
                _playtime.TickActiveSession();
                // Continuous Launcher -> Actual Game handoff: if a Recomp/Steam/Epic launcher spawns
                // the real game window (a NEW HWND!), automatically yield LumeStation and focus the game!
                TryAutoFocusRunningGameWindow(forceEvenIfLauncher: false);
            }
            else if (justClosedGame)
            {
                _lastAutoFocusedGameHwnd = IntPtr.Zero;
                _lastAutoFocusedWasLauncher = false;
                _userFocusedLumeViaAltTab = false;
                _postLaunchFocusTimer.Stop();
                var finished = _playtime.RecordSessionEnd();
                if (_prefs.AutoSaveBackup && !string.IsNullOrWhiteSpace(finished?.GameId))
                {
                    var finishedGame = _scanner.LastCatalog.FirstOrDefault(g => g.Id == finished.GameId);
                    if (finishedGame != null)
                    {
                        _ = Task.Run(() =>
                        {
                            var (bOk, bMsg, bEntry) = _saveBackups.CreateBackup(finishedGame, _emulators, trigger: "auto", skipIfUnchanged: true);
                            if (bOk && bEntry != null && !IsDisposed && IsHandleCreated)
                            {
                                BeginInvoke(() =>
                                {
                                    SendEvent("saves:backed-up", bEntry);
                                    if (_prefs.NativeToastsEnabled)
                                        _toastOverlay.Enqueue("Save Protegido 💾", $"{finishedGame.Name} — {bMsg}", "💾", Color.FromArgb(16, 185, 129));
                                });
                            }
                        });
                    }
                }
            }

            var json = JsonSerializer.Serialize(running, JsonOpts);
            if (json != _lastRunningJson)
            {
                _lastRunningJson = json;
                SendEvent("game:running", running);
                if (_qamOverlay.Visible) RefreshQamSnapshot();
            }

            bool isShellNoExplorer = _consoleOs.LaunchedInShellMode || !ConsoleOsService.IsExplorerRunning();
            if (justClosedGame && (_prefs.ReturnToLumeOnGameExit || isShellNoExplorer || WindowState == FormWindowState.Minimized || _perfSuspended))
            {
                BringLumeStationToFront();
            }

            // Anti-Black-Screen Shell Guard: in LumeStation OS (without Explorer), NEVER allow LumeStation
            // to sit minimized with no foreground window after a game or launcher closes!
            if (isShellNoExplorer && !running.Running && WindowState == FormWindowState.Minimized && !_quickResume.IsWaitingUserUnpause)
            {
                var fgNow = GetForegroundWindow();
                bool otherVisibleWindowFocused = fgNow != IntPtr.Zero && fgNow != Handle && IsWindowVisible(fgNow) && !IsAppWindowForeground();
                if (!otherVisibleWindowFocused)
                    BringLumeStationToFront();
            }

            // Safety guard: never allow WebView2 to remain hidden while the main window is visible on screen
            if (WindowState != FormWindowState.Minimized && !_web.Visible)
                ResumeFromPerformanceMode();

            // Accurate foreground detection (treats WebView2 child HWNDs, PIP, and StoreBrowser as active app)
            bool isMinimized = WindowState == FormWindowState.Minimized;
            bool isAppForeground = !isMinimized && IsAppWindowForeground();
            bool inBackground = !isAppForeground || isMinimized;
            _audioOverlay.SetContextState(isAppForeground, _audioServiceForm?.IsRunningInBackground ?? false);

            if (_prefs.AutoPerformanceMode && running.Running && inBackground && !_quickResume.IsWaitingUserUnpause)
            {
                _gameForegroundTicks++;
                if (_gameForegroundTicks >= 6 && !_perfSuspended) // ~6s in game -> minimize + full hibernate
                    await EnterPerformanceModeAsync(running.Name ?? "Jogo", minimizeWindow: true, showToast: true);
            }
            else if (_prefs.AutoPerformanceMode && isMinimized && !_perfSuspended && !_quickResume.IsWaitingUserUnpause)
            {
                await EnterPerformanceModeAsync("Minimizado", minimizeWindow: false, showToast: false);
            }
            else if (_prefs.AutoPerformanceMode && inBackground && !isMinimized && !running.Running)
            {
                // Window is still visible on screen (e.g. user clicked PIP or 2nd monitor):
                // NEVER hide WebView2 or turn screen black — only apply lightweight background trim!
                _unfocusedTicks++;
                if (_unfocusedTicks >= 12 && !_lightBgMode && !_perfSuspended)
                    EnterLightBackgroundMode();
            }
            else if (!inBackground)
            {
                _gameForegroundTicks = 0;
                _unfocusedTicks = 0;
                if (_perfSuspended || _lightBgMode) ResumeFromPerformanceMode();
            }
            else if (!running.Running)
            {
                _gameForegroundTicks = 0;
            }

            // Refresh handheld/laptop battery telemetry every ~15s only while foreground
            if (!_perfSuspended && ++_batteryTickCounter >= 15)
            {
                _batteryTickCounter = 0;
                var hh = _handheld.GetStatus();
                if (hh.HasBattery)
                    SendEvent("handheld:status", hh);
            }
            }
            catch { }
        };
        _runningTimer.Start();

        core.NavigationCompleted += (_, _) =>
        {
            if (_consoleOs.LaunchedInShellMode && !IsDisposed && IsHandleCreated)
            {
                BeginInvoke(() =>
                {
                    try { Activate(); BringToFront(); SetForegroundWindow(Handle); _web.Focus(); } catch { }
                });
            }

            // One-time import of migrated WebView2 session logins (YouTube TV, Netflix, Spotify, Steam/Epic/Xbox Browser, etc.)
            // re-encrypting them natively under this Windows user's DPAPI and immediately deleting the staging file.
            var pendingCookiesFile = Path.Combine(_store.DataDir, WebViewCookieTransfer.PendingFileName);
            if (File.Exists(pendingCookiesFile) && !IsDisposed && IsHandleCreated)
            {
                BeginInvoke(async () =>
                {
                    try
                    {
                        int imported = await WebViewCookieTransfer.ImportAllPendingAsync(_store.DataDir, _store.ProfileWebViewDir);
                        if (imported > 0)
                        {
                            _toastOverlay.Enqueue("Logins Restaurados", $"{imported} cookies de sessão migrados para o LumeStation OS!", "🔑", Color.FromArgb(16, 185, 129));
                            var logins = await ScanSavedStreamingLoginsAsync();
                            if (logins.Count > 0)
                                SendEvent("streaming:logins-batch", new { logins });
                        }
                    }
                    catch { }
                });
            }
        };

        core.Navigate("https://lume.app/index.html");
    }

    private void OnWebMessage(object? sender, CoreWebView2WebMessageReceivedEventArgs e)
    {
        try
        {
            using var doc = JsonDocument.Parse(e.WebMessageAsJson);
            var root = doc.RootElement;
            var id = root.TryGetProperty("id", out var idEl) ? idEl.GetString() : null;
            var cmd = root.TryGetProperty("cmd", out var cmdEl) ? cmdEl.GetString() : null;
            var payload = root.TryGetProperty("payload", out var payEl) ? payEl : default;

            if (string.IsNullOrWhiteSpace(cmd)) return;

            _ = HandleCommandAsync(id, cmd, payload);
        }
        catch { }
    }

    private async Task HandleCommandAsync(string? id, string cmd, JsonElement payload)
    {
        object? result = null;
        try
        {
            switch (cmd)
            {
                case "bootstrap":
                {
                    var cachedGames = _startupGamesCache;
                    _startupGamesCache = null;
                    var games = cachedGames ?? await Task.Run(() => _scanner.ScanAll(_accounts, _emulators));
                    _playtime.ApplyPlaytimeToCatalog(games, _saveBackups, _emulators);
                    var sysCached = _sysInfo.LoadCachedOrQuick();
                    _prefs = _store.LoadPrefs();
                    result = new
                    {
                        games,
                        prefs = _prefs,
                        activeProfile = _profiles.ActiveProfile,
                        profiles = _profiles.GetAllProfiles(),
                        askProfileOnStartup = _profiles.AskOnStartup,
                        accounts = _accounts.GetAccountsSnapshot(),
                        emulators = BuildEmulatorsWithBios(),
                        trophies = _trophies.GetSummary(),
                        storage = BuildStorageStats(games),
                        fps = new
                        {
                            enabled = _fpsOverlay.IsEnabled,
                            style = _prefs.FpsOverlayStyle,
                            corner = _prefs.FpsOverlayCorner,
                            scale = _prefs.FpsOverlayScale,
                            opacity = _prefs.FpsOverlayOpacity,
                            presentMonInstalled = _fpsOverlay.IsPresentMonInstalled,
                            hasEtwPermission = FpsOverlayService.HasEtwPermission(),
                            etwAccessDenied = _fpsOverlay.EtwAccessDenied
                        },
                        sysinfo = sysCached,
                        artColors = _artColors.GetCachedSnapshot(),
                        running = _scanner.GetRunningGame(),
                        gamepad = new { connected = _xinput.IsConnected, slot = _xinput.ConnectedSlot, battery = _xinput.BatteryStatus },
                        media = GetEffectiveMediaSnapshot(),
                        localAudio = _localAudio.GetSnapshot(),
                        audioCd = _audioCd.GetCdState(),
                        audioOverlay = BuildAudioOverlayState(),
                        gameMode = _gameMode.GetStatusPayload(),
                        portable = _profiles.IsPortableMode,
                        handheld = _handheld.GetStatus(),
                        virtualDisplay = _virtualDisplay.GetStatus(),
                        hotkeys = _hotkeys.Config,
                        consoleOs = _consoleOs.BuildStatus(_prefs),
                        quickResume = _quickResume.GetStatus(),
                        optimizer = new { ram = _optimizer.GetRamSnapshot(), config = _optimizer.Config },
                        virtualMemory = _virtualMemory.GetSnapshot(),
                        frameGen = _frameGen.GetStatus(),
                        streamProxyBase = IptvStreamProxy.EnsureStarted(),
                        fullscreen = _isFullscreen,
                        version = AutoUpdateService.CurrentVersion,
                        cloudSync = _cloudSync.GetStatus(),
                        saveBackupCount = _saveBackups.TotalBackupCount,
                        rolledBack = Environment.GetCommandLineArgs().Any(a => a.Equals("--rolled-back", StringComparison.OrdinalIgnoreCase))
                    };
                    AutoUpdateService.MarkStartupHealthy();
                    if ((_prefs.ConsoleOsMode || _consoleOs.LaunchedWithConsoleOsFlag) && _prefs.AutoGameModeOnBoot && !_gameMode.IsActive)
                    {
                        _ = Task.Run(async () =>
                        {
                            await Task.Delay(1200);
                            _gameMode.Enable(_scanner.GetRunningGame().Pid);
                            if (!IsDisposed && IsHandleCreated)
                                BeginInvoke(() => SendEvent("gamemode:update", _gameMode.GetStatusPayload()));
                        });
                    }
                    // Auto-load the last chosen IPTV playlist silently in background so IPTV / Ao vivo / Filmes / Séries open instantaneously!
                    _ = Task.Run(async () =>
                    {
                        await Task.Delay(1600);
                        var (okIptv, _) = await _iptv.LoadActiveSourceAsync();
                        if (okIptv && !IsDisposed && IsHandleCreated)
                            BeginInvoke(() => SendEvent("iptv:ready", _iptv.GetOverviewPayload()));
                    });
                    // Pick a random high-reputation featured game for the Home screen in background
                    _ = Task.Run(async () =>
                    {
                        var feat = await _synopsis.PickRandomHighReputationGameAsync(games, _prefs.Recent.FirstOrDefault());
                        if (feat != null && !IsDisposed && IsHandleCreated)
                            BeginInvoke(() => SendEvent("home:featured-ready", feat));
                    });
                    // Silent background check for newer GitHub releases (~5s after boot)
                    _ = Task.Run(async () =>
                    {
                        await Task.Delay(5000);
                        var upd = await _updater.CheckForUpdatesAsync();
                        if (upd.UpdateAvailable && !IsDisposed && IsHandleCreated)
                            BeginInvoke(() => SendEvent("update:available", upd));
                    });
                    // Refresh full CIM hardware info in background and push update
                    _ = Task.Run(async () =>
                    {
                        var fresh = await _sysInfo.RefreshAsync();
                        if (!IsDisposed && IsHandleCreated)
                            BeginInvoke(() => SendEvent("sysinfo:update", fresh));
                    });
                    // Auto-sync trophies silently in background if cache is empty or older than 12h
                    var lastTrophySync = _trophies.GetSummary().LastSyncAt;
                    if (lastTrophySync == 0 || (DateTimeOffset.UtcNow.ToUnixTimeMilliseconds() - lastTrophySync) > 12 * 3600_000L)
                    {
                        _ = Task.Run(async () =>
                        {
                            var synced = await _trophies.SyncAllAsync(games, _accounts);
                            if (!IsDisposed && IsHandleCreated)
                                BeginInvoke(() => SendEvent("trophies:update", synced));
                        });
                    }
                    // Pre-warm dominant cover colors in background for snappy card halos (capped at 16 installed titles to keep RAM lean)
                    _ = Task.Run(async () =>
                    {
                        foreach (var g in games.Where(x => x.Installed).Take(16))
                        {
                            var url = g.CoverUrl ?? g.HeaderUrl ?? g.HeroUrl;
                            if (string.IsNullOrWhiteSpace(url)) continue;
                            var color = await _artColors.GetOrExtractAsync(g.Id, url, _scanner.SteamLibraryCacheDir);
                            if (color != null && !IsDisposed && IsHandleCreated)
                                BeginInvoke(() => SendEvent("art:color-ready", new { id = g.Id, color }));
                        }
                        // Post-startup working-set trim once initial load settles
                        await Task.Delay(1500);
                        if (!IsDisposed && IsHandleCreated)
                        {
                            BeginInvoke(() =>
                            {
                                var pids = MemoryOptimizer.GetWebViewProcessIds(_web.CoreWebView2);
                                MemoryOptimizer.TrimSelfAndWebViewTree(_web.CoreWebView2?.BrowserProcessId, pids);
                            });
                        }
                    });
                    break;
                }

                // ── Profiles Management ──
                case "profile:create":
                {
                    var name = payload.TryGetProperty("name", out var n) ? n.GetString() ?? "" : "";
                    var color = payload.TryGetProperty("avatarColor", out var c) ? c.GetString() ?? "#38bdf8" : "#38bdf8";
                    var icon = payload.TryGetProperty("avatarIcon", out var ic) ? ic.GetString() ?? "🎮" : "🎮";
                    bool switchNow = !payload.TryGetProperty("switchNow", out var sw) || sw.GetBoolean();
                    var created = _profiles.CreateProfile(name, color, icon);
                    if (switchNow)
                    {
                        _profiles.SwitchProfile(created.Id);
                        ReloadActiveProfileState();
                    }
                    var games = await Task.Run(() => _scanner.ScanAll(_accounts, _emulators));
                    result = BuildProfileStatePayload(true, $"Perfil \"{created.Name}\" criado!", games);
                    break;
                }

                case "profile:switch":
                {
                    var profileId = payload.TryGetProperty("id", out var pid) ? pid.GetString() ?? "" : "";
                    if (!_profiles.SwitchProfile(profileId))
                    {
                        result = new { ok = false, message = "Perfil não encontrado." };
                        break;
                    }
                    ReloadActiveProfileState();
                    var games = await Task.Run(() => _scanner.ScanAll(_accounts, _emulators));
                    result = BuildProfileStatePayload(true, $"Bem-vindo, {_profiles.ActiveProfile.Name}!", games);
                    break;
                }

                case "profile:update":
                {
                    var profileId = payload.TryGetProperty("id", out var pid) ? pid.GetString() ?? "" : "";
                    var name = payload.TryGetProperty("name", out var n) ? n.GetString() : null;
                    var color = payload.TryGetProperty("avatarColor", out var c) ? c.GetString() : null;
                    var icon = payload.TryGetProperty("avatarIcon", out var ic) ? ic.GetString() : null;
                    bool ok = _profiles.UpdateProfile(profileId, name, color, icon);
                    result = new
                    {
                        ok,
                        activeProfile = _profiles.ActiveProfile,
                        profiles = _profiles.GetAllProfiles()
                    };
                    break;
                }

                case "profile:delete":
                {
                    var profileId = payload.TryGetProperty("id", out var pid) ? pid.GetString() ?? "" : "";
                    var (ok, msg) = _profiles.DeleteProfile(profileId);
                    if (ok) ReloadActiveProfileState();
                    var games = await Task.Run(() => _scanner.ScanAll(_accounts, _emulators));
                    result = BuildProfileStatePayload(ok, msg, games);
                    break;
                }

                case "profile:ask-startup":
                {
                    bool enabled = payload.TryGetProperty("enabled", out var en) && en.GetBoolean();
                    _profiles.AskOnStartup = enabled;
                    result = new { ok = true, askProfileOnStartup = _profiles.AskOnStartup };
                    break;
                }

                // ── Trophies ──
                case "trophies:get":
                {
                    result = new { ok = true, trophies = _trophies.GetSummary() };
                    break;
                }

                case "trophies:sync":
                {
                    var games = _scanner.LastCatalog.Count > 0 ? _scanner.LastCatalog : await Task.Run(() => _scanner.ScanAll(_accounts, _emulators));
                    var summary = await _trophies.SyncAllAsync(games, _accounts, (stage, pct) =>
                    {
                        if (!IsDisposed && IsHandleCreated)
                            BeginInvoke(() => SendEvent("trophies:progress", new { stage, pct }));
                    });
                    result = new { ok = true, trophies = summary };
                    break;
                }

                case "art:color":
                {
                    var gameId = payload.TryGetProperty("id", out var gid) ? gid.GetString() ?? "" : "";
                    var url = payload.TryGetProperty("url", out var u) ? u.GetString() : null;
                    var color = await _artColors.GetOrExtractAsync(gameId, url, _scanner.SteamLibraryCacheDir);
                    result = new { ok = color != null, id = gameId, color };
                    break;
                }

                // ── RecompLauncher Catalog ──
                case "recomp:catalog":
                {
                    bool force = payload.TryGetProperty("force", out var f) && f.GetBoolean();
                    var search = payload.TryGetProperty("search", out var s) ? s.GetString() : null;
                    var origin = payload.TryGetProperty("origin", out var o) ? o.GetString() : null;
                    var sort = payload.TryGetProperty("sort", out var so) ? so.GetString() : "popular";
                    int limit = payload.TryGetProperty("limit", out var l) && l.TryGetInt32(out var li) ? li : 72;

                    var loaded = await _recomps.LoadCatalogAsync(force);
                    if (!loaded.Ok && loaded.Items.Count == 0)
                    {
                        result = loaded;
                    }
                    else
                    {
                        result = _recomps.Query(search, origin, sort, limit);
                    }
                    break;
                }

                case "recomp:download":
                {
                    var recompId = payload.TryGetProperty("id", out var rid) ? rid.GetString() ?? "" : "";
                    var (ok, msg, added) = await _recomps.DownloadAndInstallAsync(recompId, (stage, pct) =>
                    {
                        if (!IsDisposed && IsHandleCreated)
                            BeginInvoke(() => SendEvent("recomp:progress", new { id = recompId, stage, pct }));
                    });
                    var games = ok ? await Task.Run(() => _scanner.ScanAll(_accounts, _emulators)) : null;
                    result = new { ok, message = msg, added, games };
                    break;
                }

                case "recomp:link":
                {
                    var recompId = payload.TryGetProperty("id", out var rid) ? rid.GetString() ?? "" : "";
                    var entry = _recomps.FindById(recompId);
                    if (entry == null)
                    {
                        result = new { ok = false, message = "Recomp não encontrado." };
                        break;
                    }
                    using var dlg = new OpenFileDialog
                    {
                        Title = $"Selecionar executável de {entry.Name}",
                        Filter = "Executáveis (*.exe)|*.exe|Todos os arquivos (*.*)|*.*",
                        RestoreDirectory = true
                    };
                    if (dlg.ShowDialog(this) == DialogResult.OK)
                    {
                        var added = _recomps.RegisterLinkedRecomp(entry, dlg.FileName);
                        var games = await Task.Run(() => _scanner.ScanAll(_accounts, _emulators));
                        result = new { ok = true, message = $"{entry.Name} vinculado à biblioteca!", added, games };
                    }
                    else
                    {
                        result = new { ok = false, cancelled = true };
                    }
                    break;
                }

                case "recomp:open-releases":
                {
                    var recompId = payload.TryGetProperty("id", out var rid) ? rid.GetString() : null;
                    _recomps.OpenReleasesPage(recompId);
                    result = new { ok = true };
                    break;
                }

                // ── Deep PC Game Scanner ──
                case "scan:pc":
                {
                    bool pickFolder = payload.TryGetProperty("pickFolder", out var pf) && pf.GetBoolean();
                    string? folder = null;
                    if (pickFolder)
                    {
                        using var fbd = new FolderBrowserDialog
                        {
                            Description = "Escolha uma pasta onde seus jogos estão instalados",
                            UseDescriptionForTitle = true
                        };
                        if (fbd.ShowDialog(this) != DialogResult.OK)
                        {
                            result = new { ok = false, cancelled = true };
                            break;
                        }
                        folder = fbd.SelectedPath;
                    }

                    var candidates = await _pcScanner.ScanAsync(folder, _scanner.LastCatalog, (stage, pct) =>
                    {
                        if (!IsDisposed && IsHandleCreated)
                            BeginInvoke(() => SendEvent("scan:progress", new { stage, pct }));
                    });
                    result = new { ok = true, folder, candidates };
                    break;
                }

                case "scan:import":
                {
                    var customList = _store.LoadCustomGames();
                    int addedCount = 0;
                    if (payload.TryGetProperty("items", out var itemsEl) && itemsEl.ValueKind == JsonValueKind.Array)
                    {
                        foreach (var el in itemsEl.EnumerateArray())
                        {
                            var name = el.TryGetProperty("name", out var n) ? n.GetString() : null;
                            var exe = el.TryGetProperty("exePath", out var ex) ? ex.GetString() : null;
                            var dir = el.TryGetProperty("installDir", out var dr) ? dr.GetString() : null;
                            if (string.IsNullOrWhiteSpace(name) || string.IsNullOrWhiteSpace(exe)) continue;
                            if (customList.Any(c => c.ExePath.Equals(exe, StringComparison.OrdinalIgnoreCase))) continue;

                            customList.Add(new CustomGameEntry
                            {
                                Id = $"custom:{Guid.NewGuid():N}",
                                Name = name.Trim(),
                                ExePath = exe,
                                InstallDir = dir ?? Path.GetDirectoryName(exe) ?? "",
                                Platform = "custom",
                                AddedAt = DateTimeOffset.UtcNow.ToUnixTimeMilliseconds()
                            });
                            addedCount++;
                        }
                    }
                    if (addedCount > 0) _store.SaveCustomGames(customList);
                    var games = await Task.Run(() => _scanner.ScanAll(_accounts, _emulators));
                    result = new { ok = true, addedCount, games };
                    break;
                }

                // ── Multi-Source Cover Search & Overrides (SteamGridDB + Libretro + GOG + XBOX + Steam + RAWG) ──
                case "covers:save-key":
                {
                    if (payload.TryGetProperty("apiKey", out var ak))
                        _prefs.SteamGridDbApiKey = (ak.GetString() ?? "").Trim();
                    if (payload.TryGetProperty("rawgApiKey", out var rk))
                        _prefs.RawgApiKey = (rk.GetString() ?? "").Trim();
                    _store.SavePrefs(_prefs);
                    result = new
                    {
                        ok = true,
                        hasKey = !string.IsNullOrWhiteSpace(_prefs.SteamGridDbApiKey),
                        hasRawgKey = !string.IsNullOrWhiteSpace(_prefs.RawgApiKey)
                    };
                    break;
                }

                case "covers:search":
                {
                    var query = payload.TryGetProperty("query", out var q) ? q.GetString() ?? "" : "";
                    var src = payload.TryGetProperty("source", out var sEl) ? sEl.GetString() ?? "all" : "all";
                    var hint = payload.TryGetProperty("platformHint", out var hEl) ? hEl.GetString() : null;
                    var (ok, source, found, error) = await _covers.SearchGamesAsync(
                        query,
                        _prefs.SteamGridDbApiKey,
                        src,
                        _prefs.RawgApiKey,
                        hint);
                    result = new
                    {
                        ok,
                        source,
                        games = found,
                        error,
                        hasKey = !string.IsNullOrWhiteSpace(_prefs.SteamGridDbApiKey),
                        hasRawgKey = !string.IsNullOrWhiteSpace(_prefs.RawgApiKey)
                    };
                    break;
                }

                case "covers:assets":
                {
                    var providerId = payload.TryGetProperty("providerId", out var pid) ? pid.GetString() ?? "" : "";
                    var source = payload.TryGetProperty("source", out var src) ? src.GetString() ?? "steam-public" : "steam-public";
                    var kind = payload.TryGetProperty("kind", out var k) ? k.GetString() ?? "grid" : "grid";
                    var (ok, assets, error) = await _covers.GetAssetsAsync(providerId, source, kind, _prefs.SteamGridDbApiKey);
                    result = new { ok, assets, error };
                    break;
                }

                case "covers:web-search":
                {
                    var query = payload.TryGetProperty("query", out var q) ? q.GetString() ?? "" : "";
                    var plat = payload.TryGetProperty("platformLabel", out var pl) ? pl.GetString() : null;
                    var kind = payload.TryGetProperty("kind", out var k) ? k.GetString() ?? "grid" : "grid";
                    var (ok, assets, error) = await _covers.SearchWebImagesAsync(query, plat, kind);
                    result = new { ok, assets, error };
                    break;
                }

                case "covers:apply":
                {
                    var gameId = payload.TryGetProperty("gameId", out var gid) ? gid.GetString() ?? "" : "";
                    var kind = payload.TryGetProperty("kind", out var k) ? k.GetString() ?? "grid" : "grid";
                    var url = payload.TryGetProperty("url", out var u) ? u.GetString() : null;

                    var (ok, localUrl, error) = await _covers.ApplyArtworkAsync(gameId, kind, url);
                    ArtworkColorDto? newColor = null;
                    if (ok && kind != "hero" && !string.IsNullOrWhiteSpace(localUrl))
                        newColor = await _artColors.GetOrExtractAsync(gameId, localUrl, _scanner.SteamLibraryCacheDir);

                    var games = ok ? await Task.Run(() => _scanner.ScanAll(_accounts, _emulators)) : null;
                    result = new { ok, localUrl, error, color = newColor, games };
                    break;
                }

                case "covers:pick-local":
                {
                    var gameId = payload.TryGetProperty("gameId", out var gid) ? gid.GetString() ?? "" : "";
                    var kind = payload.TryGetProperty("kind", out var k) ? k.GetString() ?? "grid" : "grid";
                    using var dlg = new OpenFileDialog
                    {
                        Title = kind == "hero" ? "Escolher imagem de fundo (Hero)" : "Escolher capa do jogo",
                        Filter = "Imagens (*.jpg;*.jpeg;*.png;*.webp)|*.jpg;*.jpeg;*.png;*.webp",
                        RestoreDirectory = true
                    };
                    if (dlg.ShowDialog(this) != DialogResult.OK)
                    {
                        result = new { ok = false, cancelled = true };
                        break;
                    }
                    var (ok, localUrl, error) = await _covers.ApplyArtworkAsync(gameId, kind, null, dlg.FileName);
                    ArtworkColorDto? newColor = null;
                    if (ok && kind != "hero" && !string.IsNullOrWhiteSpace(localUrl))
                        newColor = await _artColors.GetOrExtractAsync(gameId, localUrl, _scanner.SteamLibraryCacheDir);

                    var games = ok ? await Task.Run(() => _scanner.ScanAll(_accounts, _emulators)) : null;
                    result = new { ok, localUrl, error, color = newColor, games };
                    break;
                }

                case "covers:auto-fetch":
                {
                    if (_autoCoversCts != null)
                    {
                        result = new { ok = false, busy = true, message = "Download automático de capas já está em andamento." };
                        break;
                    }

                    _autoCoversCts = new CancellationTokenSource();
                    var ct = _autoCoversCts.Token;
                    try
                    {
                        var catalog = _scanner.LastCatalog.Count > 0
                            ? _scanner.LastCatalog.ToList()
                            : await Task.Run(() => _scanner.ScanAll(_accounts, _emulators));

                        var summary = await _covers.AutoFetchMissingCoversAsync(
                            catalog,
                            _prefs.SteamGridDbApiKey,
                            _scanner.SteamLibraryCacheDir,
                            (cur, total, found, name) =>
                            {
                                if (IsDisposed || !IsHandleCreated) return;
                                int pct = total > 0 ? Math.Min(100, (int)Math.Round(cur * 100.0 / total)) : 100;
                                BeginInvoke(() => SendEvent("covers:auto-progress", new
                                {
                                    current = cur,
                                    total,
                                    found,
                                    gameName = name,
                                    pct
                                }));
                            },
                            ct,
                            _prefs.RawgApiKey);

                        var refreshed = await Task.Run(() => _scanner.ScanAll(_accounts, _emulators));
                        _playtime.ApplyPlaytimeToCatalog(refreshed, _saveBackups, _emulators);
                        result = new
                        {
                            ok = true,
                            updated = summary.UpdatedCount,
                            total = summary.TotalCandidates,
                            skipped = summary.SkippedCount,
                            cancelled = summary.Cancelled,
                            unresolvedGames = summary.UnresolvedGames,
                            games = refreshed,
                            artColors = _artColors.GetCachedSnapshot()
                        };
                    }
                    finally
                    {
                        _autoCoversCts?.Dispose();
                        _autoCoversCts = null;
                    }
                    break;
                }

                case "covers:auto-cancel":
                {
                    _autoCoversCts?.Cancel();
                    result = new { ok = true };
                    break;
                }

                case "shell:open-url":
                {
                    var url = payload.TryGetProperty("url", out var u) ? u.GetString() : null;
                    if (!string.IsNullOrWhiteSpace(url) &&
                        (url.StartsWith("https://", StringComparison.OrdinalIgnoreCase) ||
                         url.StartsWith("http://", StringComparison.OrdinalIgnoreCase)))
                    {
                        Process.Start(new ProcessStartInfo { FileName = url, UseShellExecute = true });
                        result = new { ok = true };
                    }
                    else
                    {
                        result = new { ok = false };
                    }
                    break;
                }

                case "library:refresh":
                {
                    var games = await Task.Run(() => _scanner.ScanAll(_accounts, _emulators));
                    result = new { ok = true, games, accounts = _accounts.GetAccountsSnapshot() };
                    break;
                }

                case "game:launch":
                {
                    var gameId = payload.TryGetProperty("id", out var g) ? g.GetString() ?? "" : "";
                    var (ok, msg) = _scanner.LaunchGame(gameId, _emulators, _mods);
                    _prefs = _store.LoadPrefs();
                    if (ok)
                    {
                        _frameGen.PrepareForGameLaunch(gameId);
                        BeginGameLaunchFocusHandoff();
                    }
                    if (ok && _prefs.NativeToastsEnabled)
                        _toastOverlay.Enqueue("Iniciando jogo", msg, "▶", Color.FromArgb(56, 189, 248));
                    result = new { ok, message = msg, prefs = _prefs };
                    break;
                }

                // ── FPS Overlay & PS5 Native Toasts ──
                case "fps:config":
                {
                    bool enabled = payload.TryGetProperty("enabled", out var en) ? en.GetBoolean() : _prefs.FpsOverlayEnabled;
                    var style = payload.TryGetProperty("style", out var st) ? st.GetString() ?? _prefs.FpsOverlayStyle : _prefs.FpsOverlayStyle;
                    var corner = payload.TryGetProperty("corner", out var co) ? co.GetString() ?? _prefs.FpsOverlayCorner : _prefs.FpsOverlayCorner;
                    double scale = payload.TryGetProperty("scale", out var sc) && sc.TryGetDouble(out var scVal)
                        ? Math.Clamp(scVal, 0.60, 1.60)
                        : _prefs.FpsOverlayScale;
                    double opacity = payload.TryGetProperty("opacity", out var op) && op.TryGetDouble(out var opVal)
                        ? Math.Clamp(opVal, 0.30, 1.00)
                        : _prefs.FpsOverlayOpacity;

                    _prefs.FpsOverlayEnabled = enabled;
                    _prefs.FpsOverlayStyle = style;
                    _prefs.FpsOverlayCorner = corner;
                    _prefs.FpsOverlayScale = scale;
                    _prefs.FpsOverlayOpacity = opacity;
                    _store.SavePrefs(_prefs);
                    _fpsOverlay.ApplySettings(enabled, style, corner, scale, opacity);

                    result = new
                    {
                        ok = true,
                        enabled = _fpsOverlay.IsEnabled,
                        style,
                        corner,
                        scale,
                        opacity,
                        presentMonInstalled = _fpsOverlay.IsPresentMonInstalled,
                        hasEtwPermission = FpsOverlayService.HasEtwPermission(),
                        etwAccessDenied = _fpsOverlay.EtwAccessDenied
                    };
                    break;
                }

                case "fps:install-presentmon":
                {
                    var (ok, msg) = await _fpsOverlay.InstallPresentMonAsync();
                    result = new
                    {
                        ok,
                        message = msg,
                        presentMonInstalled = _fpsOverlay.IsPresentMonInstalled,
                        hasEtwPermission = FpsOverlayService.HasEtwPermission()
                    };
                    break;
                }

                case "fps:grant-etw":
                {
                    var (ok, msg) = await Task.Run(() => FpsOverlayService.GrantEtwPermissionElevated());
                    result = new
                    {
                        ok,
                        message = msg,
                        hasEtwPermission = FpsOverlayService.HasEtwPermission()
                    };
                    break;
                }

                case "toast:test":
                {
                    _toastOverlay.Enqueue("LUME CONSOLE", "Notificação estilo PS5 ativa por cima de jogos!", "🏆", Color.FromArgb(124, 92, 255));
                    result = new { ok = true };
                    break;
                }

                // ── Emulators & Classic Consoles (#7 Official Auto-Installer + BIOS Checker) ──
                case "emu:list":
                {
                    result = new { ok = true, emulators = BuildEmulatorsWithBios() };
                    break;
                }

                case "emu:release-info":
                {
                    var emuId = payload.TryGetProperty("id", out var eid) ? eid.GetString() ?? "" : "";
                    var info = await _emuInstaller.GetLatestReleaseInfoAsync(emuId);
                    result = new { ok = true, release = info };
                    break;
                }

                case "emu:install":
                {
                    var emuId = payload.TryGetProperty("id", out var eid) ? eid.GetString() ?? "" : "";
                    var (ok, msg, exePath, ver) = await _emuInstaller.InstallOrUpdateAsync(emuId);
                    var games = ok ? await Task.Run(() => _scanner.ScanAll(_accounts, _emulators)) : null;
                    result = new { ok, message = msg, exePath, version = ver, emulators = BuildEmulatorsWithBios(), games };
                    break;
                }

                case "emu:open-bios":
                {
                    var emuId = payload.TryGetProperty("id", out var eid) ? eid.GetString() ?? "" : "";
                    result = new { ok = _emuInstaller.OpenBiosFolder(emuId) };
                    break;
                }

                case "emu:pick-exe":
                {
                    var emuId = payload.TryGetProperty("id", out var eid) ? eid.GetString() ?? "" : "";
                    using var dlg = new OpenFileDialog
                    {
                        Title = $"Selecionar executável do emulador ({emuId.ToUpperInvariant()})",
                        Filter = "Executáveis (*.exe)|*.exe",
                        RestoreDirectory = true
                    };
                    if (dlg.ShowDialog(this) != DialogResult.OK) { result = new { ok = false, cancelled = true }; break; }
                    bool ok = _emulators.SetEmulatorExe(emuId, dlg.FileName);
                    var games = await Task.Run(() => _scanner.ScanAll(_accounts, _emulators));
                    result = new { ok, emulators = BuildEmulatorsWithBios(), games };
                    break;
                }

                case "emu:pick-roms":
                {
                    var emuId = payload.TryGetProperty("id", out var eid) ? eid.GetString() ?? "" : "";
                    using var fbd = new FolderBrowserDialog
                    {
                        Description = $"Escolha a pasta de ROMs / ISOs para {emuId.ToUpperInvariant()}",
                        UseDescriptionForTitle = true
                    };
                    if (fbd.ShowDialog(this) != DialogResult.OK) { result = new { ok = false, cancelled = true }; break; }
                    bool ok = _emulators.SetRomsDir(emuId, fbd.SelectedPath);
                    var games = await Task.Run(() => _scanner.ScanAll(_accounts, _emulators));
                    result = new { ok, emulators = BuildEmulatorsWithBios(), games };
                    break;
                }

                case "emu:open":
                {
                    var emuId = payload.TryGetProperty("id", out var eid) ? eid.GetString() ?? "" : "";
                    _emulators.OpenEmulatorApp(emuId);
                    result = new { ok = true };
                    break;
                }

                // ── Per-Game Mods, HD Texture Packs & Launch Options (#10) ──
                case "mods:get":
                {
                    var gid = payload.TryGetProperty("id", out var gEl) ? gEl.GetString() ?? "" : "";
                    var game = _scanner.LastCatalog.FirstOrDefault(x => x.Id == gid);
                    if (game == null) { result = new { ok = false, message = "Jogo não encontrado." }; break; }
                    result = new { ok = true, state = _mods.GetGameModsState(game) };
                    break;
                }

                case "mods:save-config":
                {
                    var gid = payload.TryGetProperty("id", out var gEl) ? gEl.GetString() ?? "" : "";
                    var args = payload.TryGetProperty("launchArgs", out var aEl) ? aEl.GetString() : null;
                    var envText = payload.TryGetProperty("envVarsText", out var eEl) ? eEl.GetString() : null;
                    _mods.SaveConfig(gid, args, null, envText);
                    var game = _scanner.LastCatalog.FirstOrDefault(x => x.Id == gid);
                    result = new { ok = true, message = "Parâmetros de execução salvos!", state = game != null ? _mods.GetGameModsState(game) : null };
                    break;
                }

                case "mods:toggle":
                {
                    var gid = payload.TryGetProperty("id", out var gEl) ? gEl.GetString() ?? "" : "";
                    var modName = payload.TryGetProperty("modName", out var mEl) ? mEl.GetString() ?? "" : "";
                    bool enable = payload.TryGetProperty("enable", out var enEl) && enEl.GetBoolean();
                    var game = _scanner.LastCatalog.FirstOrDefault(x => x.Id == gid);
                    if (game == null) { result = new { ok = false, message = "Jogo não encontrado." }; break; }
                    var (ok, msg, st) = _mods.ToggleMod(game, modName, enable);
                    result = new { ok, message = msg, state = st };
                    break;
                }

                case "mods:import":
                {
                    var gid = payload.TryGetProperty("id", out var gEl) ? gEl.GetString() ?? "" : "";
                    var game = _scanner.LastCatalog.FirstOrDefault(x => x.Id == gid);
                    if (game == null) { result = new { ok = false, message = "Jogo não encontrado." }; break; }
                    using var dlg = new OpenFileDialog
                    {
                        Title = $"Importar Mod / Textura HD para {game.Name}",
                        Filter = "Mods & Pacotes (*.zip;*.pak;*.nrm;*.otr;*.o2r;*.dll;*.asi;*.7z)|*.zip;*.pak;*.nrm;*.otr;*.o2r;*.dll;*.asi;*.7z|Todos os arquivos (*.*)|*.*",
                        RestoreDirectory = true
                    };
                    if (dlg.ShowDialog(this) != DialogResult.OK) { result = new { ok = false, cancelled = true }; break; }
                    var (ok, msg, st) = _mods.ImportModFile(game, dlg.FileName);
                    result = new { ok, message = msg, state = st };
                    break;
                }

                case "mods:pick-dir":
                {
                    var gid = payload.TryGetProperty("id", out var gEl) ? gEl.GetString() ?? "" : "";
                    var game = _scanner.LastCatalog.FirstOrDefault(x => x.Id == gid);
                    if (game == null) { result = new { ok = false, message = "Jogo não encontrado." }; break; }
                    using var fbd = new FolderBrowserDialog
                    {
                        Description = $"Escolha a pasta de Mods / Texturas HD de {game.Name}",
                        UseDescriptionForTitle = true
                    };
                    if (fbd.ShowDialog(this) != DialogResult.OK) { result = new { ok = false, cancelled = true }; break; }
                    _mods.SaveConfig(gid, null, fbd.SelectedPath, null);
                    result = new { ok = true, message = "Pasta de mods definida!", state = _mods.GetGameModsState(game) };
                    break;
                }

                case "mods:open-folder":
                {
                    var gid = payload.TryGetProperty("id", out var gEl) ? gEl.GetString() ?? "" : "";
                    var game = _scanner.LastCatalog.FirstOrDefault(x => x.Id == gid);
                    result = new { ok = game != null && _mods.OpenModsFolder(game) };
                    break;
                }

                // ── Media Controls (Unified SMTC + Local PC MP3 + Always-On-Top Transparent Overlay) ──
                case "media:cmd":
                {
                    var action = payload.TryGetProperty("action", out var a) ? a.GetString() ?? "" : "";
                    bool ok = await HandleUnifiedMediaCommandAsync(action);
                    PublishUnifiedMediaUpdate();
                    result = new { ok, media = GetEffectiveMediaSnapshot() };
                    break;
                }

                case "media:state":
                {
                    await _media.RefreshAsync();
                    var snap = GetEffectiveMediaSnapshot();
                    _audioOverlay.UpdateSnapshot(snap);
                    result = new { ok = true, media = snap, audioOverlay = BuildAudioOverlayState() };
                    break;
                }

                case "media:cycle-session":
                {
                    await _media.CycleSessionAsync();
                    PublishUnifiedMediaUpdate();
                    result = new { ok = true, media = GetEffectiveMediaSnapshot() };
                    break;
                }

                case "media:open-app":
                {
                    var app = payload.TryGetProperty("app", out var ap) ? ap.GetString() ?? "" : "";
                    result = new { ok = MediaControlService.OpenMusicApp(app) };
                    break;
                }

                case "media:seek":
                {
                    double pos = payload.TryGetProperty("position", out var ps) && ps.TryGetDouble(out var p) ? p : 0;
                    bool ok = await HandleUnifiedSeekAsync(pos);
                    PublishUnifiedMediaUpdate();
                    result = new { ok, media = GetEffectiveMediaSnapshot() };
                    break;
                }

                case "media:volume":
                {
                    int pct = payload.TryGetProperty("percent", out var pc) && pc.TryGetInt32(out var v) ? v : 100;
                    HandleUnifiedVolume(pct);
                    PublishUnifiedMediaUpdate();
                    result = new { ok = true, media = GetEffectiveMediaSnapshot() };
                    break;
                }

                case "audio:open-service":
                {
                    var svc = payload.TryGetProperty("service", out var sEl) ? sEl.GetString() ?? "spotify" : "spotify";
                    var url = payload.TryGetProperty("url", out var uEl) ? uEl.GetString() : null;
                    OpenAudioServiceNonModal(svc, url);
                    result = new { ok = true };
                    break;
                }

                case "audio:stop-service":
                {
                    BeginInvoke(() => _audioServiceForm?.StopAndHide());
                    result = new { ok = true };
                    break;
                }

                case "audio:restore-service":
                {
                    BeginInvoke(RestoreAudioServiceWindow);
                    result = new { ok = true };
                    break;
                }

                case "audio:overlay-config":
                {
                    if (payload.TryGetProperty("enabled", out var enEl))
                        _prefs.AudioOverlayEnabled = enEl.GetBoolean();
                    if (payload.TryGetProperty("opacity", out var opEl) && opEl.TryGetDouble(out var op))
                        _prefs.AudioOverlayOpacity = Math.Clamp(op, 0.25, 0.96);
                    if (payload.TryGetProperty("compact", out var cmEl))
                        _prefs.AudioOverlayCompact = cmEl.GetBoolean();
                    if (payload.TryGetProperty("ghost", out var ghEl))
                        _prefs.AudioOverlayGhost = ghEl.GetBoolean();
                    string? snapCorner = payload.TryGetProperty("corner", out var cEl) ? cEl.GetString() : null;
                    if (payload.TryGetProperty("resetPos", out var rpEl) && rpEl.GetBoolean())
                        snapCorner = "br";
                    if (!string.IsNullOrWhiteSpace(snapCorner))
                    {
                        _prefs.AudioOverlayX = -1;
                        _prefs.AudioOverlayY = -1;
                    }
                    _store.SavePrefs(_prefs);
                    BeginInvoke(() =>
                    {
                        _audioOverlay.Configure(
                            _prefs.AudioOverlayOpacity,
                            _prefs.AudioOverlayCompact,
                            _prefs.AudioOverlayGhost,
                            _prefs.AudioOverlayX,
                            _prefs.AudioOverlayY);
                        if (!string.IsNullOrWhiteSpace(snapCorner))
                        {
                            _audioOverlay.SnapToCorner(snapCorner);
                            _prefs.AudioOverlayX = _audioOverlay.Location.X;
                            _prefs.AudioOverlayY = _audioOverlay.Location.Y;
                            _store.SavePrefs(_prefs);
                        }
                        if (_prefs.AudioOverlayEnabled)
                        {
                            _audioOverlay.UpdateSnapshot(GetEffectiveMediaSnapshot());
                            _audioOverlay.SetContextState(WindowState != FormWindowState.Minimized && IsAppWindowForeground(), _audioServiceForm?.IsRunningInBackground ?? false);
                            _audioOverlay.ShowOverlay();
                        }
                        else
                        {
                            _audioOverlay.HideOverlay();
                        }
                        SendEvent("audio-overlay:state", BuildAudioOverlayState());
                    });
                    result = new { ok = true, audioOverlay = BuildAudioOverlayState() };
                    break;
                }

                case "local-audio:state":
                {
                    result = new { ok = true, localAudio = _localAudio.GetSnapshot() };
                    break;
                }

                case "local-audio:add-folder":
                {
                    string? chosen = null;
                    using (var fbd = new FolderBrowserDialog { Description = "Selecione uma pasta com músicas (MP3, FLAC, WAV, M4A, OGG...)", UseDescriptionForTitle = true })
                    {
                        if (fbd.ShowDialog(this) == DialogResult.OK)
                            chosen = fbd.SelectedPath;
                    }
                    var snap = string.IsNullOrWhiteSpace(chosen) ? _localAudio.GetSnapshot() : _localAudio.AddFolder(chosen);
                    result = new { ok = !string.IsNullOrWhiteSpace(chosen), localAudio = snap };
                    break;
                }

                case "local-audio:remove-folder":
                {
                    var folder = payload.TryGetProperty("folder", out var fEl) ? fEl.GetString() ?? "" : "";
                    result = new { ok = true, localAudio = _localAudio.RemoveFolder(folder) };
                    break;
                }

                case "local-audio:add-files":
                {
                    string[]? chosen = null;
                    using (var ofd = new OpenFileDialog
                    {
                        Title = "Selecionar músicas do PC",
                        Filter = "Arquivos de Áudio|*.mp3;*.flac;*.wav;*.m4a;*.aac;*.ogg;*.wma;*.opus|Todos os arquivos|*.*",
                        Multiselect = true
                    })
                    {
                        if (ofd.ShowDialog(this) == DialogResult.OK)
                            chosen = ofd.FileNames;
                    }
                    var snap = (chosen == null || chosen.Length == 0) ? _localAudio.GetSnapshot() : _localAudio.AddFiles(chosen);
                    result = new { ok = chosen != null && chosen.Length > 0, localAudio = snap };
                    break;
                }

                case "local-audio:play":
                {
                    var trackId = payload.TryGetProperty("id", out var idEl) ? idEl.GetString() ?? "" : "";
                    if (_audioCd.IsPlaying) _audioCd.CdCommand("stop");
                    var snap = string.IsNullOrWhiteSpace(trackId) ? _localAudio.TogglePlayPause() : _localAudio.PlayById(trackId);
                    PublishUnifiedMediaUpdate();
                    result = new { ok = true, localAudio = snap, media = GetEffectiveMediaSnapshot() };
                    break;
                }

                case "local-audio:cmd":
                {
                    var act = payload.TryGetProperty("action", out var aEl) ? aEl.GetString() ?? "" : "";
                    var snap = act switch
                    {
                        "playpause" => _localAudio.TogglePlayPause(),
                        "next" => _localAudio.Next(),
                        "prev" => _localAudio.Prev(),
                        "stop" => _localAudio.Stop(),
                        "shuffle" => _localAudio.ToggleShuffle(),
                        "repeat" => _localAudio.CycleRepeat(),
                        "mute" => _localAudio.ToggleMute(),
                        "clear" => _localAudio.ClearAll(),
                        _ => _localAudio.GetSnapshot()
                    };
                    PublishUnifiedMediaUpdate();
                    result = new { ok = true, localAudio = snap, media = GetEffectiveMediaSnapshot() };
                    break;
                }

                case "local-audio:volume":
                {
                    int pct = payload.TryGetProperty("percent", out var pc) && pc.TryGetInt32(out var v) ? v : 85;
                    var snap = _localAudio.SetVolume(pct);
                    PublishUnifiedMediaUpdate();
                    result = new { ok = true, localAudio = snap };
                    break;
                }

                case "audiocd:state":
                {
                    result = new { ok = true, audioCd = _audioCd.GetCdState() };
                    break;
                }

                case "audiocd:scan":
                {
                    var drive = payload.TryGetProperty("drive", out var dEl) ? dEl.GetString() : null;
                    var forceOnline = payload.TryGetProperty("forceOnline", out var fEl) && fEl.ValueKind == JsonValueKind.True;
                    var st = await _audioCd.ScanAndAutoTagCdAsync(drive, forceOnline);
                    result = new { ok = true, audioCd = st };
                    break;
                }

                case "audiocd:play-track":
                {
                    int trackNum = payload.TryGetProperty("trackNumber", out var tEl) && tEl.TryGetInt32(out var tn) ? tn : 1;
                    // Pause local audio if playing so CD doesn't overlap
                    if (_localAudio.IsPlaying) _localAudio.TogglePlayPause();
                    var st = _audioCd.PlayCdTrack(trackNum);
                    PublishUnifiedMediaUpdate();
                    result = new { ok = true, audioCd = st, media = GetEffectiveMediaSnapshot() };
                    break;
                }

                case "audiocd:cmd":
                {
                    var act = payload.TryGetProperty("action", out var aEl) ? aEl.GetString() ?? "" : "";
                    if (act.Equals("playpause", StringComparison.OrdinalIgnoreCase) && !_audioCd.IsPlaying && _localAudio.IsPlaying)
                        _localAudio.TogglePlayPause();
                    var st = _audioCd.CdCommand(act);
                    PublishUnifiedMediaUpdate();
                    result = new { ok = true, audioCd = st, media = GetEffectiveMediaSnapshot() };
                    break;
                }

                case "audiocd:rip":
                {
                    var format = payload.TryGetProperty("format", out var fEl) ? fEl.GetString() ?? "flac" : "flac";
                    string? targetBase = payload.TryGetProperty("targetDir", out var tdEl) ? tdEl.GetString() : null;
                    var ffmpeg = _broadcast.FindFfmpegPath();
                    var (ok, msg, outDir) = await _audioCd.RipAudioCdAsync(format, targetBase, ffmpeg);
                    LocalAudioSnapshot? laSnap = null;
                    if (ok && !string.IsNullOrWhiteSpace(outDir) && Directory.Exists(outDir))
                    {
                        laSnap = _localAudio.AddFolder(outDir);
                    }
                    result = new { ok, message = msg, outputDir = outDir, localAudio = laSnap, audioCd = _audioCd.GetCdState() };
                    break;
                }

                case "tagger:search":
                {
                    var artist = payload.TryGetProperty("artist", out var arEl) ? arEl.GetString() ?? "" : "";
                    var album = payload.TryGetProperty("album", out var alEl) ? alEl.GetString() ?? "" : "";
                    var source = payload.TryGetProperty("source", out var sEl) ? sEl.GetString() ?? "all" : "all";
                    int expectedTracks = payload.TryGetProperty("expectedTracks", out var etEl) && etEl.TryGetInt32(out var et) ? et : 0;
                    var matches = await _audioCd.SearchAlbumMultiSourceAsync(artist, album, source, expectedTracks);
                    result = new { ok = true, matches };
                    break;
                }

                case "tagger:apply-cd":
                {
                    if (!payload.TryGetProperty("match", out var mEl))
                    {
                        result = new { ok = false, message = "Álbum não informado." };
                        break;
                    }
                    var match = JsonSerializer.Deserialize<AlbumSearchResultDto>(mEl.GetRawText(), new JsonSerializerOptions { PropertyNameCaseInsensitive = true });
                    if (match == null)
                    {
                        result = new { ok = false, message = "Dados inválidos do álbum." };
                        break;
                    }
                    var st = _audioCd.ApplyAlbumMatchToCd(match);
                    result = new { ok = true, audioCd = st };
                    break;
                }

                case "tagger:pick-folder":
                {
                    string? chosen = null;
                    using (var fbd = new FolderBrowserDialog
                    {
                        Description = "Selecione a pasta de um álbum (MP3/FLAC/WAV/M4A/OGG) para aplicar Tags e Capa",
                        UseDescriptionForTitle = true
                    })
                    {
                        if (fbd.ShowDialog(this) == DialogResult.OK)
                            chosen = fbd.SelectedPath;
                    }
                    string guessArtist = "", guessAlbum = "";
                    if (!string.IsNullOrWhiteSpace(chosen))
                    {
                        var leaf = Path.GetFileName(chosen.TrimEnd('\\')) ?? "";
                        var parent = Path.GetFileName(Path.GetDirectoryName(chosen.TrimEnd('\\')) ?? "") ?? "";
                        var dashIdx = leaf.IndexOf(" - ", StringComparison.Ordinal);
                        if (dashIdx > 1 && dashIdx < leaf.Length - 3)
                        {
                            guessArtist = leaf[..dashIdx].Trim();
                            guessAlbum = leaf[(dashIdx + 3)..].Trim();
                        }
                        else
                        {
                            guessAlbum = leaf;
                            if (!string.IsNullOrWhiteSpace(parent) && parent.Length <= 48 &&
                                !parent.Equals("Music", StringComparison.OrdinalIgnoreCase) &&
                                !parent.Equals("Músicas", StringComparison.OrdinalIgnoreCase))
                            {
                                guessArtist = parent;
                            }
                        }
                    }
                    result = new { ok = !string.IsNullOrWhiteSpace(chosen), folder = chosen ?? "", guessArtist, guessAlbum };
                    break;
                }

                case "tagger:apply-folder":
                {
                    var folder = payload.TryGetProperty("folder", out var fEl) ? fEl.GetString() ?? "" : "";
                    if (string.IsNullOrWhiteSpace(folder) || !payload.TryGetProperty("match", out var mEl))
                    {
                        result = new { ok = false, message = "Pasta ou álbum não informados." };
                        break;
                    }
                    var match = JsonSerializer.Deserialize<AlbumSearchResultDto>(mEl.GetRawText(), new JsonSerializerOptions { PropertyNameCaseInsensitive = true });
                    if (match == null)
                    {
                        result = new { ok = false, message = "Dados inválidos do álbum." };
                        break;
                    }
                    var (ok, msg, count) = await _audioCd.ApplyAlbumMatchToLocalFolderAsync(folder, match);
                    var laSnap = ok ? _localAudio.RefreshLibrary() : _localAudio.GetSnapshot();
                    result = new { ok, message = msg, taggedCount = count, localAudio = laSnap };
                    break;
                }

                case "lyrics:fetch":
                {
                    var artist = payload.TryGetProperty("artist", out var arEl) ? arEl.GetString() ?? "" : "";
                    var title = payload.TryGetProperty("title", out var tiEl) ? tiEl.GetString() ?? "" : "";
                    var album = payload.TryGetProperty("album", out var alEl) ? alEl.GetString() ?? "" : "";
                    double dur = payload.TryGetProperty("durationSec", out var dEl) && dEl.TryGetDouble(out var dv) ? dv : 0;
                    var lyr = await _audioCd.FetchLyricsAsync(artist, title, album, dur);
                    result = new { ok = lyr.Found, lyrics = lyr };
                    break;
                }

                case "media:youtube-pip":
                {
                    var url = payload.TryGetProperty("url", out var u) ? u.GetString() : null;
                    OpenYouTubePipNonModal(url);
                    result = new { ok = true };
                    break;
                }

                case "pip:open-stream":
                {
                    var itemId = payload.TryGetProperty("id", out var iEl) ? iEl.GetString() ?? "" : "";
                    var title = payload.TryGetProperty("title", out var tEl) ? tEl.GetString() ?? "Stream IPTV" : "Stream IPTV";
                    var kind = payload.TryGetProperty("kind", out var kEl) ? kEl.GetString() ?? "live" : "live";
                    var poster = payload.TryGetProperty("poster", out var pEl) ? pEl.GetString() : null;
                    var url = payload.TryGetProperty("url", out var uEl) ? uEl.GetString() ?? "" : "";
                    double pos = payload.TryGetProperty("pos", out var psEl) && psEl.TryGetDouble(out var pv) ? pv : 0;
                    OpenStreamPipNonModal(itemId, title, kind, poster, url, pos);
                    result = new { ok = true };
                    break;
                }

                case "pip:open-service":
                {
                    var name = payload.TryGetProperty("name", out var nEl) ? nEl.GetString() ?? "Streaming" : "Streaming";
                    var url = payload.TryGetProperty("url", out var uEl) ? uEl.GetString() ?? "" : "";
                    if (string.IsNullOrWhiteSpace(url)) { result = new { ok = false }; break; }
                    OpenServicePipNonModal(name, url);
                    result = new { ok = true };
                    break;
                }

                case "streaming:scan-logins":
                {
                    var found = await ScanSavedStreamingLoginsAsync();
                    result = new { ok = true, logins = found };
                    break;
                }

                case "streaming:open-window":
                {
                    var name = payload.TryGetProperty("name", out var nEl) ? nEl.GetString() ?? "Streaming" : "Streaming";
                    var url = payload.TryGetProperty("url", out var uEl) ? uEl.GetString() ?? "" : "";
                    if (string.IsNullOrWhiteSpace(url)) { result = new { ok = false }; break; }
                    OpenStreamingWindowNonModal(name, url);
                    result = new { ok = true };
                    break;
                }

                case "store:open-browser":
                {
                    var store = payload.TryGetProperty("store", out var stEl) ? stEl.GetString() ?? "steam" : "steam";
                    var customUrl = payload.TryGetProperty("url", out var uEl) ? uEl.GetString() : null;
                    OpenStoreBrowserNonModal(store, customUrl);
                    result = new { ok = true };
                    break;
                }

                case "store:deals":
                {
                    var search = payload.TryGetProperty("search", out var q) ? q.GetString() : null;
                    var storeFilter = payload.TryGetProperty("store", out var sf) ? sf.GetString() : "all";
                    var sort = payload.TryGetProperty("sort", out var sr) ? sr.GetString() : "dealrating";
                    int page = payload.TryGetProperty("page", out var pg) && pg.TryGetInt32(out var pv) ? pv : 0;
                    var (ok, items, err) = await _deals.GetDealsAsync(search, storeFilter, sort, page);
                    result = new { ok, items, error = err };
                    break;
                }

                case "store:deals-br":
                {
                    var (ok, items, rate, err) = await _deals.GetBrazilFeaturedDealsAsync();
                    result = new { ok, items, rateBrl = Math.Round(rate, 2), error = err };
                    break;
                }

                case "store:deal-detail":
                {
                    var gameId = payload.TryGetProperty("gameId", out var gEl) ? gEl.GetString() ?? "" : "";
                    var steamAppId = payload.TryGetProperty("steamAppId", out var saEl) ? saEl.GetString() : null;
                    var (ok, title, thumb, best, offers, err) = await _deals.GetGameComparisonAsync(gameId, steamAppId);
                    result = new { ok, title, thumbUrl = thumb, bestPrice = best, offers, error = err };
                    break;
                }

                case "store:epic-free":
                {
                    bool force = payload.ValueKind == JsonValueKind.Object &&
                                 payload.TryGetProperty("force", out var fEl) && fEl.GetBoolean();
                    var (ok, items, err) = await _deals.GetEpicFreeGamesAsync(force);
                    result = new { ok, items, error = err };
                    break;
                }

                // ── Fase 2: Screenshots & Gallery (#15), Playtime Stats (#13), Steam Shortcuts (#19) ──
                case "screenshot:capture":
                {
                    var run = _scanner.GetRunningGame();
                    var (ok, msg, entry) = _screenshots.CaptureScreen(run.GameId, run.Running ? run.Name : "LumeStation", run.Platform);
                    if (ok && entry != null)
                        SendEvent("gallery:added", entry);
                    result = new { ok, message = msg, entry, gallery = _screenshots.GetGallery() };
                    break;
                }

                case "screenshot:list":
                {
                    var filter = payload.ValueKind == JsonValueKind.Object && payload.TryGetProperty("game", out var gEl)
                        ? gEl.GetString()
                        : null;
                    result = new { ok = true, items = _screenshots.GetGallery(filter), folder = _screenshots.ScreenshotsDir };
                    break;
                }

                case "screenshot:delete":
                {
                    var shotId = payload.TryGetProperty("id", out var idEl) ? idEl.GetString() ?? "" : "";
                    bool ok = _screenshots.DeleteScreenshot(shotId);
                    result = new { ok, items = _screenshots.GetGallery() };
                    break;
                }

                case "screenshot:open-folder":
                {
                    var fp = payload.ValueKind == JsonValueKind.Object && payload.TryGetProperty("filePath", out var fEl)
                        ? fEl.GetString()
                        : null;
                    result = new { ok = _screenshots.OpenFolder(fp) };
                    break;
                }

                case "stats:overview":
                {
                    var catalog = _scanner.LastCatalog.Count > 0
                        ? _scanner.LastCatalog
                        : await Task.Run(() => _scanner.ScanAll(_accounts, _emulators));
                    var ov = _playtime.BuildOverview(catalog, _prefs, _saveBackups, _emulators);
                    result = new { ok = true, stats = ov };
                    break;
                }

                case "steam:export-shortcut":
                {
                    var gameId = payload.TryGetProperty("id", out var gEl) ? gEl.GetString() ?? "" : "";
                    var game = _scanner.LastCatalog.FirstOrDefault(x => x.Id == gameId);
                    if (game == null)
                    {
                        result = new { ok = false, message = "Jogo não encontrado na biblioteca." };
                    }
                    else
                    {
                        var (ok, msg, appId) = await _steamShortcuts.ExportGameToSteamAsync(game, _emulators);
                        result = new { ok, message = msg, shortcutAppId = appId };
                    }
                    break;
                }

                // ── Multimídia / IPTV (Xtream Codes & M3U8) ──
                case "iptv:overview":
                {
                    result = new { ok = true, overview = _iptv.GetOverviewPayload(), streamProxyBase = IptvStreamProxy.EnsureStarted() };
                    break;
                }

                case "iptv:open-external":
                {
                    var url = payload.TryGetProperty("url", out var u) ? u.GetString() ?? "" : "";
                    if (string.IsNullOrWhiteSpace(url)) { result = new { ok = false }; break; }
                    try
                    {
                        var vlcPaths = new[]
                        {
                            Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.ProgramFiles), "VideoLAN", "VLC", "vlc.exe"),
                            Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.ProgramFilesX86), "VideoLAN", "VLC", "vlc.exe"),
                            Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData), "Programs", "mpv", "mpv.exe")
                        };
                        var playerExe = vlcPaths.FirstOrDefault(File.Exists);
                        if (!string.IsNullOrWhiteSpace(playerExe))
                        {
                            Process.Start(new ProcessStartInfo { FileName = playerExe, Arguments = $"\"{url}\"", UseShellExecute = false });
                            result = new { ok = true, player = Path.GetFileNameWithoutExtension(playerExe) };
                        }
                        else
                        {
                            Process.Start(new ProcessStartInfo { FileName = url, UseShellExecute = true });
                            result = new { ok = true, player = "Sistema" };
                        }
                    }
                    catch (Exception ex)
                    {
                        result = new { ok = false, error = ex.Message };
                    }
                    break;
                }

                case "iptv:add-source":
                {
                    var name = payload.TryGetProperty("name", out var n) ? n.GetString() ?? "" : "";
                    var type = payload.TryGetProperty("type", out var t) ? t.GetString() ?? "xtream" : "xtream";
                    var server = payload.TryGetProperty("serverUrl", out var s) ? s.GetString() ?? "" : "";
                    var user = payload.TryGetProperty("username", out var u) ? u.GetString() ?? "" : "";
                    var pass = payload.TryGetProperty("password", out var pw) ? pw.GetString() ?? "" : "";
                    var (ok, msg, src) = await _iptv.AddAndLoadSourceAsync(name, type, server, user, pass);
                    result = new { ok, message = msg, source = src, overview = _iptv.GetOverviewPayload() };
                    break;
                }

                case "iptv:pick-m3u":
                {
                    using var dlg = new OpenFileDialog
                    {
                        Title = "Selecionar lista M3U / M3U8 local",
                        Filter = "Listas IPTV (*.m3u;*.m3u8)|*.m3u;*.m3u8|Todos os arquivos (*.*)|*.*",
                        RestoreDirectory = true
                    };
                    if (dlg.ShowDialog(this) != DialogResult.OK)
                    {
                        result = new { ok = false, cancelled = true };
                        break;
                    }
                    result = new { ok = true, path = dlg.FileName, name = Path.GetFileNameWithoutExtension(dlg.FileName) };
                    break;
                }

                case "iptv:load":
                {
                    var sid = payload.TryGetProperty("sourceId", out var si) ? si.GetString() : null;
                    var (ok, msg) = await _iptv.LoadActiveSourceAsync(sid);
                    result = new { ok, message = msg, overview = _iptv.GetOverviewPayload() };
                    break;
                }

                case "iptv:remove-source":
                {
                    var sid = payload.TryGetProperty("id", out var si) ? si.GetString() ?? "" : "";
                    bool ok = _iptv.RemoveSource(sid);
                    result = new { ok, overview = _iptv.GetOverviewPayload() };
                    break;
                }

                case "iptv:query":
                {
                    var kind = payload.TryGetProperty("kind", out var k) ? k.GetString() ?? "live" : "live";
                    var cat = payload.TryGetProperty("category", out var c) ? c.GetString() : null;
                    var search = payload.TryGetProperty("search", out var s) ? s.GetString() : null;
                    int limit = payload.TryGetProperty("limit", out var l) && l.TryGetInt32(out var lv) ? lv : 90;
                    result = _iptv.QueryItems(kind, cat, search, limit);
                    break;
                }

                case "iptv:series-info":
                {
                    var streamId = payload.TryGetProperty("streamId", out var si) ? si.GetString() ?? "" : "";
                    var (ok, eps, plot, backdrop, err) = await _iptv.GetSeriesEpisodesAsync(streamId);
                    result = new { ok, episodes = eps, plot, backdrop, error = err };
                    break;
                }

                case "iptv:toggle-mylist":
                {
                    var itemId = payload.TryGetProperty("id", out var iid) ? iid.GetString() ?? "" : "";
                    bool added = _iptv.ToggleMyList(itemId);
                    result = new { ok = true, added, overview = _iptv.GetOverviewPayload() };
                    break;
                }

                case "iptv:save-progress":
                {
                    var prog = new IptvWatchProgress
                    {
                        ItemId = payload.TryGetProperty("itemId", out var ii) ? ii.GetString() ?? "" : "",
                        Title = payload.TryGetProperty("title", out var tt) ? tt.GetString() ?? "" : "",
                        SubTitle = payload.TryGetProperty("subTitle", out var st) ? st.GetString() ?? "" : "",
                        Kind = payload.TryGetProperty("kind", out var kk) ? kk.GetString() ?? "movie" : "movie",
                        PosterUrl = payload.TryGetProperty("posterUrl", out var pu) ? pu.GetString() : null,
                        StreamUrl = payload.TryGetProperty("streamUrl", out var su) ? su.GetString() ?? "" : "",
                        PositionSec = payload.TryGetProperty("positionSec", out var ps) && ps.TryGetDouble(out var psv) ? psv : 0,
                        DurationSec = payload.TryGetProperty("durationSec", out var ds) && ds.TryGetDouble(out var dsv) ? dsv : 0
                    };
                    _iptv.SaveWatchProgress(prog);
                    result = new { ok = true, overview = _iptv.GetOverviewPayload() };
                    break;
                }

                case "media:youtube-tv":
                {
                    OpenYouTubeTvNonModal();
                    result = new { ok = true };
                    break;
                }

                case "perf:suspend":
                {
                    await EnterPerformanceModeAsync("Manual");
                    result = new { ok = true, suspended = _perfSuspended };
                    break;
                }

                // ── Modo Jogo (100% Reversível) ──
                case "gamemode:status":
                {
                    result = new { ok = true, gameMode = _gameMode.GetStatusPayload() };
                    break;
                }

                case "gamemode:enable":
                {
                    var runningPid = _scanner.GetRunningGame().Pid;
                    var (ok, msg, st) = await Task.Run(() => _gameMode.Enable(runningPid));
                    if (ok && _prefs.NativeToastsEnabled)
                        _toastOverlay.Enqueue("🚀 MODO JOGO + LIVE ATIVADO", "Energia máxima + processos otimizados (restaura ao sair)", "🚀", Color.FromArgb(74, 222, 128));
                    result = new { ok, message = msg, gameMode = st };
                    break;
                }

                case "gamemode:disable":
                {
                    var (ok, msg, st) = await Task.Run(() => _gameMode.Disable());
                    if (ok && _prefs.NativeToastsEnabled)
                        _toastOverlay.Enqueue("↩ MODO NORMAL RESTAURADO", "Plano de energia, apps e serviços reativados", "✅", Color.FromArgb(56, 189, 248));
                    result = new { ok, message = msg, gameMode = st };
                    break;
                }

                case "gamemode:elevate":
                {
                    bool launched = _gameMode.TryRelaunchAsAdmin();
                    if (launched)
                    {
                        BeginInvoke(() => Close());
                    }
                    result = new { ok = launched, message = launched ? "Reiniciando como Administrador..." : "Elevação cancelada pelo usuário." };
                    break;
                }

                case "game:install":
                {
                    var gameId = payload.TryGetProperty("id", out var g) ? g.GetString() ?? "" : "";
                    var (ok, msg) = _scanner.InstallGame(gameId);
                    result = new { ok, message = msg };
                    break;
                }

                case "store:login":
                {
                    var store = payload.TryGetProperty("store", out var st) ? st.GetString() ?? "steam" : "steam";
                    var (synced, syncMsg) = await OpenStoreLoginNonModalAsync(store);
                    var games = await Task.Run(() => _scanner.ScanAll(_accounts, _emulators));
                    result = new
                    {
                        ok = synced,
                        store,
                        message = string.IsNullOrWhiteSpace(syncMsg)
                            ? "Janela de login fechada."
                            : syncMsg,
                        accounts = _accounts.GetAccountsSnapshot(),
                        storage = BuildStorageStats(games),
                        games
                    };
                    break;
                }

                case "store:sync":
                {
                    var store = payload.TryGetProperty("store", out var st) ? st.GetString() ?? "" : "";
                    bool ok = false;
                    string msg = "Use Fazer Login para sincronizar esta loja.";
                    if (store.Equals("steam", StringComparison.OrdinalIgnoreCase))
                    {
                        var r = await _accounts.SyncSteamOwnedAsync();
                        ok = r.Ok; msg = r.Message;
                    }
                    else if (store.Equals("epic", StringComparison.OrdinalIgnoreCase))
                    {
                        var r = _accounts.SyncEpicLocalCatalog();
                        ok = r.Ok; msg = r.Message;
                    }
                    else if (store.Equals("xbox", StringComparison.OrdinalIgnoreCase))
                    {
                        var r = await _accounts.SyncXboxCatalogAsync();
                        ok = r.Ok; msg = r.Message;
                    }
                    else if (store.Equals("gog", StringComparison.OrdinalIgnoreCase))
                    {
                        var r = _accounts.SyncGogLocalCatalog();
                        ok = r.Ok; msg = r.Message;
                    }
                    var games = await Task.Run(() => _scanner.ScanAll(_accounts, _emulators));
                    result = new { ok, message = msg, accounts = _accounts.GetAccountsSnapshot(), games };
                    break;
                }

                case "store:disconnect":
                {
                    var store = payload.TryGetProperty("store", out var st) ? st.GetString() ?? "" : "";
                    _accounts.Disconnect(store);
                    var games = await Task.Run(() => _scanner.ScanAll(_accounts, _emulators));
                    result = new { ok = true, message = $"Conta {store.ToUpperInvariant()} desconectada.", accounts = _accounts.GetAccountsSnapshot(), games };
                    break;
                }

                case "game:open-folder":
                {
                    var gameId = payload.TryGetProperty("id", out var g) ? g.GetString() ?? "" : "";
                    result = new { ok = _scanner.OpenFolder(gameId) };
                    break;
                }

                case "game:close-running":
                {
                    bool force = payload.ValueKind == JsonValueKind.Object &&
                                 payload.TryGetProperty("force", out var fEl) && fEl.GetBoolean();
                    var (ok, msg) = await Task.Run(() => _scanner.CloseRunningGame(force));
                    var runningAfter = _scanner.GetRunningGame();
                    _lastRunningJson = JsonSerializer.Serialize(runningAfter, JsonOpts);
                    SendEvent("game:running", runningAfter);
                    if (ok)
                    {
                        ResumeFromPerformanceMode();
                        if (_prefs.NativeToastsEnabled)
                            _toastOverlay.Enqueue("⏹ JOGO ENCERRADO", msg, "⏹", Color.FromArgb(248, 113, 113));
                    }
                    result = new { ok, message = msg, running = runningAfter };
                    break;
                }

                case "game:focus-running":
                {
                    bool ok = _scanner.FocusRunningGame();
                    result = new { ok };
                    break;
                }

                case "game:add-custom":
                {
                    using var dlg = new OpenFileDialog
                    {
                        Title = "Selecionar executável do jogo (.exe)",
                        Filter = "Executáveis (*.exe;*.lnk;*.bat)|*.exe;*.lnk;*.bat|Todos os arquivos (*.*)|*.*",
                        RestoreDirectory = true
                    };
                    if (dlg.ShowDialog(this) == DialogResult.OK)
                    {
                        var exe = dlg.FileName;
                        var name = Path.GetFileNameWithoutExtension(exe);
                        var customList = _store.LoadCustomGames();
                        var entry = new CustomGameEntry
                        {
                            Id = $"custom:{Guid.NewGuid():N}",
                            Name = name,
                            ExePath = exe,
                            InstallDir = Path.GetDirectoryName(exe) ?? "",
                            AddedAt = DateTimeOffset.UtcNow.ToUnixTimeMilliseconds()
                        };
                        customList.Add(entry);
                        _store.SaveCustomGames(customList);
                        var games = await Task.Run(() => _scanner.ScanAll(_accounts, _emulators));
                        result = new { ok = true, added = entry, games };
                    }
                    else
                    {
                        result = new { ok = false, cancelled = true };
                    }
                    break;
                }

                case "game:rename":
                {
                    var gameId = payload.TryGetProperty("id", out var g) ? g.GetString() ?? "" : "";
                    var newName = payload.TryGetProperty("name", out var n) ? (n.GetString() ?? "").Trim() : "";
                    if (string.IsNullOrWhiteSpace(gameId))
                    {
                        result = new { ok = false, message = "Jogo inválido." };
                        break;
                    }

                    // Update custom-games.json directly when present (manual games, PC deep-scanned games, recomps)
                    var customList = _store.LoadCustomGames();
                    var customEntry = customList.FirstOrDefault(c => c.Id.Equals(gameId, StringComparison.OrdinalIgnoreCase));
                    if (customEntry != null && !string.IsNullOrWhiteSpace(newName))
                    {
                        customEntry.Name = newName;
                        _store.SaveCustomGames(customList);
                    }

                    // Also persist in game-title-overrides.json (covers emulator ROMs & any other non-store entries)
                    var titleMap = _store.LoadTitleOverrides();
                    if (string.IsNullOrWhiteSpace(newName))
                        titleMap.Remove(gameId);
                    else
                        titleMap[gameId] = newName;
                    _store.SaveTitleOverrides(titleMap);

                    var games = await Task.Run(() => _scanner.ScanAll(_accounts, _emulators));
                    result = new { ok = true, id = gameId, name = newName, games };
                    break;
                }

                case "game:remove-custom":
                {
                    var gameId = payload.TryGetProperty("id", out var g) ? g.GetString() ?? "" : "";
                    var customList = _store.LoadCustomGames();
                    int removed = customList.RemoveAll(c => c.Id == gameId);
                    if (removed > 0) _store.SaveCustomGames(customList);
                    var titleMap = _store.LoadTitleOverrides();
                    if (titleMap.Remove(gameId)) _store.SaveTitleOverrides(titleMap);
                    var games = await Task.Run(() => _scanner.ScanAll(_accounts, _emulators));
                    result = new { ok = removed > 0, games };
                    break;
                }

                case "prefs:save":
                {
                    var incoming = JsonSerializer.Deserialize<LumePrefs>(payload.GetRawText(), JsonOpts);
                    if (incoming != null)
                    {
                        _prefs = incoming;
                        _store.SavePrefs(_prefs);
                        if (_prefs.Fullscreen != _isFullscreen)
                            ApplyFullscreen(_prefs.Fullscreen, persist: false);
                    }
                    result = new { ok = true, prefs = _prefs };
                    break;
                }

                // ── Remote Play (Apollo / Sunshine + Parsec Official) ──
                case "remote:status":
                {
                    var st = await Task.Run(() => _remotePlay.GetStatus());
                    result = new { ok = true, status = st };
                    break;
                }

                case "remote:diagnose":
                {
                    var diag = await _remotePlay.RunDiagnosticsAsync();
                    var st = _remotePlay.GetStatus();
                    result = new { ok = true, diag, status = st };
                    break;
                }

                case "remote:install":
                {
                    var appId = payload.TryGetProperty("appId", out var a) ? a.GetString() ?? "" : "";
                    var (ok, msg) = await _remotePlay.InstallAppAsync(appId);
                    var st = _remotePlay.GetStatus();
                    result = new { ok, message = msg, status = st };
                    break;
                }

                case "remote:auto-config":
                {
                    var hostId = payload.TryGetProperty("hostId", out var h) ? h.GetString() : null;
                    var (ok, msg) = await _remotePlay.AutoConfigureHostAsync(hostId);
                    var st = _remotePlay.GetStatus();
                    result = new { ok, message = msg, status = st };
                    break;
                }

                case "remote:start-host":
                {
                    var hostId = payload.TryGetProperty("hostId", out var h) ? h.GetString() : null;
                    var (ok, msg) = await _remotePlay.StartHostAsync(hostId);
                    var st = _remotePlay.GetStatus();
                    result = new { ok, message = msg, status = st };
                    break;
                }

                case "remote:stop-host":
                {
                    var hostId = payload.TryGetProperty("hostId", out var h) ? h.GetString() : null;
                    var (ok, msg) = await _remotePlay.StopHostAsync(hostId);
                    var st = _remotePlay.GetStatus();
                    result = new { ok, message = msg, status = st };
                    break;
                }

                case "remote:open-pin":
                {
                    var pinUrl = payload.TryGetProperty("url", out var u) && !string.IsNullOrWhiteSpace(u.GetString())
                        ? u.GetString()!
                        : "https://localhost:47990/pin";
                    try
                    {
                        Process.Start(new ProcessStartInfo { FileName = pinUrl, UseShellExecute = true });
                        result = new { ok = true, url = pinUrl };
                    }
                    catch (Exception ex)
                    {
                        result = new { ok = false, message = ex.Message };
                    }
                    break;
                }

                case "remote:launch-parsec":
                {
                    var (ok, msg) = _remotePlay.LaunchParsec();
                    var st = _remotePlay.GetStatus();
                    result = new { ok, message = msg, status = st };
                    break;
                }

                // ── Live Broadcast (Mode 1: FFmpeg GPU Console Engine + Mode 2: OBS Studio WebSocket v5) ──
                case "broadcast:overview":
                {
                    var devices = await _broadcast.ListAudioDevicesAsync();
                    var ov = _broadcast.GetOverview(devices);
                    var diag = _remotePlay.BuildQuickDiag();
                    result = new { ok = true, overview = ov, diag };
                    break;
                }

                case "broadcast:save-config":
                {
                    var cfg = JsonSerializer.Deserialize<BroadcastConfigDto>(payload.GetRawText(), JsonOpts);
                    var saved = _broadcast.SaveConfig(cfg ?? new BroadcastConfigDto());
                    var rec = _broadcast.BuildBestRecommendation(saved.Platform);
                    result = new { ok = true, config = saved, recommendation = rec };
                    break;
                }

                case "broadcast:auto-optimize":
                {
                    var cfg = await _broadcast.AutoOptimizeConfigAsync();
                    var diag = _remotePlay.BuildQuickDiag();
                    var rec = _broadcast.BuildBestRecommendation(cfg.Platform, diag);
                    result = new { ok = true, config = cfg, diag, recommendation = rec };
                    break;
                }

                case "broadcast:connect-account":
                case "broadcast:open-studio":
                {
                    var plat = payload.ValueKind == JsonValueKind.Object && payload.TryGetProperty("platform", out var pEl)
                        ? (pEl.GetString() ?? "youtube")
                        : "youtube";
                    bool studioOnly = cmd == "broadcast:open-studio";
                    bool autoApply = studioOnly && _broadcast.Config.AutoUpdateLiveMetadata;
                    await OpenOrFocusStudioFormAsync(plat, studioOnly, autoApply);
                    result = new { ok = true, message = $"Painel oficial aberto para {plat}." };
                    break;
                }

                case "broadcast:preview-metadata":
                {
                    if (payload.ValueKind == JsonValueKind.Object && payload.TryGetProperty("config", out var cEl))
                    {
                        var incoming = JsonSerializer.Deserialize<BroadcastConfigDto>(cEl.GetRawText(), JsonOpts);
                        if (incoming != null) _broadcast.SaveConfig(incoming);
                    }
                    var running = _scanner.GetRunningGame();
                    string? previewGame = running.Running ? running.Name : null;
                    if (string.IsNullOrWhiteSpace(previewGame) && payload.ValueKind == JsonValueKind.Object && payload.TryGetProperty("gameName", out var gnEl))
                        previewGame = gnEl.GetString();
                    var meta = _broadcast.BuildLiveMetadata(previewGame, _sysInfo.LoadCachedOrQuick());
                    result = new { ok = true, metadata = meta };
                    break;
                }

                case "broadcast:apply-metadata":
                {
                    if (payload.ValueKind == JsonValueKind.Object && payload.TryGetProperty("config", out var cEl))
                    {
                        var incoming = JsonSerializer.Deserialize<BroadcastConfigDto>(cEl.GetRawText(), JsonOpts);
                        if (incoming != null) _broadcast.SaveConfig(incoming);
                    }
                    var running = _scanner.GetRunningGame();
                    var meta = await SyncLiveMetadataToPlatformsAsync(running.Running ? running.Name : null, openIfClosed: true);
                    result = new { ok = true, message = $"Automação enviada para o painel com \"{meta.Title}\"!", metadata = meta };
                    break;
                }

                case "broadcast:test-rtmp":
                {
                    BroadcastConfigDto? cfg = null;
                    if (payload.ValueKind == JsonValueKind.Object && payload.TryGetProperty("config", out var cEl))
                        cfg = JsonSerializer.Deserialize<BroadcastConfigDto>(cEl.GetRawText(), JsonOpts);
                    var (ok, msg) = await _broadcast.TestRtmpConnectionAsync(cfg);
                    result = new { ok, message = msg };
                    break;
                }

                case "broadcast:install-ffmpeg":
                {
                    var (ok, msg) = await _broadcast.InstallFfmpegAsync();
                    var devices = ok ? await _broadcast.ListAudioDevicesAsync() : new List<string>();
                    result = new { ok, message = msg, overview = _broadcast.GetOverview(devices) };
                    break;
                }

                case "broadcast:list-audio":
                {
                    var devices = await _broadcast.ListAudioDevicesAsync();
                    result = new { ok = true, devices };
                    break;
                }

                case "broadcast:start":
                {
                    BroadcastConfigDto? cfg = null;
                    if (payload.ValueKind == JsonValueKind.Object && payload.TryGetProperty("config", out var cEl))
                        cfg = JsonSerializer.Deserialize<BroadcastConfigDto>(cEl.GetRawText(), JsonOpts);
                    var (ok, msg) = await _broadcast.StartConsoleStreamAsync(cfg);
                    if (ok && _broadcast.Config.AutoUpdateLiveMetadata)
                    {
                        var running = _scanner.GetRunningGame();
                        _lastLiveGameSynced = running.Running ? running.Name : null;
                        _ = SyncLiveMetadataToPlatformsAsync(_lastLiveGameSynced, openIfClosed: true);
                    }
                    result = new { ok, message = msg, overview = _broadcast.GetOverview() };
                    break;
                }

                case "broadcast:stop":
                {
                    var (ok, msg) = await _broadcast.StopConsoleStreamAsync();
                    result = new { ok, message = msg, overview = _broadcast.GetOverview() };
                    break;
                }

                case "broadcast:obs-install":
                {
                    var (ok, msg) = await _broadcast.InstallObsAsync();
                    result = new { ok, message = msg, overview = _broadcast.GetOverview() };
                    break;
                }

                case "broadcast:obs-autoconfig":
                {
                    var (ok, msg) = await _broadcast.AutoConfigureObsAsync();
                    result = new { ok, message = msg, overview = _broadcast.GetOverview() };
                    break;
                }

                case "broadcast:obs-launch":
                {
                    bool min = payload.TryGetProperty("minimized", out var m) && m.GetBoolean();
                    var (ok, msg) = _broadcast.LaunchObs(min);
                    result = new { ok, message = msg, overview = _broadcast.GetOverview() };
                    break;
                }

                case "broadcast:obs-connect":
                {
                    var host = payload.TryGetProperty("host", out var h) ? h.GetString() : null;
                    int? port = payload.TryGetProperty("port", out var p) && p.TryGetInt32(out var pv) ? pv : null;
                    var pwd = payload.TryGetProperty("password", out var pw) ? pw.GetString() : null;
                    var (ok, msg, obsState) = await _broadcast.ConnectObsAsync(host, port, pwd);
                    result = new { ok, message = msg, obs = obsState };
                    break;
                }

                case "broadcast:obs-disconnect":
                {
                    await _broadcast.DisconnectObsAsync();
                    result = new { ok = true, overview = _broadcast.GetOverview() };
                    break;
                }

                case "broadcast:obs-action":
                {
                    var act = payload.TryGetProperty("action", out var a) ? a.GetString() ?? "" : "";
                    var tgt = payload.TryGetProperty("target", out var t) ? t.GetString() : null;
                    var (ok, msg, obsState) = await _broadcast.ObsActionAsync(act, tgt);
                    result = new { ok, message = msg, obs = obsState };
                    break;
                }

                // ── Local Maximum-Quality Recording & HandBrake Compression ──
                case "broadcast:pick-rec-folder":
                {
                    using var fbd = new FolderBrowserDialog
                    {
                        Description = "Escolha a pasta para salvar as gravações do LumeStation",
                        SelectedPath = _broadcast.GetEffectiveRecordingDir(),
                        UseDescriptionForTitle = true
                    };
                    if (fbd.ShowDialog(this) == DialogResult.OK && !string.IsNullOrWhiteSpace(fbd.SelectedPath))
                    {
                        var cur = _broadcast.GetOverview().Config;
                        cur.RecordingDir = fbd.SelectedPath;
                        _broadcast.SaveConfig(cur);
                        var devs = await _broadcast.ListAudioDevicesAsync();
                        result = new { ok = true, folder = fbd.SelectedPath, overview = _broadcast.GetOverview(devs) };
                    }
                    else
                    {
                        result = new { ok = false, cancelled = true };
                    }
                    break;
                }

                case "broadcast:open-rec-folder":
                {
                    var dir = _broadcast.GetEffectiveRecordingDir();
                    Directory.CreateDirectory(dir);
                    Process.Start(new ProcessStartInfo { FileName = dir, UseShellExecute = true });
                    result = new { ok = true, folder = dir };
                    break;
                }

                case "broadcast:rec-start":
                {
                    BroadcastConfigDto? cfg = null;
                    if (payload.ValueKind == JsonValueKind.Object && payload.TryGetProperty("config", out var cEl))
                        cfg = JsonSerializer.Deserialize<BroadcastConfigDto>(cEl.GetRawText(), JsonOpts);
                    var (ok, msg, file) = await _broadcast.StartLocalRecordingAsync(cfg);
                    var devs = await _broadcast.ListAudioDevicesAsync();
                    result = new { ok, message = msg, filePath = file, overview = _broadcast.GetOverview(devs) };
                    break;
                }

                case "broadcast:rec-stop":
                {
                    var (ok, msg, saved) = await _broadcast.StopLocalRecordingAsync();
                    var devs = await _broadcast.ListAudioDevicesAsync();
                    result = new { ok, message = msg, savedFile = saved, overview = _broadcast.GetOverview(devs) };
                    break;
                }

                case "broadcast:rec-list":
                {
                    result = new { ok = true, recordings = _broadcast.ListRecordings() };
                    break;
                }

                case "broadcast:hb-install":
                {
                    var (ok, msg) = await _broadcast.InstallHandBrakeAsync();
                    var devs = await _broadcast.ListAudioDevicesAsync();
                    result = new { ok, message = msg, overview = _broadcast.GetOverview(devs) };
                    break;
                }

                case "broadcast:hb-pick-video":
                {
                    using var ofd = new OpenFileDialog
                    {
                        Title = "Selecionar vídeo para comprimir com HandBrake",
                        InitialDirectory = Directory.Exists(_broadcast.GetEffectiveRecordingDir()) ? _broadcast.GetEffectiveRecordingDir() : Environment.GetFolderPath(Environment.SpecialFolder.MyVideos),
                        Filter = "Vídeos (*.mp4;*.mkv;*.mov;*.avi;*.webm)|*.mp4;*.mkv;*.mov;*.avi;*.webm|Todos (*.*)|*.*"
                    };
                    if (ofd.ShowDialog(this) == DialogResult.OK && !string.IsNullOrWhiteSpace(ofd.FileName))
                        result = new { ok = true, path = ofd.FileName };
                    else
                        result = new { ok = false, cancelled = true };
                    break;
                }

                case "broadcast:hb-convert":
                {
                    var inputPath = payload.TryGetProperty("path", out var pEl) ? pEl.GetString() ?? "" : "";
                    var preset = payload.TryGetProperty("preset", out var prEl) ? prEl.GetString() : null;
                    int? rf = payload.TryGetProperty("rf", out var rfEl) && rfEl.TryGetInt32(out var rfv) ? rfv : null;
                    var (ok, msg, hbRes) = await _broadcast.ConvertVideoWithHandBrakeAsync(inputPath, preset, rf);
                    var devs = await _broadcast.ListAudioDevicesAsync();
                    result = new { ok, message = msg, result = hbRes, overview = _broadcast.GetOverview(devs) };
                    break;
                }

                case "broadcast:hb-cancel":
                {
                    _broadcast.CancelHandBrake();
                    result = new { ok = true, message = "Compressão HandBrake cancelada." };
                    break;
                }

                // ── Game Synopsis (Steam Store BR + AI / Wikipedia for Recomps & Emulators) ──
                case "game:synopsis":
                {
                    var gameId = payload.TryGetProperty("id", out var g) ? g.GetString() ?? "" : "";
                    var item = _scanner.LastCatalog.FirstOrDefault(x => x.Id.Equals(gameId, StringComparison.OrdinalIgnoreCase));
                    if (item == null)
                    {
                        result = new { ok = false, message = "Jogo não encontrado." };
                        break;
                    }
                    var syn = await _synopsis.GetSynopsisAsync(item);
                    result = new { ok = true, synopsis = syn };
                    break;
                }

                case "library:featured":
                {
                    var excl = payload.TryGetProperty("excludeId", out var exEl) ? exEl.GetString() : null;
                    var feat = await _synopsis.PickRandomHighReputationGameAsync(_scanner.LastCatalog, excl);
                    result = new { ok = feat != null, featured = feat };
                    break;
                }

                // ── Virtual Display & Multi-Screen Auto-Duplicate / PC Monitor Power Off ──
                case "display:status":
                {
                    result = new { ok = true, status = _virtualDisplay.GetStatus() };
                    break;
                }

                case "display:topology":
                {
                    var mode = payload.TryGetProperty("mode", out var m) ? m.GetString() ?? "clone" : "clone";
                    var (ok, msg, st) = await _virtualDisplay.SetTopologyAsync(mode);
                    result = new { ok, message = msg, status = st };
                    break;
                }

                case "display:monitor-off":
                {
                    var (ok, msg, st) = await _virtualDisplay.TurnOffPcMonitorAsync();
                    result = new { ok, message = msg, status = st };
                    break;
                }

                case "display:monitor-restore":
                {
                    var (ok, msg, st) = await _virtualDisplay.RestorePcMonitorAsync();
                    result = new { ok, message = msg, status = st };
                    break;
                }

                case "display:install-vdd":
                {
                    var (ok, msg, st) = await _virtualDisplay.InstallVirtualDisplayDriverAsync();
                    result = new { ok, message = msg, status = st };
                    break;
                }

                // ── Handheld Optimization (Legion Go, ROG Ally, Steam Deck, MSI Claw, Ayaneo, GPD) ──
                case "handheld:status":
                {
                    result = new { ok = true, status = _handheld.GetStatus() };
                    break;
                }

                case "handheld:toggle":
                {
                    bool next = payload.TryGetProperty("enabled", out var en)
                        ? en.GetBoolean()
                        : !_handheld.GetStatus().Enabled;
                    _prefs.HandheldMode = next;
                    _store.SavePrefs(_prefs);
                    _handheld.ApplyPreference(_prefs.HandheldMode, _prefs.HandheldPowerProfile);
                    result = new { ok = true, status = _handheld.GetStatus(), prefs = _prefs };
                    break;
                }

                case "handheld:power":
                {
                    var prof = payload.TryGetProperty("profile", out var p) ? p.GetString() ?? "balanced" : "balanced";
                    var (ok, msg, st) = await _handheld.SetPowerProfileAsync(prof);
                    if (ok)
                    {
                        _prefs.HandheldPowerProfile = prof;
                        _store.SavePrefs(_prefs);
                    }
                    result = new { ok, message = msg, status = st, prefs = _prefs };
                    break;
                }

                // ── In-App Auto-Updater (GitHub Releases: Portable .zip OR Windows Setup.exe) ──
                case "update:check":
                {
                    var upd = await _updater.CheckForUpdatesAsync();
                    result = new { ok = true, update = upd };
                    break;
                }

                case "update:apply":
                {
                    var (ok, msg, shouldExit) = await _updater.DownloadAndApplyUpdateAsync();
                    result = new { ok, message = msg, restarting = shouldExit };
                    if (ok && shouldExit)
                    {
                        _ = Task.Run(async () =>
                        {
                            await Task.Delay(550);
                            if (!IsDisposed && IsHandleCreated) BeginInvoke(Close);
                        });
                    }
                    break;
                }

                case "update:rollback":
                {
                    var (ok, msg, shouldExit) = _updater.TriggerManualRollback();
                    result = new { ok, message = msg, restarting = shouldExit };
                    if (ok && shouldExit)
                    {
                        _ = Task.Run(async () =>
                        {
                            await Task.Delay(550);
                            if (!IsDisposed && IsHandleCreated) BeginInvoke(Close);
                        });
                    }
                    break;
                }

                // ── Crash Doctor Diagnostics (#18) ──
                case "doctor:run":
                {
                    var catalog = _scanner.LastCatalog.Count > 0
                        ? _scanner.LastCatalog
                        : await Task.Run(() => _scanner.ScanAll(_accounts, _emulators));
                    var report = await Task.Run(() => _crashDoctor.RunDiagnostics(_emulators, _emuInstaller, catalog, _updater));
                    result = new { ok = true, report };
                    break;
                }

                // ── Versioned Save Backups & 1-Click Restore (#14) ──
                case "saves:get":
                {
                    var gid = payload.TryGetProperty("id", out var gEl) ? gEl.GetString() ?? "" : "";
                    var game = _scanner.LastCatalog.FirstOrDefault(x => x.Id == gid);
                    if (game == null) { result = new { ok = false, message = "Jogo não encontrado." }; break; }
                    result = new { ok = true, state = _saveBackups.GetGameSaveState(game, _emulators), totalCount = _saveBackups.TotalBackupCount };
                    break;
                }

                case "saves:backup":
                {
                    var gid = payload.TryGetProperty("id", out var gEl) ? gEl.GetString() ?? "" : "";
                    var game = _scanner.LastCatalog.FirstOrDefault(x => x.Id == gid);
                    if (game == null) { result = new { ok = false, message = "Jogo não encontrado." }; break; }
                    var (ok, msg, entry) = await Task.Run(() => _saveBackups.CreateBackup(game, _emulators, trigger: "manual", skipIfUnchanged: false));
                    result = new { ok, message = msg, entry, state = _saveBackups.GetGameSaveState(game, _emulators), totalCount = _saveBackups.TotalBackupCount };
                    break;
                }

                case "saves:restore":
                {
                    var gid = payload.TryGetProperty("id", out var gEl) ? gEl.GetString() ?? "" : "";
                    var bid = payload.TryGetProperty("backupId", out var bEl) ? bEl.GetString() ?? "" : "";
                    var game = _scanner.LastCatalog.FirstOrDefault(x => x.Id == gid);
                    if (game == null) { result = new { ok = false, message = "Jogo não encontrado." }; break; }
                    var (ok, msg) = await Task.Run(() => _saveBackups.RestoreBackup(bid, game, _emulators));
                    result = new { ok, message = msg, state = _saveBackups.GetGameSaveState(game, _emulators), totalCount = _saveBackups.TotalBackupCount };
                    break;
                }

                case "saves:delete":
                {
                    var gid = payload.TryGetProperty("id", out var gEl) ? gEl.GetString() ?? "" : "";
                    var bid = payload.TryGetProperty("backupId", out var bEl) ? bEl.GetString() ?? "" : "";
                    bool ok = _saveBackups.DeleteBackup(bid);
                    var game = _scanner.LastCatalog.FirstOrDefault(x => x.Id == gid);
                    result = new { ok, state = game != null ? _saveBackups.GetGameSaveState(game, _emulators) : null, totalCount = _saveBackups.TotalBackupCount };
                    break;
                }

                case "saves:pick-dir":
                {
                    var gid = payload.TryGetProperty("id", out var gEl) ? gEl.GetString() ?? "" : "";
                    var game = _scanner.LastCatalog.FirstOrDefault(x => x.Id == gid);
                    if (game == null) { result = new { ok = false, message = "Jogo não encontrado." }; break; }
                    using var fbd = new FolderBrowserDialog
                    {
                        Description = $"Escolha a pasta onde ficam os saves de {game.Name}",
                        UseDescriptionForTitle = true
                    };
                    if (fbd.ShowDialog(this) != DialogResult.OK) { result = new { ok = false, cancelled = true }; break; }
                    _saveBackups.SetCustomSaveDir(gid, fbd.SelectedPath);
                    result = new { ok = true, message = "Pasta de saves configurada!", state = _saveBackups.GetGameSaveState(game, _emulators) };
                    break;
                }

                case "saves:open-root":
                {
                    result = new { ok = _saveBackups.OpenBackupsFolder() };
                    break;
                }

                // ── Optional Cloud Sync: Google Drive API (OAuth2 PKCE) + Cloud Folder + Guest Mode (#16) ──
                case "cloud:status":
                {
                    result = new { ok = true, status = _cloudSync.GetStatus() };
                    break;
                }

                case "cloud:configure":
                {
                    var mode = payload.TryGetProperty("mode", out var mEl) ? mEl.GetString() : null;
                    var folder = payload.TryGetProperty("syncFolderPath", out var fEl) ? fEl.GetString() : null;
                    bool? incSaves = payload.TryGetProperty("includeSaveBackups", out var sEl) ? sEl.GetBoolean() : null;
                    bool? autoExit = payload.TryGetProperty("autoSyncOnExit", out var aEl) ? aEl.GetBoolean() : null;
                    var cid = payload.TryGetProperty("googleClientId", out var cEl) ? cEl.GetString() : null;
                    var csec = payload.TryGetProperty("googleClientSecret", out var csEl) ? csEl.GetString() : null;
                    var st = _cloudSync.Configure(mode, folder, incSaves, autoExit, cid, csec);
                    result = new { ok = true, status = st };
                    break;
                }

                case "cloud:pick-folder":
                {
                    using var fbd = new FolderBrowserDialog
                    {
                        Description = "Escolha sua pasta do Google Drive, OneDrive ou pasta local para sincronização do LumeStation",
                        UseDescriptionForTitle = true
                    };
                    if (fbd.ShowDialog(this) != DialogResult.OK) { result = new { ok = false, cancelled = true }; break; }
                    var st = _cloudSync.Configure(mode: "drive_folder", syncFolderPath: fbd.SelectedPath);
                    result = new { ok = true, message = $"Pasta nuvem configurada: {fbd.SelectedPath}", status = st };
                    break;
                }

                case "cloud:connect-google":
                {
                    var (ok, msg, st) = await _cloudSync.ConnectGoogleDriveOAuthAsync();
                    result = new { ok, message = msg, status = st };
                    break;
                }

                case "cloud:disconnect":
                {
                    var st = _cloudSync.DisconnectToGuest();
                    result = new { ok = true, message = "Modo Convidado ativado.", status = st };
                    break;
                }

                case "cloud:upload":
                {
                    var (ok, msg, st) = await _cloudSync.UploadSyncAsync();
                    result = new { ok, message = msg, status = st };
                    break;
                }

                case "cloud:download":
                {
                    var (ok, msg, st) = await _cloudSync.DownloadSyncAsync();
                    if (ok)
                    {
                        _prefs = _store.LoadPrefs();
                        _playtime.ReloadForActiveProfile();
                    }
                    result = new { ok, message = msg, status = st, prefs = _prefs };
                    break;
                }

                // ── Global Configurable Hotkeys, Console OS & Top Quick Access Bar (QAM) ──
                case "hotkeys:get":
                {
                    result = new { ok = true, hotkeys = _hotkeys.Config };
                    break;
                }

                case "hotkeys:suspend":
                {
                    bool susp = payload.TryGetProperty("suspended", out var sEl) && sEl.GetBoolean();
                    _hotkeys.SetSuspended(susp);
                    result = new { ok = true, suspended = _hotkeys.IsSuspended };
                    break;
                }

                case "hotkeys:save":
                {
                    var incoming = JsonSerializer.Deserialize<GlobalHotkeysConfigDto>(payload.GetRawText(), JsonOpts);
                    var saved = _hotkeys.SaveConfig(incoming ?? new GlobalHotkeysConfigDto());
                    if (_qamOverlay.Visible) RefreshQamSnapshot();
                    result = new { ok = true, hotkeys = saved };
                    break;
                }

                case "hotkeys:reset":
                {
                    var reset = _hotkeys.ResetDefaults();
                    if (_qamOverlay.Visible) RefreshQamSnapshot();
                    result = new { ok = true, hotkeys = reset };
                    break;
                }

                case "console-os:get":
                {
                    result = new { ok = true, consoleOs = _consoleOs.BuildStatus(_prefs) };
                    break;
                }

                case "console-os:save":
                {
                    string startupMsg = "";
                    if (payload.TryGetProperty("enabled", out var enEl))
                        _prefs.ConsoleOsMode = enEl.GetBoolean();
                    if (payload.TryGetProperty("autoGameModeOnBoot", out var agEl))
                        _prefs.AutoGameModeOnBoot = agEl.GetBoolean();
                    if (payload.TryGetProperty("returnToLumeOnGameExit", out var rtEl))
                        _prefs.ReturnToLumeOnGameExit = rtEl.GetBoolean();
                    if (payload.TryGetProperty("shellBootChooser", out var bcEl))
                        _prefs.ShellBootChooser = bcEl.GetBoolean();
                    if (payload.TryGetProperty("shellReplace", out var shEl))
                    {
                        bool wantShell = shEl.GetBoolean();
                        var (shOk, shMsg) = _consoleOs.SetShellReplacement(wantShell);
                        startupMsg = shMsg;
                        if (shOk)
                        {
                            _prefs.ShellReplaceMode = wantShell;
                            if (wantShell)
                            {
                                _prefs.ConsoleOsMode = true;
                                _prefs.StartWithWindows = false;
                            }
                        }
                    }
                    else if (payload.TryGetProperty("startWithWindows", out var swEl))
                    {
                        bool wantStartup = swEl.GetBoolean();
                        var (sOk, sMsg) = _consoleOs.SetStartWithWindows(wantStartup, _prefs.ConsoleOsMode);
                        startupMsg = sMsg;
                        if (sOk) _prefs.StartWithWindows = wantStartup;
                    }
                    else if (_prefs.StartWithWindows && !_prefs.ShellReplaceMode)
                    {
                        // Keep Registry command line flag in sync when toggling ConsoleOsMode
                        _consoleOs.SetStartWithWindows(true, _prefs.ConsoleOsMode);
                    }

                    if (_prefs.ConsoleOsMode)
                    {
                        _prefs.BigPicture = true;
                        ApplyFullscreen(true, persist: false);
                    }
                    _store.SavePrefs(_prefs);
                    result = new { ok = true, message = startupMsg, consoleOs = _consoleOs.BuildStatus(_prefs), prefs = _prefs, fullscreen = _isFullscreen };
                    break;
                }

                case "console-os:desktop":
                {
                    ReturnToWindowsDesktop();
                    result = new { ok = true, consoleOs = _consoleOs.BuildStatus(_prefs) };
                    break;
                }

                case "system:open-settings":
                {
                    var page = payload.TryGetProperty("page", out var pgEl) ? pgEl.GetString() ?? "" : "";
                    var (sOk, sMsg) = ConsoleOsService.OpenWindowsSettings(page);
                    result = new { ok = sOk, message = sMsg };
                    break;
                }

                case "quickresume:status":
                {
                    result = new { ok = true, quickResume = _quickResume.GetStatus() };
                    break;
                }

                case "quickresume:toggle-suspend":
                {
                    var curQr = _quickResume.GetStatus();
                    if (curQr.GameSuspended)
                    {
                        var (rOk, rMsg, st) = _quickResume.ResumeGame();
                        if (rOk) _scanner.FocusRunningGame();
                        SendEvent("quickresume:state", st);
                        result = new { ok = rOk, message = rMsg, quickResume = st };
                    }
                    else
                    {
                        var run = _scanner.GetRunningGame();
                        var (sOk, sMsg, st) = _quickResume.SuspendGame(run.Pid, run.GameId, run.Name, run.Platform);
                        SendEvent("quickresume:state", st);
                        result = new { ok = sOk, message = sMsg, quickResume = st };
                    }
                    break;
                }

                case "quickresume:hibernate":
                {
                    var run = _scanner.GetRunningGame();
                    var (hOk, needEnable, hMsg, st) = _quickResume.TriggerHibernateQuickResume(run, () => _playtime.TickActiveSession());
                    SendEvent("quickresume:state", st);
                    result = new { ok = hOk, needEnableHibernate = needEnable, message = hMsg, quickResume = st };
                    break;
                }

                case "quickresume:confirm-resume":
                {
                    var (uOk, uMsg, uSt) = await CompleteQuickResumeUnpauseAsync();
                    result = new { ok = uOk, message = uMsg, quickResume = uSt };
                    break;
                }

                case "quickresume:refresh-gamepad":
                {
                    _xinput.RefreshAfterWake(resetConnectedState: true);
                    await Task.Delay(320);
                    result = new
                    {
                        ok = true,
                        gamepad = new { connected = _xinput.IsConnected, slot = _xinput.ConnectedSlot, battery = _xinput.BatteryStatus },
                        quickResume = _quickResume.GetStatus()
                    };
                    break;
                }

                case "quickresume:enable-hibernate":
                {
                    var (eOk, eMsg) = QuickResumeService.EnableHibernationElevated();
                    var st = _quickResume.GetStatus();
                    SendEvent("quickresume:state", st);
                    result = new { ok = eOk, message = eMsg, quickResume = st };
                    break;
                }

                case "system:power":
                {
                    var act = payload.TryGetProperty("action", out var actEl) ? (actEl.GetString() ?? "").ToLowerInvariant() : "";
                    if (act == "desktop")
                    {
                        ReturnToWindowsDesktop();
                        result = new { ok = true, message = "Voltando para a Área de Trabalho do Windows...", consoleOs = _consoleOs.BuildStatus(_prefs) };
                    }
                    else if (act == "boot-windows")
                    {
                        // Chosen from Boot Chooser: start Windows Desktop immediately and exit LumeStation cleanly
                        _consoleOs.EnsureExplorerRunningIfNeeded();
                        result = new { ok = true, message = "Iniciando Área de Trabalho do Windows..." };
                        BeginInvoke(() => Close());
                    }
                    else if (act == "quit")
                    {
                        result = new { ok = true, message = "Encerrando LumeStation..." };
                        BeginInvoke(() => Close());
                    }
                    else if (act == "reboot-lume-os")
                    {
                        _skipExplorerRestoreOnExit = true;
                        var (rOk, rMsg) = ConsoleOsService.RebootIntoOneShotConsoleOs();
                        result = new { ok = rOk, message = rMsg };
                    }
                    else if (act is "sleep" or "restart" or "shutdown")
                    {
                        if (act is "restart" or "shutdown") _skipExplorerRestoreOnExit = true;
                        var (pOk, pMsg) = ConsoleOsService.ExecuteSystemPower(act);
                        result = new { ok = pOk, message = pMsg };
                    }
                    else
                    {
                        result = new { ok = false, message = "Ação de energia inválida." };
                    }
                    break;
                }

                case "gamemode:save-config":
                {
                    var incoming = JsonSerializer.Deserialize<GameModeConfigDto>(payload.GetRawText(), JsonOpts);
                    var saved = _gameMode.SaveConfig(incoming ?? new GameModeConfigDto());
                    result = new { ok = true, config = saved, gameMode = _gameMode.GetStatusPayload() };
                    break;
                }

                // ── System Optimizer (RAM Standby List Cleaner + Auto-ISLC + Safe Disk Cache Cleaner) ──
                case "optimizer:status":
                {
                    result = new { ok = true, ram = _optimizer.GetRamSnapshot(), config = _optimizer.Config };
                    break;
                }

                case "optimizer:clean-ram":
                {
                    var runPid = _scanner.GetRunningGame().Pid;
                    var cleanRes = await Task.Run(() => _optimizer.CleanRam(runPid, purgeStandbyList: true));
                    result = new { ok = cleanRes.Ok, result = cleanRes, ram = cleanRes.Snapshot, config = _optimizer.Config };
                    break;
                }

                case "optimizer:save-config":
                {
                    var incoming = JsonSerializer.Deserialize<OptimizerConfigDto>(payload.GetRawText(), JsonOpts);
                    var saved = _optimizer.SaveConfig(incoming ?? new OptimizerConfigDto());
                    result = new { ok = true, config = saved, ram = _optimizer.GetRamSnapshot() };
                    break;
                }

                case "optimizer:scan-cache":
                {
                    var cats = await _optimizer.ScanCacheAsync();
                    result = new { ok = true, categories = cats };
                    break;
                }

                case "optimizer:clean-cache":
                {
                    var ids = new List<string>();
                    if (payload.TryGetProperty("categories", out var arr) && arr.ValueKind == JsonValueKind.Array)
                    {
                        foreach (var el in arr.EnumerateArray())
                        {
                            var s = el.GetString();
                            if (!string.IsNullOrWhiteSpace(s)) ids.Add(s);
                        }
                    }
                    var cleanRes = await _optimizer.CleanCacheAsync(ids);
                    result = new { ok = cleanRes.Ok, result = cleanRes, config = _optimizer.Config };
                    break;
                }

                // ── Virtual Memory (Pagefile / Commit Charge) & Recomp VRAM/FPS Auto-Optimizer ──
                case "vmem:status":
                {
                    result = new { ok = true, virtualMemory = _virtualMemory.GetSnapshot() };
                    break;
                }

                case "vmem:apply-pagefile":
                {
                    var mode = payload.TryGetProperty("mode", out var mEl) ? (mEl.GetString() ?? "recomp_safe") : "recomp_safe";
                    var drive = payload.TryGetProperty("drive", out var dEl) ? (dEl.GetString() ?? "C") : "C";
                    var minMb = payload.TryGetProperty("minMb", out var minEl) && minEl.TryGetInt32(out var mn) ? mn : 16384;
                    var maxMb = payload.TryGetProperty("maxMb", out var maxEl) && maxEl.TryGetInt32(out var mx) ? mx : 32768;
                    var (vOk, vMsg) = await Task.Run(() => _virtualMemory.ApplyPagefileProfileElevated(mode, drive, minMb, maxMb));
                    result = new { ok = vOk, message = vMsg, virtualMemory = _virtualMemory.GetSnapshot() };
                    break;
                }

                case "recomp-opt:scan":
                {
                    var extraPath = payload.TryGetProperty("folder", out var fEl) ? fEl.GetString() : null;
                    var candidates = _scanner.LastCatalog
                        .SelectMany(g => new[] { g.ExePath, g.InstallDir })
                        .Where(p => !string.IsNullOrWhiteSpace(p))
                        .Cast<string>()
                        .ToList();
                    if (!string.IsNullOrWhiteSpace(extraPath)) candidates.Add(extraPath);
                    var gpuName = _sysInfo.LoadCachedOrQuick().Gpu;
                    var targets = await Task.Run(() => _virtualMemory.ScanRecomps(candidates, gpuName));
                    result = new { ok = true, targets };
                    break;
                }

                case "recomp-opt:pick-folder":
                {
                    string? picked = null;
                    using (var fbd = new FolderBrowserDialog
                    {
                        Description = "Selecione a pasta do Recomp (ex.: pasta que contém options.ini e bin\\launch.ps1)",
                        UseDescriptionForTitle = true
                    })
                    {
                        if (fbd.ShowDialog(this) == DialogResult.OK)
                            picked = fbd.SelectedPath;
                    }
                    if (string.IsNullOrWhiteSpace(picked))
                    {
                        result = new { ok = false, canceled = true };
                        break;
                    }
                    var candidates = _scanner.LastCatalog
                        .SelectMany(g => new[] { g.ExePath, g.InstallDir })
                        .Where(p => !string.IsNullOrWhiteSpace(p))
                        .Cast<string>()
                        .ToList();
                    candidates.Add(picked);
                    var gpuName = _sysInfo.LoadCachedOrQuick().Gpu;
                    var targets = await Task.Run(() => _virtualMemory.ScanRecomps(candidates, gpuName));
                    var matched = targets.Any(t => t.RootDir.Equals(picked, StringComparison.OrdinalIgnoreCase));
                    result = new
                    {
                        ok = true,
                        picked,
                        matched,
                        message = matched
                            ? "Pasta de Recomp reconhecida com sucesso!"
                            : "Pasta selecionada não possui estrutura Larp/VODKA/StivenLVDK (options.ini + bin\\launch.ps1).",
                        targets
                    };
                    break;
                }

                case "recomp-opt:apply":
                {
                    var rootDir = payload.TryGetProperty("rootDir", out var rEl) ? (rEl.GetString() ?? "") : "";
                    var preset = payload.TryGetProperty("preset", out var pEl) ? (pEl.GetString() ?? "balanced") : "balanced";
                    var gpuName = _sysInfo.LoadCachedOrQuick().Gpu;
                    var (rOk, rMsg, updated) = await Task.Run(() => _virtualMemory.OptimizeRecomp(rootDir, preset, gpuName));
                    result = new { ok = rOk, message = rMsg, target = updated };
                    break;
                }

                case "recomp-opt:restore":
                {
                    var rootDir = payload.TryGetProperty("rootDir", out var rEl) ? (rEl.GetString() ?? "") : "";
                    var gpuName = _sysInfo.LoadCachedOrQuick().Gpu;
                    var (rOk, rMsg, updated) = await Task.Run(() => _virtualMemory.RestoreRecompBackup(rootDir, gpuName));
                    result = new { ok = rOk, message = rMsg, target = updated };
                    break;
                }

                // ── Frame Generation (Official NODIX-TECH MFG SUPER MOTION Integration) ──
                case "framegen:status":
                {
                    result = new { ok = true, frameGen = _frameGen.GetStatus() };
                    break;
                }

                case "framegen:install":
                {
                    var (ok, msg) = await _frameGen.InstallOfficialAsync();
                    result = new { ok, message = msg, frameGen = _frameGen.GetStatus() };
                    break;
                }

                case "framegen:save-config":
                {
                    var incoming = JsonSerializer.Deserialize<FrameGenConfigDto>(payload.GetRawText(), JsonOpts);
                    _frameGen.SaveConfig(incoming ?? new FrameGenConfigDto());
                    result = new { ok = true, frameGen = _frameGen.GetStatus() };
                    break;
                }

                case "framegen:toggle-game":
                {
                    var gid = payload.TryGetProperty("gameId", out var gEl) ? gEl.GetString() ?? "" : "";
                    bool en = payload.TryGetProperty("enabled", out var eEl) ? eEl.GetBoolean() : !_frameGen.IsAutoEnabledForGame(gid);
                    int? gen = payload.TryGetProperty("generator", out var gn) && gn.TryGetInt32(out var gv) ? gv : null;
                    int? mul = payload.TryGetProperty("multiplier", out var ml) && ml.TryGetInt32(out var mv) ? mv : null;
                    _frameGen.SetGameOverride(gid, en, gen, mul);
                    result = new { ok = true, enabled = en, frameGen = _frameGen.GetStatus() };
                    break;
                }

                case "framegen:launch":
                {
                    bool min = payload.TryGetProperty("minimized", out var mEl) && mEl.GetBoolean();
                    var (ok, msg) = _frameGen.LaunchApp(minimized: min);
                    result = new { ok, message = msg, frameGen = _frameGen.GetStatus() };
                    break;
                }

                case "framegen:toggle-motion":
                {
                    var run = _scanner.GetRunningGame();
                    var bestWin = _scanner.GetBestRunningGameWindow();
                    var (ok, msg, st) = await _frameGen.ToggleMotionLiveAsync(run.GameId, bestWin.Hwnd);
                    result = new { ok, message = msg, frameGen = st };
                    break;
                }

                case "framegen:cycle-mul":
                {
                    int delta = payload.TryGetProperty("delta", out var dEl) && dEl.TryGetInt32(out var dv) ? dv : 1;
                    var (ok, msg, st) = await _frameGen.CycleMultiplierAsync(delta);
                    result = new { ok, message = msg, frameGen = st };
                    break;
                }

                case "framegen:stop":
                {
                    _frameGen.StopApp();
                    result = new { ok = true, message = "MFG Super Motion encerrado.", frameGen = _frameGen.GetStatus() };
                    break;
                }

                case "framegen:pick-exe":
                {
                    using var ofd = new OpenFileDialog
                    {
                        Title = "Localizar executável do MFG Super Motion (Mfg Super Motion.exe)",
                        Filter = "Executáveis (*.exe)|*.exe"
                    };
                    if (ofd.ShowDialog(this) == DialogResult.OK && File.Exists(ofd.FileName))
                    {
                        var cfg = _frameGen.Config;
                        cfg.CustomExePath = ofd.FileName;
                        _frameGen.SaveConfig(cfg);
                        result = new { ok = true, message = "Executável do MFG Super Motion vinculado!", frameGen = _frameGen.GetStatus() };
                    }
                    else
                    {
                        result = new { ok = false, cancelled = true };
                    }
                    break;
                }

                case "qam:toggle":
                {
                    ToggleQamOverlay();
                    result = new { ok = true, visible = _qamOverlay.Visible };
                    break;
                }

                case "window:bigpicture":
                {
                    bool enabled = payload.TryGetProperty("enabled", out var en) && en.GetBoolean();
                    _prefs.BigPicture = enabled;
                    _store.SavePrefs(_prefs);
                    ApplyFullscreen(enabled, persist: true);
                    result = new { ok = true, bigPicture = enabled, fullscreen = _isFullscreen };
                    break;
                }

                case "window:fullscreen":
                {
                    bool next = payload.TryGetProperty("enabled", out var en)
                        ? en.GetBoolean()
                        : !_isFullscreen;
                    ApplyFullscreen(next, persist: true);
                    result = new { ok = true, fullscreen = _isFullscreen };
                    break;
                }

                case "window:minimize":
                {
                    WindowState = FormWindowState.Minimized;
                    result = new { ok = true };
                    break;
                }

                case "window:quit":
                {
                    result = new { ok = true };
                    BeginInvoke(Close);
                    break;
                }

                default:
                    result = new { ok = false, error = $"Unknown command: {cmd}" };
                    break;
            }
        }
        catch (Exception ex)
        {
            result = new { ok = false, error = ex.Message };
        }

        if (!string.IsNullOrEmpty(id))
            SendResponse(id, result);
    }

    private void OpenYouTubeTvNonModal()
    {
        var ytDir = Path.Combine(_store.ProfileWebViewDir, "youtube-tv");
        BeginInvoke(() =>
        {
            try
            {
                var form = new YouTubeTvForm(ytDir, Icon);
                form.FormClosed += (_, _) =>
                {
                    form.Dispose();
                    if (!IsDisposed) Activate();
                };
                form.Show(this);
                form.BringToFront();
                form.Activate();
            }
            catch { }
        });
    }

    private async Task<CoreWebView2Environment> GetOrCreateMediaWebViewEnvAsync()
    {
        var pid = _profiles.ActiveProfile.Id;
        if (_mediaWebEnvs.TryGetValue(pid, out var cached))
            return cached;

        var pipDir = Path.Combine(_store.ProfileWebViewDir, "pip-player");
        Directory.CreateDirectory(pipDir);
        MemoryOptimizer.EnsureWidevineSeeded(pipDir);
        var env = await CoreWebView2Environment.CreateAsync(null, pipDir, MemoryOptimizer.CreateMediaWebViewOptions());
        _mediaWebEnvs[pid] = env;
        return env;
    }

    private PipPlayerForm EnsurePipForm()
    {
        if (_pipPlayer == null || _pipPlayer.IsDisposed)
        {
            var pipDir = Path.Combine(_store.ProfileWebViewDir, "pip-player");
            var wwwroot = Path.Combine(AppContext.BaseDirectory, "wwwroot");
            if (!Directory.Exists(wwwroot)) wwwroot = Path.Combine(Directory.GetCurrentDirectory(), "wwwroot");
            _pipPlayer = new PipPlayerForm(pipDir, wwwroot, Icon, GetOrCreateMediaWebViewEnvAsync);
            _pipPlayer.OnServiceLoginChanged += (sid, logged) =>
            {
                if (!IsDisposed && IsHandleCreated)
                    BeginInvoke(() => SendEvent("streaming:login-status", new { serviceId = sid, loggedIn = logged }));
            };
            _pipPlayer.OnWatchProgress += (id, title, kind, poster, url, pos, dur) =>
            {
                if (string.IsNullOrWhiteSpace(id) || string.IsNullOrWhiteSpace(url)) return;
                _iptv.SaveWatchProgress(new IptvWatchProgress
                {
                    ItemId = id,
                    Title = title,
                    Kind = kind,
                    PosterUrl = poster,
                    StreamUrl = url,
                    PositionSec = pos,
                    DurationSec = dur
                });
            };
        }
        return _pipPlayer;
    }

    private void OpenYouTubePipNonModal(string? url)
    {
        BeginInvoke(async () =>
        {
            try { await EnsurePipForm().OpenYouTubePipAsync(url); }
            catch { }
        });
    }

    private void OpenStreamPipNonModal(string itemId, string title, string kind, string? poster, string streamUrl, double pos)
    {
        BeginInvoke(async () =>
        {
            try { await EnsurePipForm().OpenStreamPipAsync(itemId, title, kind, poster, streamUrl, pos); }
            catch { }
        });
    }

    private void OpenServicePipNonModal(string serviceName, string url)
    {
        BeginInvoke(async () =>
        {
            try { await EnsurePipForm().OpenServicePipAsync(serviceName, url); }
            catch { }
        });
    }

    private MediaSessionSnapshot GetEffectiveMediaSnapshot()
    {
        if (_audioCd.IsPlaying)
            return _audioCd.ToMediaSessionSnapshot();

        if (_localAudio.IsPlaying)
            return _localAudio.ToMediaSessionSnapshot();

        var smtc = _media.CurrentSnapshot;
        if (smtc.HasSession && smtc.IsPlaying)
            return smtc;

        if (_audioCd.IsActivePlayback)
            return _audioCd.ToMediaSessionSnapshot();

        if (_localAudio.IsActivePlayback)
            return _localAudio.ToMediaSessionSnapshot();

        return smtc;
    }

    private void PublishUnifiedMediaUpdate()
    {
        var snap = GetEffectiveMediaSnapshot();
        _audioOverlay.UpdateSnapshot(snap);
        SendEvent("media:update", snap);
    }

    private async Task<bool> HandleUnifiedMediaCommandAsync(string action)
    {
        var act = (action ?? "").ToLowerInvariant();
        bool smtcPlaying = _media.CurrentSnapshot.HasSession && _media.CurrentSnapshot.IsPlaying;

        bool useCd = _audioCd.IsPlaying ||
            (_audioCd.IsActivePlayback && !_localAudio.IsPlaying && !smtcPlaying);
        if (useCd)
        {
            _audioCd.CdCommand(act);
            return true;
        }

        bool useLocal = _localAudio.IsPlaying ||
            (_localAudio.IsActivePlayback && !smtcPlaying);

        if (useLocal)
        {
            switch (act)
            {
                case "playpause": _localAudio.TogglePlayPause(); return true;
                case "next": _localAudio.Next(); return true;
                case "prev": _localAudio.Prev(); return true;
                case "mute": _localAudio.ToggleMute(); return true;
                case "stop": _localAudio.Stop(); return true;
            }
        }
        return await _media.ControlAsync(act);
    }

    private async Task<bool> HandleUnifiedSeekAsync(double posSec)
    {
        bool smtcPlaying = _media.CurrentSnapshot.HasSession && _media.CurrentSnapshot.IsPlaying;

        if (_audioCd.IsPlaying || (_audioCd.IsActivePlayback && !_localAudio.IsPlaying && !smtcPlaying))
        {
            _audioCd.SeekCd(posSec);
            return true;
        }

        bool useLocal = _localAudio.IsPlaying ||
            (_localAudio.IsActivePlayback && !smtcPlaying);

        if (useLocal)
        {
            _localAudio.Seek(posSec);
            return true;
        }
        return await _media.SeekAsync(posSec);
    }

    private void HandleUnifiedVolume(int pct)
    {
        bool smtcPlaying = _media.CurrentSnapshot.HasSession && _media.CurrentSnapshot.IsPlaying;

        if (_audioCd.IsPlaying || (_audioCd.IsActivePlayback && !_localAudio.IsPlaying && !smtcPlaying))
        {
            _audioCd.SetVolume(pct);
            return;
        }

        bool useLocal = _localAudio.IsPlaying ||
            (_localAudio.IsActivePlayback && !smtcPlaying);

        if (useLocal)
            _localAudio.SetVolume(pct);
        else
            _media.SetVolume(pct);
    }

    private object BuildAudioOverlayState() => new
    {
        enabled = _prefs.AudioOverlayEnabled,
        visible = _audioOverlay.Visible,
        opacity = Math.Round(_prefs.AudioOverlayOpacity, 2),
        compact = _prefs.AudioOverlayCompact,
        ghost = _prefs.AudioOverlayGhost,
        bgServiceActive = _audioServiceForm?.IsRunningInBackground ?? false,
        bgServiceName = _audioServiceForm?.ActiveServiceLabel ?? ""
    };

    private void RestoreAudioServiceWindow()
    {
        if (_audioServiceForm != null && !_audioServiceForm.IsDisposed && _audioServiceForm.IsRunningInBackground)
        {
            _audioServiceForm.RestoreFromBackground();
            return;
        }
        // If no embedded audio window is open in background, bring LumeStation forward
        ResumeFromPerformanceMode();
        if (WindowState == FormWindowState.Minimized) WindowState = FormWindowState.Normal;
        BringToFront();
        Activate();
    }

    private void SetAudioOverlayEnabled(bool enabled)
    {
        _prefs.AudioOverlayEnabled = enabled;
        _store.SavePrefs(_prefs);
        if (enabled)
        {
            _audioOverlay.UpdateSnapshot(GetEffectiveMediaSnapshot());
            _audioOverlay.ShowOverlay();
        }
        else
        {
            _audioOverlay.HideOverlay();
        }
        SendEvent("audio-overlay:state", BuildAudioOverlayState());
    }

    private void OpenAudioServiceNonModal(string serviceId, string? customUrl = null)
    {
        BeginInvoke(async () =>
        {
            try
            {
                if (_audioServiceForm == null || _audioServiceForm.IsDisposed)
                {
                    var pipDir = Path.Combine(_store.ProfileWebViewDir, "pip-player");
                    _audioServiceForm = new AudioServiceForm(pipDir, Icon, GetOrCreateMediaWebViewEnvAsync);
                    _audioServiceForm.OnServiceLoginChanged += (sid, logged) =>
                    {
                        if (!IsDisposed && IsHandleCreated)
                            BeginInvoke(() => SendEvent("streaming:login-status", new { serviceId = sid, loggedIn = logged }));
                    };
                    _audioServiceForm.OnActiveServiceChanged += svc => _media.SetEmbeddedAudioService(svc);
                    _audioServiceForm.OnBackgroundStateChanged += (inBg, label) =>
                    {
                        if (!IsDisposed && IsHandleCreated)
                        {
                            BeginInvoke(() =>
                            {
                                _audioOverlay.SetContextState(WindowState != FormWindowState.Minimized && IsAppWindowForeground(), inBg);
                                SendEvent("audio-overlay:state", BuildAudioOverlayState());
                            });
                        }
                    };
                }
                await _audioServiceForm.OpenServiceAsync(serviceId, customUrl);
            }
            catch { }
        });
    }

    private async Task<Dictionary<string, bool>> ScanSavedStreamingLoginsAsync()
    {
        var tcs = new TaskCompletionSource<Dictionary<string, bool>>();
        BeginInvoke(async () =>
        {
            var found = new Dictionary<string, bool>(StringComparer.OrdinalIgnoreCase);
            try
            {
                var pipDir = Path.Combine(_store.ProfileWebViewDir, "pip-player");
                if (!Directory.Exists(pipDir))
                {
                    tcs.TrySetResult(found);
                    return;
                }
                using var hiddenForm = new Form { ShowInTaskbar = false, Opacity = 0, Size = new Size(1, 1), StartPosition = FormStartPosition.Manual, Location = new Point(-32000, -32000) };
                using var wv = new WebView2 { Dock = DockStyle.Fill };
                hiddenForm.Controls.Add(wv);
                hiddenForm.Show();
                var env = await GetOrCreateMediaWebViewEnvAsync();
                await wv.EnsureCoreWebView2Async(env);
                if (wv.CoreWebView2 != null)
                    found = await PipPlayerForm.ScanAllSavedLoginsAsync(wv.CoreWebView2);
                hiddenForm.Hide();
            }
            catch { }
            tcs.TrySetResult(found);
        });
        return await tcs.Task;
    }

    private void OpenStreamingWindowNonModal(string serviceName, string url)
    {
        var pipDir = Path.Combine(_store.ProfileWebViewDir, "pip-player");
        BeginInvoke(async () =>
        {
            try
            {
                var form = new Form
                {
                    Text = $"LumeStation — {serviceName}",
                    Size = new Size(1280, 780),
                    MinimumSize = new Size(860, 520),
                    StartPosition = FormStartPosition.CenterScreen,
                    BackColor = Color.Black,
                    Icon = Icon
                };
                var top = new Panel
                {
                    Dock = DockStyle.Top,
                    Height = 38,
                    BackColor = Color.FromArgb(14, 18, 28),
                    Padding = new Padding(10, 4, 10, 4)
                };
                var lbl = new Label
                {
                    Text = $"📺 {serviceName} — Sessão compartilhada com o PIP",
                    ForeColor = Color.FromArgb(203, 213, 225),
                    Font = new Font("Segoe UI", 9f, FontStyle.Bold),
                    Dock = DockStyle.Fill,
                    TextAlign = ContentAlignment.MiddleLeft
                };
                var btnToPip = new Button
                {
                    Text = "🪟 Passar para PIP sem bordas",
                    Dock = DockStyle.Right,
                    Width = 200,
                    FlatStyle = FlatStyle.Flat,
                    BackColor = Color.FromArgb(16, 185, 129),
                    ForeColor = Color.FromArgb(4, 14, 10),
                    Font = new Font("Segoe UI", 8.5f, FontStyle.Bold),
                    Cursor = Cursors.Hand
                };
                btnToPip.FlatAppearance.BorderSize = 0;

                var wv = new WebView2 { Dock = DockStyle.Fill, DefaultBackgroundColor = Color.Black };
                btnToPip.Click += (_, _) =>
                {
                    var curUrl = wv.CoreWebView2?.Source;
                    if (string.IsNullOrWhiteSpace(curUrl)) curUrl = url;
                    form.Close();
                    OpenServicePipNonModal(serviceName, curUrl);
                };

                top.Controls.Add(lbl);
                top.Controls.Add(btnToPip);
                form.Controls.Add(wv);
                form.Controls.Add(top);
                form.Show(this);
                form.BringToFront();

                var env = await GetOrCreateMediaWebViewEnvAsync();
                await wv.EnsureCoreWebView2Async(env);
                wv.CoreWebView2.Settings.IsStatusBarEnabled = false;
                wv.CoreWebView2.PermissionRequested += (_, e) => { e.State = CoreWebView2PermissionState.Allow; };
                async Task CheckWindowLoginAsync()
                {
                    try
                    {
                        if (wv.IsDisposed || wv.CoreWebView2 == null) return;
                        var curUrl = wv.CoreWebView2.Source ?? url;
                        var sid = PipPlayerForm.DetectServiceIdFromUrl(curUrl) ?? PipPlayerForm.DetectServiceIdFromUrl(url);
                        if (sid != null && await PipPlayerForm.HasActiveLoginCookieAsync(wv.CoreWebView2, sid, curUrl))
                        {
                            if (!IsDisposed && IsHandleCreated)
                                BeginInvoke(() => SendEvent("streaming:login-status", new { serviceId = sid, loggedIn = true }));
                        }
                        var all = await PipPlayerForm.ScanAllSavedLoginsAsync(wv.CoreWebView2);
                        if (all.Count > 0 && !IsDisposed && IsHandleCreated)
                            BeginInvoke(() => SendEvent("streaming:logins-batch", new { logins = all }));
                    }
                    catch { }
                }
                wv.CoreWebView2.SourceChanged += async (_, _) => await CheckWindowLoginAsync();
                wv.CoreWebView2.NavigationCompleted += async (_, _) => await CheckWindowLoginAsync();
                form.FormClosing += (_, _) => _ = CheckWindowLoginAsync();
                wv.CoreWebView2.NewWindowRequested += (_, e) =>
                {
                    if (!string.IsNullOrWhiteSpace(e.Uri))
                    {
                        e.Handled = true;
                        wv.CoreWebView2.Navigate(e.Uri);
                    }
                };
                wv.CoreWebView2.Navigate(url);
            }
            catch { }
        });
    }

    private void OpenStoreBrowserNonModal(string storeId, string? customUrl = null)
    {
        BeginInvoke(async () =>
        {
            try
            {
                if (_storeBrowser == null || _storeBrowser.IsDisposed)
                {
                    var loginDir = Path.Combine(_store.ProfileWebViewDir, "login-browser");
                    _storeBrowser = new StoreBrowserForm(loginDir, Icon);
                    _storeBrowser.OnRequestSync += store =>
                    {
                        if (!IsDisposed && IsHandleCreated)
                            BeginInvoke(() => SendEvent("store:browser-sync", new { store }));
                    };
                }
                await _storeBrowser.NavigateToStoreAsync(storeId, customUrl);
            }
            catch { }
        });
    }

    private bool IsAppWindowForeground()
    {
        if (ActiveForm != null) return true;
        try
        {
            var fg = GetForegroundWindow();
            if (fg == IntPtr.Zero) return false;
            if (fg == Handle || IsChild(Handle, fg)) return true;
            GetWindowThreadProcessId(fg, out uint fgPid);
            if (fgPid == (uint)Environment.ProcessId) return true;
            var wvPids = MemoryOptimizer.GetWebViewProcessIds(_web.CoreWebView2);
            if (wvPids.Contains(fgPid)) return true;
        }
        catch { }
        return false;
    }

    private void EnterLightBackgroundMode()
    {
        if (_lightBgMode || _perfSuspended) return;
        _lightBgMode = true;
        try
        {
            _xinput.SetLowPowerMode(true);
            MemoryOptimizer.SetProcessLowPriority(true);
            var wvPids = MemoryOptimizer.GetWebViewProcessIds(_web.CoreWebView2);
            MemoryOptimizer.TrimSelfAndWebViewTree(_web.CoreWebView2?.BrowserProcessId, wvPids);
        }
        catch { }
    }

    private async Task EnterPerformanceModeAsync(string reason, bool minimizeWindow = true, bool showToast = true)
    {
        if (_perfSuspended || _web.CoreWebView2 == null) return;
        try
        {
            if (minimizeWindow && WindowState != FormWindowState.Minimized)
                WindowState = FormWindowState.Minimized;

            // Only hide & visually suspend WebView2 when the window is actually minimized — NEVER blank a visible window!
            if (WindowState != FormWindowState.Minimized)
            {
                EnterLightBackgroundMode();
                return;
            }

            _perfSuspended = true;
            _lightBgMode = false;
            SendEvent("perf:hibernate", new { reason });
            // Keep lightweight media polling alive when Always-On-Top Audio Overlay is enabled over games!
            if (!_prefs.AudioOverlayEnabled)
                _media.SetSuspended(true);
            _pipPlayer?.EnforceAlwaysOnTop(force: true);
            _xinput.SetLowPowerMode(true);
            MemoryOptimizer.SetProcessLowPriority(true);

            await Task.Delay(120);
            if (!_perfSuspended || _web.CoreWebView2 == null || IsDisposed || WindowState != FormWindowState.Minimized)
            {
                if (WindowState != FormWindowState.Minimized) ResumeFromPerformanceMode();
                return;
            }

            var core = _web.CoreWebView2;
            core.MemoryUsageTargetLevel = CoreWebView2MemoryUsageTargetLevel.Low;
            // WebView2 requires the control to be hidden before TrySuspendAsync() will actually suspend Chromium's renderer!
            _web.Visible = false;
            await core.TrySuspendAsync();

            if (showToast && _prefs.NativeToastsEnabled)
                _toastOverlay.Enqueue("Modo Desempenho Ativo", $"LumeStation hibernado ({reason}) · ~0% CPU", "⚡", Color.FromArgb(101, 232, 23));

            var wvPids = MemoryOptimizer.GetWebViewProcessIds(core);
            MemoryOptimizer.TrimSelfAndWebViewTree(core.BrowserProcessId, wvPids, secondPassDelayMs: 650);
        }
        catch { }
    }

    private void ResumeFromPerformanceMode()
    {
        _unfocusedTicks = 0;
        _gameForegroundTicks = 0;
        bool wasSuspended = _perfSuspended;
        bool wasLight = _lightBgMode;
        _perfSuspended = false;
        _lightBgMode = false;
        if (!wasSuspended && !wasLight && _web.Visible) return;
        try
        {
            MemoryOptimizer.SetProcessLowPriority(false);
            if (!_web.Visible) _web.Visible = true;
            if (wasSuspended) _web.CoreWebView2?.Resume();
            _media.SetSuspended(false);
            _xinput.SetLowPowerMode(false);
            if (wasSuspended) SendEvent("perf:wake", new { });
        }
        catch { }
    }

    private static string TranslateBattery(string b) => b switch
    {
        "wired" => "Conectado por cabo",
        "full" => "Cheia (100%)",
        "medium" => "Média (~65%)",
        "low" => "Baixa (~25%)",
        "empty" => "Crítica!",
        _ => "Ativo"
    };

    private Task<(bool Synced, string Message)> OpenStoreLoginNonModalAsync(string store)
    {
        var tcs = new TaskCompletionSource<(bool, string)>();
        var loginDir = Path.Combine(_store.ProfileWebViewDir, "login-browser");

        // Post to the UI message loop so we are completely outside WebMessageReceived's COM stack!
        BeginInvoke(() =>
        {
            try
            {
                var form = new StoreLoginForm(store, loginDir, _accounts, Icon);
                form.FormClosed += (_, _) =>
                {
                    tcs.TrySetResult((form.Synced, form.SyncMessage));
                    form.Dispose();
                    if (!IsDisposed) Activate();
                };
                form.Show(this);
                form.BringToFront();
                form.Activate();
            }
            catch (Exception ex)
            {
                tcs.TrySetResult((false, $"Não foi possível abrir login: {ex.Message}"));
            }
        });

        return tcs.Task;
    }

    private void ReloadActiveProfileState()
    {
        _prefs = _store.LoadPrefs();
        _accounts.ReloadForActiveProfile();
        _trophies.ReloadForActiveProfile();
        _iptv.ReloadForActiveProfile();
        _broadcast.ReloadForActiveProfile();
        _hotkeys.ReloadForActiveProfile();
        _playtime.ReloadForActiveProfile();
        _quickResume.ReloadForActiveProfile();
    }

    private void OnPowerModeChanged(object? sender, Microsoft.Win32.PowerModeChangedEventArgs e)
    {
        if (e.Mode != Microsoft.Win32.PowerModes.Resume) return;
        SchedulePowerResumeHandling();
    }

    private async Task<(bool Ok, string Message, QuickResumeStateDto Status)> CompleteQuickResumeUnpauseAsync()
    {
        _qrOverlay.HideOverlay();
        _xinput.SetOverlayNavActive(false);
        _xinput.RefreshAfterWake(resetConnectedState: false);

        if (!_qrPendingGameAlive && !string.IsNullOrWhiteSpace(_qrPendingGameId))
        {
            var st = _quickResume.GetStatus();
            var (lOk, lMsg) = _scanner.LaunchGame(_qrPendingGameId, _emulators, _mods);
            _qrPendingGameId = null;
            _qrPendingGameAlive = true;
            SendEvent("quickresume:state", st);
            if (_prefs.NativeToastsEnabled)
                _toastOverlay.Enqueue("⚡ QUICK RESUME", lMsg, "▶", Color.FromArgb(34, 197, 94));
            return (lOk, lMsg, st);
        }

        var (uOk, uMsg, uSt) = _quickResume.ConfirmUserUnpause();
        SendEvent("quickresume:state", uSt);
        if (uOk)
        {
            await Task.Delay(180);
            if (_isFullscreen) MarkTaskbarFullscreen(false);
            _scanner.FocusRunningGame(notifyDeviceChange: true);
            _ = Task.Run(async () =>
            {
                await Task.Delay(450);
                _scanner.FocusRunningGame(notifyDeviceChange: true);
            });
            if (_prefs.NativeToastsEnabled)
                _toastOverlay.Enqueue("⚡ QUICK RESUME", uMsg, "▶", Color.FromArgb(34, 197, 94));
        }
        return (uOk, uMsg, uSt);
    }

    private void SchedulePowerResumeHandling()
    {
        var now = Environment.TickCount64;
        if (now - _lastWakeHandledMs < 4000) return;
        _lastWakeHandledMs = now;

        _ = Task.Run(async () =>
        {
            // Force Windows XInput + HID stack to reset & re-enumerate controllers immediately after S4 wake
            _xinput.RefreshAfterWake(resetConnectedState: true);
            await Task.Delay(800);
            _xinput.RefreshAfterWake(resetConnectedState: false);

            var (hadQr, alive, stillPaused, gid, gname, msg, st) = _quickResume.HandleSystemWake();
            if (!hadQr) return;

            if (IsDisposed || !IsHandleCreated) return;
            BeginInvoke(() =>
            {
                _qrPendingGameId = gid;
                _qrPendingGameAlive = alive;

                // Show our NATIVE TopMost QuickResumeOverlayForm RIGHT ON TOP of the fullscreen game
                // (never hidden behind Exclusive/Borderless fullscreen games!) and route XInput A/Start directly to it!
                _xinput.SetOverlayNavActive(true);
                _qrOverlay.ShowWakeOverlay(gname ?? "Seu Jogo", alive, _xinput.IsConnected, Math.Max(0, _xinput.ConnectedSlot));

                SendEvent("gamepad:connection", new { connected = _xinput.IsConnected, slot = _xinput.ConnectedSlot, battery = _xinput.BatteryStatus });
                SendEvent("quickresume:state", st);
            });
        });
    }

    private void BringLumeStationToFront()
    {
        ResumeFromPerformanceMode();
        if (WindowState == FormWindowState.Minimized)
        {
            ShowWindow(Handle, SW_RESTORE);
            WindowState = FormWindowState.Normal;
        }
        AltTabHookService.FocusWindowReliably(Handle);
        BringToFront();
        Activate();
        if (_isFullscreen)
            EnforceFullscreenOverTaskbar();
        try { _web.Focus(); } catch { }
    }

    private void HandleAltTabStep(bool backward)
    {
        try
        {
            var running = _scanner.GetRunningGame();
            var fg = GetForegroundWindow();
            if (fg != IntPtr.Zero && fg != Handle && !IsAppWindowForeground())
                _lastNonLumeHwnd = fg;

            var items = _altTabOverlay.Visible
                ? new List<SwitchableWindowItem>()
                : AltTabHookService.BuildSwitchableWindowList(
                    Handle,
                    Icon,
                    running.Running ? (running.Pid ?? 0) : 0,
                    running.Running ? running.Name : null,
                    _lastNonLumeHwnd);

            _altTabOverlay.BeginOrStep(items, backward);
        }
        catch
        {
            _altTabHook?.MarkSessionEnded();
        }
    }

    private void BeginGameLaunchFocusHandoff()
    {
        _lastAutoFocusedGameHwnd = IntPtr.Zero;
        _lastAutoFocusedWasLauncher = false;
        _userFocusedLumeViaAltTab = false;
        _postLaunchWatchUntilUtc = DateTime.UtcNow.AddSeconds(40);
        if (_isFullscreen) MarkTaskbarFullscreen(false);
        _postLaunchFocusTimer.Start();
    }

    private void TryAutoFocusRunningGameWindow(bool forceEvenIfLauncher)
    {
        if (IsDisposed || _quickResume.IsWaitingUserUnpause || _qamOverlay.Visible || _altTabOverlay.Visible)
            return;

        var (gameHwnd, _, isLauncher) = _scanner.GetBestRunningGameWindow();
        if (gameHwnd == IntPtr.Zero) return;

        // Detect either: (a) brand-new game/launcher window after launch, OR
        // (b) Launcher -> Actual Game transition (even minutes later after clicking Play inside a Recomp launcher!)
        bool isNewWindow = gameHwnd != _lastAutoFocusedGameHwnd;
        bool transitionedLauncherToGame = _lastAutoFocusedWasLauncher && !isLauncher;

        if (!isNewWindow) return;
        if (!forceEvenIfLauncher && isLauncher && _userFocusedLumeViaAltTab) return;
        if (!transitionedLauncherToGame && _userFocusedLumeViaAltTab && !forceEvenIfLauncher) return;

        _lastAutoFocusedGameHwnd = gameHwnd;
        _lastAutoFocusedWasLauncher = isLauncher;
        _lastNonLumeHwnd = gameHwnd;
        _userFocusedLumeViaAltTab = false;

        // Step LumeStation aside cleanly so the game/launcher is NEVER trapped behind LumeStation!
        if (_isFullscreen) MarkTaskbarFullscreen(false);
        if (WindowState != FormWindowState.Minimized)
            WindowState = FormWindowState.Minimized;

        AltTabHookService.FocusWindowReliably(gameHwnd);

        // Once the real (non-launcher) game window is focused, stop the fast 500ms timer
        if (!isLauncher)
            _postLaunchFocusTimer.Stop();
    }

    private void SwitchToAltTabTarget(SwitchableWindowItem chosen)
    {
        try
        {
            if (chosen.Kind == "lume" || chosen.Hwnd == Handle)
            {
                _userFocusedLumeViaAltTab = true;
                BringLumeStationToFront();
                return;
            }

            _userFocusedLumeViaAltTab = false;
            _lastNonLumeHwnd = chosen.Hwnd;
            bool ok = AltTabHookService.FocusWindowReliably(chosen.Hwnd);
            if (!ok && chosen.Kind == "game")
                _scanner.FocusRunningGame();
        }
        catch { }
    }

    private void ReturnToWindowsDesktop()
    {
        if (_qamOverlay.Visible)
        {
            _qamOverlay.HideBar();
            _xinput.SetOverlayNavActive(false);
        }
        _consoleOs.EnsureExplorerRunningIfNeeded();
        if (_isFullscreen)
            MarkTaskbarFullscreen(false);
        WindowState = FormWindowState.Minimized;
        if (_prefs.NativeToastsEnabled)
            _toastOverlay.Enqueue("Área de Trabalho do Windows", "Pressione Guide ou Ctrl+Shift+G para voltar ao Console OS", "🖥", Color.FromArgb(56, 189, 248));
    }

    private void ToggleQamOverlay()
    {
        if (_qamOverlay.Visible)
        {
            _qamOverlay.HideBar();
            _xinput.SetOverlayNavActive(false);
        }
        else
        {
            RefreshQamSnapshot();
            _qamOverlay.ShowBar();
            _xinput.SetOverlayNavActive(true);
        }
    }

    private void RefreshQamSnapshot()
    {
        var running = _scanner.GetRunningGame();
        var bOv = _broadcast.GetOverview();
        var hh = _handheld.GetStatus();
        var shortcuts = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);
        foreach (var b in _hotkeys.Config.Bindings)
            shortcuts[b.ActionId] = b.DisplayText;

        static string FmtSec(long sec)
        {
            var ts = TimeSpan.FromSeconds(Math.Max(0, sec));
            return ts.TotalHours >= 1 ? $"{(int)ts.TotalHours:00}:{ts.Minutes:00}:{ts.Seconds:00}" : $"{ts.Minutes:00}:{ts.Seconds:00}";
        }

        var fgSt = _frameGen.GetStatus();
        var qrSt = _quickResume.GetStatus();
        _qamOverlay.UpdateSnapshot(new QuickAccessSnapshot
        {
            HasRunningGame = running.Running,
            RunningGameName = running.Name ?? "",
            GameSuspended = qrSt.GameSuspended,
            IsLive = bOv.Stats.IsLive,
            LiveTimer = bOv.Stats.IsLive ? FmtSec(bOv.Stats.ElapsedSeconds) : "",
            IsRecording = bOv.Stats.IsRecording,
            RecTimer = bOv.Stats.IsRecording ? FmtSec(bOv.Stats.RecordingElapsedSeconds) : "",
            GameModeActive = _gameMode.IsActive,
            FpsOverlayActive = _fpsOverlay.IsEnabled,
            FrameGenActive = fgSt.MotionActive,
            FrameGenLabel = fgSt.Installed ? $"MFG {fgSt.MultiplierLabel}" : "Instalar",
            AudioOverlayActive = _audioOverlay.Visible,
            PipGhostActive = _pipPlayer?.IsGhostMode ?? false,
            HasBattery = hh.HasBattery,
            BatteryPercent = hh.BatteryPercent,
            IsCharging = hh.IsCharging,
            Shortcuts = shortcuts
        });
    }

    private async Task ExecuteGlobalActionAsync(string actionId, bool fromQam)
    {
        try
        {
            switch ((actionId ?? "").ToLowerInvariant())
            {
                case "qam_toggle":
                    ToggleQamOverlay();
                    break;

                case "live_toggle":
                {
                    var ov = _broadcast.GetOverview();
                    if (ov.Stats.IsLive)
                    {
                        var (ok, msg) = await _broadcast.StopConsoleStreamAsync();
                        _toastOverlay.Enqueue("Transmissão Encerrada", msg, "■", Color.FromArgb(148, 163, 184));
                    }
                    else
                    {
                        _toastOverlay.Enqueue("Iniciando Transmissão...", "Conectando via Motor OBS Zero-Copy GPU...", "🔴", Color.FromArgb(239, 68, 68));
                        var (ok, msg) = await _broadcast.StartConsoleStreamAsync();
                        _toastOverlay.Enqueue(
                            ok ? "🔴 AO VIVO!" : "Falha ao Iniciar Live",
                            msg == "OBS_NOT_INSTALLED" ? "Instale o Motor OBS Zero-Copy em Transmitir → Live." : msg,
                            ok ? "🔴" : "⚠️",
                            ok ? Color.FromArgb(239, 68, 68) : Color.FromArgb(245, 158, 11));
                    }
                    SendEvent("broadcast:overview-updated", _broadcast.GetOverview());
                    break;
                }

                case "record_toggle":
                {
                    var ov = _broadcast.GetOverview();
                    if (ov.Stats.IsRecording)
                    {
                        var (ok, msg, _) = await _broadcast.StopLocalRecordingAsync();
                        _toastOverlay.Enqueue("Gravação Salva!", msg, "💾", Color.FromArgb(74, 222, 128));
                    }
                    else
                    {
                        _toastOverlay.Enqueue("Iniciando Gravação...", "Capturando em 60 FPS Zero-Copy GPU...", "⏺", Color.FromArgb(244, 63, 94));
                        var (ok, msg, _) = await _broadcast.StartLocalRecordingAsync();
                        _toastOverlay.Enqueue(
                            ok ? "⏺ Gravando Gameplay!" : "Falha na Gravação",
                            msg == "OBS_NOT_INSTALLED" ? "Instale o Motor OBS Zero-Copy em Transmitir → Gravação." : msg,
                            ok ? "⏺" : "⚠️",
                            ok ? Color.FromArgb(244, 63, 94) : Color.FromArgb(245, 158, 11));
                    }
                    SendEvent("broadcast:overview-updated", _broadcast.GetOverview());
                    break;
                }

                case "gamemode_toggle":
                {
                    if (_gameMode.IsActive)
                    {
                        var (ok, msg, _) = await Task.Run(() => _gameMode.Disable());
                        _toastOverlay.Enqueue("Modo Normal Restaurado", msg, "✓", Color.FromArgb(56, 189, 248));
                    }
                    else
                    {
                        var runPid = _scanner.GetRunningGame().Pid;
                        var (ok, msg, _) = await Task.Run(() => _gameMode.Enable(runPid));
                        _toastOverlay.Enqueue("🚀 Modo Jogo Ativado!", msg, "🚀", Color.FromArgb(34, 197, 94));
                    }
                    SendEvent("gamemode:update", _gameMode.GetStatusPayload());
                    break;
                }

                case "fps_toggle":
                {
                    long nowTick = Environment.TickCount64;
                    if (nowTick - _lastFpsToggleTick < 220) break;
                    _lastFpsToggleTick = nowTick;

                    bool next = !_fpsOverlay.IsEnabled;
                    _prefs.FpsOverlayEnabled = next;
                    _store.SavePrefs(_prefs);
                    _fpsOverlay.ApplySettings(next, _prefs.FpsOverlayStyle, _prefs.FpsOverlayCorner, _prefs.FpsOverlayScale, _prefs.FpsOverlayOpacity);
                    SendEvent("fps:state", new { enabled = next, style = _prefs.FpsOverlayStyle, corner = _prefs.FpsOverlayCorner, scale = _prefs.FpsOverlayScale, opacity = _prefs.FpsOverlayOpacity });
                    _toastOverlay.Enqueue("Overlay de FPS", next ? $"Ativado ({(_prefs.FpsOverlayStyle == "benchmarks" ? "Benchmarks RTSS" : _prefs.FpsOverlayStyle.ToUpperInvariant())}) · F9" : "Desativado", "📊", Color.FromArgb(56, 189, 248));
                    break;
                }

                case "fps_style_cycle":
                {
                    long nowTick = Environment.TickCount64;
                    if (nowTick - _lastFpsStyleTick < 220) break;
                    _lastFpsStyleTick = nowTick;

                    var nextStyle = string.Equals(_prefs.FpsOverlayStyle, "benchmarks", StringComparison.OrdinalIgnoreCase)
                        ? "lume"
                        : "benchmarks";
                    _prefs.FpsOverlayEnabled = true;
                    _prefs.FpsOverlayStyle = nextStyle;
                    _store.SavePrefs(_prefs);
                    _fpsOverlay.ApplySettings(true, nextStyle, _prefs.FpsOverlayCorner, _prefs.FpsOverlayScale, _prefs.FpsOverlayOpacity);
                    SendEvent("fps:state", new { enabled = true, style = nextStyle, corner = _prefs.FpsOverlayCorner, scale = _prefs.FpsOverlayScale, opacity = _prefs.FpsOverlayOpacity });
                    _toastOverlay.Enqueue("Layout do Overlay", nextStyle == "benchmarks" ? "Benchmarks (RTSS Pro) ativado!" : "LUME Compacto ativado!", "📊", Color.FromArgb(56, 189, 248));
                    break;
                }

                case "audio_overlay_toggle":
                {
                    bool next = !_audioOverlay.Visible;
                    SetAudioOverlayEnabled(next);
                    _toastOverlay.Enqueue("Player de Música", next ? "Visível por cima dos jogos" : "Oculto", "🎵", Color.FromArgb(16, 185, 129));
                    break;
                }

                case "pip_ghost_toggle":
                {
                    if (_pipPlayer != null && !_pipPlayer.IsDisposed && _pipPlayer.Visible)
                    {
                        _pipPlayer.ToggleGhostMode();
                        _toastOverlay.Enqueue("PIP Modo Fantasma", _pipPlayer.IsGhostMode ? "Cliques passam direto pro jogo" : "PIP interativo novamente", "👻", Color.FromArgb(139, 92, 246));
                    }
                    else
                    {
                        _toastOverlay.Enqueue("PIP Inativo", "Abra um vídeo em PIP primeiro em Multimídia.", "🪟", Color.FromArgb(148, 163, 184));
                    }
                    break;
                }

                case "ram_clean":
                {
                    var wvPids = MemoryOptimizer.GetWebViewProcessIds(_web.CoreWebView2);
                    MemoryOptimizer.TrimSelfAndWebViewTree(_web.CoreWebView2?.BrowserProcessId, wvPids);
                    var runPid = _scanner.GetRunningGame().Pid;
                    var cleanRes = await Task.Run(() => _optimizer.CleanRam(runPid, purgeStandbyList: true));
                    SendEvent("optimizer:ram-update", new { ram = cleanRes.Snapshot, config = _optimizer.Config });
                    _toastOverlay.Enqueue(
                        cleanRes.StandbyListPurged ? "RAM + Standby List Limpos! 🧹" : "Memória RAM Otimizada! 🧹",
                        cleanRes.Message,
                        "🧹",
                        Color.FromArgb(20, 184, 166));
                    break;
                }

                case "screenshot_capture":
                {
                    bool wasQam = _qamOverlay.Visible;
                    if (wasQam)
                    {
                        _qamOverlay.HideBar();
                        _xinput.SetOverlayNavActive(false);
                        await Task.Delay(180); // let QAM disappear so screenshot is pure gameplay!
                    }
                    var run = _scanner.GetRunningGame();
                    var (ok, msg, entry) = _screenshots.CaptureScreen(run.GameId, run.Running ? run.Name : "LumeStation", run.Platform);
                    if (ok && entry != null)
                        SendEvent("gallery:added", entry);
                    _toastOverlay.Enqueue(
                        ok ? "📸 Captura Salva na Galeria!" : "Erro na Captura",
                        msg,
                        "📸",
                        Color.FromArgb(56, 189, 248));
                    break;
                }

                case "quickresume_suspend":
                {
                    var qr = _quickResume.GetStatus();
                    if (qr.GameSuspended)
                    {
                        var (ok, msg, st) = _quickResume.ResumeGame();
                        if (ok) _scanner.FocusRunningGame();
                        SendEvent("quickresume:state", st);
                        _toastOverlay.Enqueue("▶ Jogo Retomado", msg, "▶", Color.FromArgb(34, 197, 94));
                    }
                    else
                    {
                        var run = _scanner.GetRunningGame();
                        var (ok, msg, st) = _quickResume.SuspendGame(run.Pid, run.GameId, run.Name, run.Platform);
                        SendEvent("quickresume:state", st);
                        _toastOverlay.Enqueue(
                            ok ? "⏸ Jogo Pausado (0% CPU)" : "Quick Suspend",
                            msg,
                            ok ? "⏸" : "🛡️",
                            ok ? Color.FromArgb(250, 204, 21) : Color.FromArgb(245, 158, 11));
                    }
                    break;
                }

                case "quickresume_hibernate":
                {
                    if (_qamOverlay.Visible)
                    {
                        _qamOverlay.HideBar();
                        _xinput.SetOverlayNavActive(false);
                    }
                    var run = _scanner.GetRunningGame();
                    var (ok, needEnable, msg, st) = _quickResume.TriggerHibernateQuickResume(run, () => _playtime.TickActiveSession());
                    SendEvent("quickresume:state", st);
                    if (!ok)
                    {
                        _toastOverlay.Enqueue(
                            needEnable ? "Ative a Hibernação S4" : "Quick Resume",
                            msg,
                            "⚠️",
                            Color.FromArgb(245, 158, 11));
                    }
                    break;
                }

                case "framegen_cycle_mul":
                case "framegen_cycle_mul_down":
                {
                    int delta = string.Equals(actionId, "framegen_cycle_mul_down", StringComparison.OrdinalIgnoreCase) ? -1 : 1;
                    var (ok, msg, st) = await _frameGen.CycleMultiplierAsync(delta);
                    SendEvent("framegen:status", st);
                    _toastOverlay.Enqueue(
                        $"⚡ Frame Gen: {st.MultiplierLabel}",
                        msg,
                        "⚡",
                        Color.FromArgb(168, 85, 247));
                    break;
                }

                case "framegen_toggle":
                {
                    if (_qamOverlay.Visible) _qamOverlay.Hide();
                    var run = _scanner.GetRunningGame();
                    var bestWin = _scanner.GetBestRunningGameWindow();
                    var (ok, msg, st) = await _frameGen.ToggleMotionLiveAsync(run.GameId, bestWin.Hwnd);
                    SendEvent("framegen:status", st);
                    _toastOverlay.Enqueue(
                        ok ? (st.MotionActive ? "⚡ Frame Gen ATIVO!" : "Frame Gen Pausado") : "MFG Super Motion",
                        msg == "MFGSM_NOT_INSTALLED"
                            ? "Instale o MFG Super Motion (1 clique) em Sistema → Gerador de Quadros!"
                            : msg,
                        ok ? "⚡" : "📦",
                        st.MotionActive ? Color.FromArgb(168, 85, 247) : Color.FromArgb(148, 163, 184));
                    break;
                }

                case "focus_lume":
                {
                    if (_qamOverlay.Visible)
                    {
                        _qamOverlay.HideBar();
                        _xinput.SetOverlayNavActive(false);
                    }
                    BringLumeStationToFront();
                    break;
                }

                case "close_game":
                {
                    var running = _scanner.GetRunningGame();
                    if (!running.Running)
                    {
                        _toastOverlay.Enqueue("Nenhum jogo aberto", "Nenhum jogo ativo foi detectado no momento.", "🎮", Color.FromArgb(148, 163, 184));
                        break;
                    }
                    var (ok, msg) = await Task.Run(() => _scanner.CloseRunningGame(force: false));
                    _toastOverlay.Enqueue(ok ? "Jogo Encerrado" : "Aviso", msg, "⏹", Color.FromArgb(239, 68, 68));
                    if (_qamOverlay.Visible)
                    {
                        _qamOverlay.HideBar();
                        _xinput.SetOverlayNavActive(false);
                    }
                    if (ok) BringLumeStationToFront();
                    break;
                }

                case "return_desktop":
                {
                    ReturnToWindowsDesktop();
                    break;
                }
            }

            if (_qamOverlay.Visible && !string.Equals(actionId, "qam_toggle", StringComparison.OrdinalIgnoreCase))
                RefreshQamSnapshot();
        }
        catch { }
    }

    private async Task<CoreWebView2Environment> GetActiveProfileWebEnvAsync()
    {
        var pid = _profiles.ActiveProfile.Id;
        if (_profileWebEnvs.TryGetValue(pid, out var cached))
            return cached;

        var dir = _store.ProfileWebViewDir;
        Directory.CreateDirectory(dir);
        var env = await CoreWebView2Environment.CreateAsync(null, dir, MemoryOptimizer.CreateLeanWebViewOptions());
        _profileWebEnvs[pid] = env;
        return env;
    }

    private object BuildProfileStatePayload(bool ok, string message, List<GameItem> games) => new
    {
        ok,
        message,
        activeProfile = _profiles.ActiveProfile,
        profiles = _profiles.GetAllProfiles(),
        askProfileOnStartup = _profiles.AskOnStartup,
        prefs = _prefs,
        accounts = _accounts.GetAccountsSnapshot(),
        trophies = _trophies.GetSummary(),
        storage = BuildStorageStats(games),
        games
    };

    private object BuildStorageStats(IReadOnlyList<GameItem> games)
    {
        var gamesBytesByDrive = new Dictionary<string, long>(StringComparer.OrdinalIgnoreCase);
        foreach (var g in games)
        {
            if (!g.Installed || g.SizeBytes <= 0 || string.IsNullOrWhiteSpace(g.InstallDir)) continue;
            var root = Path.GetPathRoot(g.InstallDir);
            if (string.IsNullOrWhiteSpace(root)) continue;
            var letter = root.TrimEnd('\\');
            gamesBytesByDrive[letter] = gamesBytesByDrive.GetValueOrDefault(letter, 0) + g.SizeBytes;
        }

        var drives = new List<object>();
        long totalFreeBytes = 0;
        long totalCapacityBytes = 0;

        foreach (var d in DriveInfo.GetDrives())
        {
            try
            {
                if (!d.IsReady || d.DriveType != DriveType.Fixed) continue;
                var letter = d.Name.TrimEnd('\\');
                long total = d.TotalSize;
                long free = d.AvailableFreeSpace;
                long used = Math.Max(0, total - free);
                long gameBytes = Math.Min(used, gamesBytesByDrive.GetValueOrDefault(letter, 0));
                long otherBytes = Math.Max(0, used - gameBytes);

                totalFreeBytes += free;
                totalCapacityBytes += total;

                drives.Add(new
                {
                    letter,
                    label = string.IsNullOrWhiteSpace(d.VolumeLabel) ? "Disco Local" : d.VolumeLabel,
                    totalGb = Math.Round(total / 1073741824.0, 1),
                    freeGb = Math.Round(free / 1073741824.0, 1),
                    gamesPct = total > 0 ? Math.Round(100.0 * gameBytes / total, 1) : 0,
                    otherPct = total > 0 ? Math.Round(100.0 * otherBytes / total, 1) : 0,
                    usedPct = total > 0 ? Math.Round(100.0 * used / total, 1) : 0
                });
            }
            catch { }
        }

        return new
        {
            totalFreeGb = Math.Round(totalFreeBytes / 1073741824.0, 1),
            totalFreeTb = Math.Round(totalFreeBytes / 1099511627776.0, 2),
            totalCapacityGb = Math.Round(totalCapacityBytes / 1073741824.0, 1),
            drives
        };
    }

    private void MarkTaskbarFullscreen(bool fullscreen)
    {
        if (IsDisposed || !IsHandleCreated) return;
        // Never invoke Explorer's ITaskbarList2 COM object when the Windows Desktop Shell is not running
        if (!ConsoleOsService.IsDesktopShellRunning()) return;
        try
        {
            var t = Type.GetTypeFromCLSID(CLSID_TaskbarList);
            if (t == null) return;
            var obj = Activator.CreateInstance(t);
            if (obj is ITaskbarList2 tb)
            {
                tb.HrInit();
                tb.MarkFullscreenWindow(Handle, fullscreen);
                Marshal.ReleaseComObject(tb);
            }
        }
        catch { }
    }

    private void EnforceFullscreenOverTaskbar()
    {
        if (IsDisposed || !IsHandleCreated || !_isFullscreen) return;
        try
        {
            var scr = Screen.FromControl(this).Bounds;
            if (WindowState != FormWindowState.Normal)
                WindowState = FormWindowState.Normal;
            if (FormBorderStyle != FormBorderStyle.None)
                FormBorderStyle = FormBorderStyle.None;
            Bounds = scr;
            SetWindowPos(Handle, HWND_TOP, scr.X, scr.Y, scr.Width, scr.Height,
                SWP_FRAMECHANGED | SWP_SHOWWINDOW | SWP_NOOWNERZORDER);
            MarkTaskbarFullscreen(true);
        }
        catch { }
    }

    private void ApplyFullscreen(bool enabled, bool persist)
    {
        if (enabled == _isFullscreen && FormBorderStyle == (enabled ? FormBorderStyle.None : FormBorderStyle.Sizable))
        {
            if (enabled) EnforceFullscreenOverTaskbar();
            return;
        }

        if (enabled)
        {
            if (!_isFullscreen)
            {
                _savedWindowState = WindowState;
                if (WindowState == FormWindowState.Normal)
                    _savedBounds = Bounds;
            }
            // CRITICAL ORDER for Windows 10/11: exit Maximized BEFORE removing border, then cover full Screen.Bounds + notify Explorer Taskbar!
            WindowState = FormWindowState.Normal;
            FormBorderStyle = FormBorderStyle.None;
            var scr = Screen.FromControl(this).Bounds;
            Bounds = scr;
            _isFullscreen = true;
            EnforceFullscreenOverTaskbar();
            try { Activate(); } catch { }
        }
        else
        {
            _isFullscreen = false;
            MarkTaskbarFullscreen(false);
            FormBorderStyle = FormBorderStyle.Sizable;
            WindowState = FormWindowState.Normal;
            Bounds = _savedBounds;
            if (_savedWindowState == FormWindowState.Maximized)
                WindowState = FormWindowState.Maximized;
        }

        if (persist)
        {
            _prefs.Fullscreen = _isFullscreen;
            _store.SavePrefs(_prefs);
        }

        SendEvent("window:fullscreen", new { fullscreen = _isFullscreen });
    }

    private async Task OpenOrFocusStudioFormAsync(string platform, bool studioMonitorMode, bool autoApplyMeta)
    {
        var plat = (platform ?? "youtube").Trim().ToLowerInvariant();
        var running = _scanner.GetRunningGame();
        var meta = _broadcast.BuildLiveMetadata(running.Running ? running.Name : null, _sysInfo.LoadCachedOrQuick());

        if (_studioForms.TryGetValue(plat, out var existing) && !existing.IsDisposed)
        {
            existing.Show();
            existing.BringToFront();
            if (autoApplyMeta)
                _ = existing.ApplyLiveMetadataAsync(meta.Title, meta.Description, meta.GameName, autoSave: true);
            return;
        }

        var env = await GetOrCreateMediaWebViewEnvAsync();
        var accForm = new BroadcastAccountForm(
            plat,
            env,
            (capturedPlat, capturedKey, capturedUrl) =>
            {
                if (IsDisposed || !IsHandleCreated) return;
                BeginInvoke(async () =>
                {
                    _broadcast.ApplyCapturedPlatformCredentials(capturedPlat, capturedKey, capturedUrl, autoConfigure: true);
                    var devs = await _broadcast.ListAudioDevicesAsync();
                    var ov = _broadcast.GetOverview(devs);
                    SendEvent("broadcast:overview-updated", ov);
                    if (_prefs.NativeToastsEnabled)
                        _toastOverlay.Enqueue("🔑 CONTA CONECTADA", $"{capturedPlat.ToUpperInvariant()} auto-configurado para seu PC!", "✅", Color.FromArgb(74, 222, 128));
                });
            },
            studioMonitorMode: studioMonitorMode,
            initialLiveTitle: meta.Title,
            initialLiveDesc: meta.Description,
            initialGameName: meta.GameName,
            autoApplyMetadataOnLoad: autoApplyMeta);

        accForm.FormClosed += (_, _) => _studioForms.Remove(plat);
        _studioForms[plat] = accForm;
        accForm.Show(this);
    }

    private async Task<LiveMetadataDto> SyncLiveMetadataToPlatformsAsync(string? gameName, bool openIfClosed)
    {
        var meta = _broadcast.BuildLiveMetadata(gameName, _sysInfo.LoadCachedOrQuick());
        var targetPlats = _broadcast.ActivePlatformIds.Count > 0
            ? _broadcast.ActivePlatformIds
            : new List<string> { _broadcast.Config.Platform ?? "youtube" };

        foreach (var p in targetPlats.Distinct(StringComparer.OrdinalIgnoreCase))
        {
            if (p.Equals("custom", StringComparison.OrdinalIgnoreCase)) continue;
            if (_studioForms.TryGetValue(p, out var form) && !form.IsDisposed)
            {
                _ = form.ApplyLiveMetadataAsync(meta.Title, meta.Description, meta.GameName, autoSave: true);
            }
            else if (openIfClosed)
            {
                await OpenOrFocusStudioFormAsync(p, studioMonitorMode: true, autoApplyMeta: true);
            }
        }
        return meta;
    }

    private List<object> BuildEmulatorsWithBios()
    {
        return _emulators.GetAll().Select(e => (object)new
        {
            id = e.Id,
            name = e.Name,
            consoleName = e.ConsoleName,
            shortTag = e.ShortTag,
            exePath = e.ExePath,
            romsDir = e.RomsDir,
            launchArgs = e.LaunchArgs,
            extensions = e.Extensions,
            accentHue = e.AccentHue,
            installedVersion = e.InstalledVersion,
            canAutoInstall = e.CanAutoInstall,
            officialUrl = e.OfficialUrl,
            romCount = e.RomCount,
            installed = e.Installed,
            bios = _emuInstaller.CheckBiosStatus(e)
        }).ToList();
    }

    private void SafeBeginInvoke(Action action)
    {
        if (IsDisposed || !IsHandleCreated) return;
        try
        {
            BeginInvoke(() =>
            {
                if (IsDisposed) return;
                try { action(); } catch { }
            });
        }
        catch { }
    }

    private void SendResponse(string id, object? data)
    {
        if (IsDisposed) return;
        if (InvokeRequired)
        {
            SafeBeginInvoke(() => SendResponse(id, data));
            return;
        }
        try
        {
            if (_web.IsDisposed || _web.CoreWebView2 == null) return;
            var json = JsonSerializer.Serialize(new { type = "response", id, data }, JsonOpts);
            _web.CoreWebView2.PostWebMessageAsJson(json);
        }
        catch { }
    }

    private void SendEvent(string name, object? data)
    {
        if (IsDisposed) return;
        if (InvokeRequired)
        {
            SafeBeginInvoke(() => SendEvent(name, data));
            return;
        }
        try
        {
            if (_web.IsDisposed || _web.CoreWebView2 == null) return;
            var json = JsonSerializer.Serialize(new { type = "event", name, data }, JsonOpts);
            _web.CoreWebView2.PostWebMessageAsJson(json);
        }
        catch { }
    }
}
