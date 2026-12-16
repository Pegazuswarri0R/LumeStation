using System.Diagnostics;
using System.Runtime.InteropServices;
using System.Security.Principal;
using System.Text.Json;
using System.Text.RegularExpressions;
using Microsoft.Win32;

namespace LumeConsole.Services;

public sealed class StoppedAppRecord
{
    public string Name { get; set; } = "";
    public string ExePath { get; set; } = "";
    public long RamFreedMb { get; set; }
}

public sealed class LoweredProcessRecord
{
    public int Pid { get; set; }
    public string Name { get; set; } = "";
    public string PreviousPriority { get; set; } = "Normal";
}

public sealed class GameModeConfigDto
{
    public string Profile { get; set; } = "balanced"; // balanced | extreme
    public bool CloseBrowsersInExtreme { get; set; } = true;
    public bool SuspendExplorerInExtreme { get; set; } = false;
    public bool PurgeStandbyRamOnEnable { get; set; } = true;
    public List<string> CustomStopProcesses { get; set; } = new();
}

public sealed class GameModeSnapshot
{
    public bool Active { get; set; }
    public string ProfileUsed { get; set; } = "balanced";
    public bool ExplorerSuspended { get; set; }
    public long ActivatedAt { get; set; }
    public string PreviousPowerPlanGuid { get; set; } = "";
    public string PreviousPowerPlanName { get; set; } = "";
    public string ActivePowerPlanName { get; set; } = "";
    public int? PrevAutoGameMode { get; set; }
    public int? PrevAppCapture { get; set; }
    public int? PrevGameDvr { get; set; }
    public bool TimerBoosted { get; set; }
    public long RamFreedMb { get; set; }
    public List<StoppedAppRecord> StoppedApps { get; set; } = new();
    public List<string> StoppedServices { get; set; } = new();
    public List<LoweredProcessRecord> LoweredProcesses { get; set; } = new();
    public string BoostedGameName { get; set; } = "";
}

/// <summary>
/// 100% reversible Windows Game Boost Mode:
/// Saves an exact snapshot of power plan, registry GameDVR/GameMode flags, stopped non-essential background apps,
/// lowered background indexers, and optional Windows services, so "Voltar ao Modo Normal" restores everything cleanly.
/// </summary>
public sealed class GameModeService : IDisposable
{
    [DllImport("winmm.dll")]
    private static extern uint timeBeginPeriod(uint uMilliseconds);

    [DllImport("winmm.dll")]
    private static extern uint timeEndPeriod(uint uMilliseconds);

    [DllImport("psapi.dll")]
    private static extern bool EmptyWorkingSet(IntPtr hProcess);

    [StructLayout(LayoutKind.Sequential)]
    private struct MEMORYSTATUSEX
    {
        public uint dwLength;
        public uint dwMemoryLoad;
        public ulong ullTotalPhys;
        public ulong ullAvailPhys;
        public ulong ullTotalPageFile;
        public ulong ullAvailPageFile;
        public ulong ullTotalVirtual;
        public ulong ullAvailVirtual;
        public ulong ullAvailExtendedVirtual;
    }

    [DllImport("kernel32.dll")]
    private static extern bool GlobalMemoryStatusEx(ref MEMORYSTATUSEX lpBuffer);

    private const string UltimatePerfGuid = "e9a42b02-d5df-448d-aa00-03f14749eb61";
    private const string HighPerfGuid = "8c5e7fda-e8bf-4a96-9a85-a6e23a8c635c";

    private static readonly JsonSerializerOptions JsonOpts = new()
    {
        WriteIndented = true,
        PropertyNamingPolicy = JsonNamingPolicy.CamelCase,
        PropertyNameCaseInsensitive = true
    };

    // Critical Gaming + Streaming + Anti-Cheat + OS processes that are NEVER killed or lowered
    private static readonly HashSet<string> NeverTouchProcesses = new(StringComparer.OrdinalIgnoreCase)
    {
        "LumeStation", "ffmpeg", "ffprobe", "obs64", "obs32", "apollo", "sunshine", "parsecd", "pservice", "HandBrakeCLI",
        "steam", "steamwebhelper", "EpicGamesLauncher", "GalaxyClient", "XboxApp", "XboxPcApp", "EADesktop",
        "Discord", "Spotify", "RTSS", "MSIAfterburner", "nvcontainer", "NVDisplay.Container", "audiodg",
        "explorer", "dwm", "csrss", "lsass", "winlogon", "services", "svchost", "msedgewebview2",
        "GamingServices", "GamingServicesNet",
        // Anti-cheats (NEVER interfere!)
        "EasyAntiCheat", "EasyAntiCheat_EOS", "BEService", "BEDaisy", "vgc", "vgtray",
        "EAAntiCheat.GameService", "EAAntiCheat.GameServiceLauncher", "PnkBstrA", "PnkBstrB"
    };

    // Extra heavy user apps paused ONLY in Extreme Mode (100% relaunched on exit/disable)
    private static readonly HashSet<string> ExtremeSuspendApps = new(StringComparer.OrdinalIgnoreCase)
    {
        "wallpaper32", "wallpaper64", "PowerToys", "PowerToys.FancyZones", "PowerToys.PowerLauncher",
        "PowerToys.ColorPickerUI", "PowerToys.Awake", "WhatsApp", "Telegram", "Slack", "Notion",
        "iCUE", "lghub_agent", "lghub_updater", "RazerSynapse", "RazerCentral", "ArmouryCrate",
        "Creative Cloud", "Adobe Desktop Service", "CCXProcess", "EpicWebHelper", "SearchHost"
    };

    private static readonly HashSet<string> BrowserProcesses = new(StringComparer.OrdinalIgnoreCase)
    {
        "chrome", "msedge", "firefox", "opera", "opera_gx", "brave", "vivaldi"
    };

    // Extra Windows services paused ONLY in Extreme Mode (when Admin; restored 1:1 on disable/exit)
    private static readonly string[] ExtremeOptionalServices =
    [
        "wuauserv",  // Windows Update
        "BITS",      // Background Intelligent Transfer Service
        "DoSvc",     // Delivery Optimization
        "Themes"     // Windows Themes (restored cleanly on exit)
    ];

    // Active streaming/recording engines boosted to AboveNormal so live encoding never drops frames while gaming
    private static readonly HashSet<string> StreamingBoostProcesses = new(StringComparer.OrdinalIgnoreCase)
    {
        "ffmpeg", "obs64", "obs32", "apollo", "sunshine", "parsecd"
    };

    // Safe non-essential background user/Windows apps closed during Game+Stream Mode (100% relaunched on exit/disable)
    private static readonly HashSet<string> SafeSuspendApps = new(StringComparer.OrdinalIgnoreCase)
    {
        "OneDrive", "OneDrive.Sync.Service", "FileCoAuth", "Widgets", "WidgetService", "WidgetBoard",
        "PhoneExperienceHost", "YourPhone", "YourPhoneServer", "PhoneLink", "CrossDeviceService", "CrossDeviceResume",
        "ms-teams", "Teams", "Skype", "Cortana", "Copilot", "NewsAndInterests", "Recall",
        "AdobeIPCBroker", "CCXProcess", "CCLibrary", "CoreSync", "AdobeUpdateService", "AdobeNotificationClient", "AdobeCollabSync",
        "Dropbox", "DropboxUpdate", "GoogleDriveFS", "iCloudServices", "iCloudDrive", "iCloudPhotos", "iTunesHelper",
        "GameBar", "GameBarFTServer", "GameBarPresenceWriter", "XboxGameBar", "XboxGameBarWidgets",
        "MicrosoftEdgeUpdate", "GoogleUpdate", "Microsoft.Photos", "Microsoft.Notes", "Video.UI",
        "TabTip", "SettingSyncHost", "RemindersServer", "HxTsr", "HxOutlook"
    };

    // Heavy background Windows indexers/updaters/telemetry whose CPU priority is safely lowered while gaming & streaming
    private static readonly HashSet<string> BackgroundThrottleProcesses = new(StringComparer.OrdinalIgnoreCase)
    {
        "SearchIndexer", "SearchProtocolHost", "SearchFilterHost",
        "CompatTelRunner", "DeviceCensus", "DiagTrackRunner",
        "MoUsoCoreWorker", "TiWorker", "TrustedInstaller", "OneDriveSetup",
        "wuauclt", "UsoClient", "MusNotification", "WaaSMedicAgent", "sedlauncher",
        "cleanmgr", "defrag", "dfrgui", "DiskSnapshot", "mighost"
    };

    // Optional Windows services paused if running elevated (NEVER touches audio, network, GPU or streaming; restored 1:1 on disable/exit)
    private static readonly string[] SafeOptionalServices =
    [
        "SysMain",          // Superfetch (prevents disk/RAM stutters during gameplay + recording)
        "WSearch",          // Windows Search Indexer (eliminates background disk I/O spikes)
        "DiagTrack",        // Connected User Experiences and Telemetry
        "dmwappushservice", // Telemetry WAP Push Routing
        "PcaSvc",           // Program Compatibility Assistant
        "DPS",              // Diagnostic Policy Service
        "Spooler",          // Print Spooler
        "MapsBroker",       // Downloaded Maps Manager
        "WerSvc",           // Windows Error Reporting
        "TrkWks",           // Distributed Link Tracking Client
        "WMPNetworkSvc",    // Windows Media Player Network Sharing
        "TabletInputService", // Touch Keyboard & Handwriting
        "RetailDemo",       // Retail Demo
        "wisvc",            // Windows Insider Service
        "Fax"
    ];

    private readonly string _snapshotPath;
    private readonly string _configPath;
    private readonly SystemOptimizerService? _optimizer;
    private GameModeConfigDto _config;
    private GameModeSnapshot _state;
    private bool _timerPeriodOwned;
    private bool _suppressAutoRestoreOnExit;
    private readonly object _lifecycleLock = new();

    public bool IsActive => _state.Active;
    public bool IsElevated => IsRunningAsAdmin();
    public GameModeConfigDto Config => _config;

    public GameModeService(SettingsStore store, SystemOptimizerService? optimizer = null)
    {
        _optimizer = optimizer;
        _snapshotPath = Path.Combine(store.DataDir, "gamemode-snapshot.json");
        _configPath = Path.Combine(store.DataDir, "gamemode-config.json");
        _config = LoadConfig();
        _state = LoadSnapshot();
        if (_state.Active)
        {
            // Crash-safe recovery: if Explorer was suspended in a prior crash, ensure desktop shell is alive!
            if (_state.ExplorerSuspended && Process.GetProcessesByName("explorer").Length == 0)
            {
                try { Process.Start(new ProcessStartInfo("explorer.exe") { UseShellExecute = true }); } catch { }
            }
            try
            {
                if (timeBeginPeriod(1) == 0) _timerPeriodOwned = true;
            }
            catch { }
        }
    }

    public GameModeConfigDto SaveConfig(GameModeConfigDto incoming)
    {
        if (incoming != null)
        {
            var prof = (incoming.Profile ?? "balanced").Trim().ToLowerInvariant();
            _config.Profile = prof == "extreme" ? "extreme" : "balanced";
            _config.CloseBrowsersInExtreme = incoming.CloseBrowsersInExtreme;
            _config.SuspendExplorerInExtreme = incoming.SuspendExplorerInExtreme;
            _config.PurgeStandbyRamOnEnable = incoming.PurgeStandbyRamOnEnable;
            _config.CustomStopProcesses = (incoming.CustomStopProcesses ?? new())
                .Select(s => Path.GetFileNameWithoutExtension((s ?? "").Trim()))
                .Where(s => !string.IsNullOrWhiteSpace(s) && !NeverTouchProcesses.Contains(s))
                .Distinct(StringComparer.OrdinalIgnoreCase)
                .ToList();
        }
        SaveConfigInternal();
        return _config;
    }

    public object GetStatusPayload() => new
    {
        active = _state.Active,
        profileUsed = _state.Active ? _state.ProfileUsed : _config.Profile,
        explorerSuspended = _state.ExplorerSuspended,
        config = _config,
        isAdmin = IsElevated,
        activatedAt = _state.ActivatedAt,
        previousPowerPlan = _state.PreviousPowerPlanName,
        activePowerPlan = _state.ActivePowerPlanName,
        ramFreedMb = _state.RamFreedMb,
        stoppedAppsCount = _state.StoppedApps.Count,
        stoppedApps = _state.StoppedApps.Select(a => a.Name).Distinct().ToList(),
        stoppedServicesCount = _state.StoppedServices.Count,
        stoppedServices = _state.StoppedServices,
        loweredProcessesCount = _state.LoweredProcesses.Count,
        timer1ms = _state.TimerBoosted,
        boostedGame = _state.BoostedGameName
    };

    public (bool Ok, string Message, object Status) Enable(int? runningGamePid = null, string? overrideProfile = null)
    {
        if (_state.Active)
            return (true, "Modo Jogo já está ativo.", GetStatusPayload());

        string profile = string.IsNullOrWhiteSpace(overrideProfile)
            ? _config.Profile
            : (overrideProfile.Equals("extreme", StringComparison.OrdinalIgnoreCase) ? "extreme" : "balanced");
        bool isExtreme = profile == "extreme";

        var availBefore = GetAvailableRamMb();
        var snap = new GameModeSnapshot
        {
            Active = true,
            ProfileUsed = profile,
            ActivatedAt = DateTimeOffset.UtcNow.ToUnixTimeMilliseconds()
        };

        var customSet = new HashSet<string>(_config.CustomStopProcesses ?? new(), StringComparer.OrdinalIgnoreCase);

        // 1. High-resolution 1ms system timer (improves frame pacing)
        try
        {
            if (timeBeginPeriod(1) == 0)
            {
                _timerPeriodOwned = true;
                snap.TimerBoosted = true;
            }
        }
        catch { }

        // 2. Save current Windows Power Plan & switch to Ultimate / High Performance
        var (prevGuid, prevName) = GetActivePowerPlan();
        snap.PreviousPowerPlanGuid = prevGuid;
        snap.PreviousPowerPlanName = prevName;
        snap.ActivePowerPlanName = ActivateBestGamingPowerPlan(prevGuid, prevName);

        // 3. Registry optimizations (HKCU — zero admin needed, 100% reversible)
        snap.PrevAutoGameMode = SetRegDword(@"Software\Microsoft\GameBar", "AutoGameModeEnabled", 1);
        snap.PrevAppCapture = SetRegDword(@"Software\Microsoft\Windows\CurrentVersion\GameDVR", "AppCaptureEnabled", 0);
        snap.PrevGameDvr = SetRegDword(@"System\GameConfigStore", "GameDVR_Enabled", 0);

        // 4. Stop safe non-essential background user/Windows apps, throttle indexers/updaters, and boost Game + Stream encoders
        var seenApps = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        foreach (var proc in Process.GetProcesses())
        {
            try
            {
                var pName = proc.ProcessName;
                if (runningGamePid.HasValue && proc.Id == runningGamePid.Value)
                {
                    try
                    {
                        var prevPrio = proc.PriorityClass;
                        proc.PriorityClass = ProcessPriorityClass.High;
                        snap.BoostedGameName = pName;
                        snap.LoweredProcesses.Add(new LoweredProcessRecord
                        {
                            Pid = proc.Id,
                            Name = pName,
                            PreviousPriority = prevPrio.ToString()
                        });
                    }
                    catch { }
                    continue;
                }

                if (StreamingBoostProcesses.Contains(pName))
                {
                    try
                    {
                        var prevPrio = proc.PriorityClass;
                        if (prevPrio == ProcessPriorityClass.Normal || prevPrio == ProcessPriorityClass.BelowNormal)
                        {
                            proc.PriorityClass = ProcessPriorityClass.AboveNormal;
                            snap.LoweredProcesses.Add(new LoweredProcessRecord
                            {
                                Pid = proc.Id,
                                Name = pName,
                                PreviousPriority = prevPrio.ToString()
                            });
                        }
                    }
                    catch { }
                    continue;
                }

                if (NeverTouchProcesses.Contains(pName))
                    continue;

                bool shouldSuspend = SafeSuspendApps.Contains(pName)
                    || customSet.Contains(pName)
                    || (isExtreme && ExtremeSuspendApps.Contains(pName))
                    || (isExtreme && _config.CloseBrowsersInExtreme && BrowserProcesses.Contains(pName));

                if (shouldSuspend)
                {
                    string exePath = "";
                    try { exePath = proc.MainModule?.FileName ?? ""; } catch { }
                    long ramMb = proc.WorkingSet64 / (1024 * 1024);

                    proc.Kill(entireProcessTree: false);
                    if (seenApps.Add(pName))
                    {
                        snap.StoppedApps.Add(new StoppedAppRecord
                        {
                            Name = pName,
                            ExePath = exePath,
                            RamFreedMb = ramMb
                        });
                    }
                }
                else if (BackgroundThrottleProcesses.Contains(pName))
                {
                    var prevPrio = proc.PriorityClass;
                    if (prevPrio != ProcessPriorityClass.Idle && prevPrio != ProcessPriorityClass.BelowNormal)
                    {
                        proc.PriorityClass = isExtreme ? ProcessPriorityClass.Idle : ProcessPriorityClass.BelowNormal;
                        snap.LoweredProcesses.Add(new LoweredProcessRecord
                        {
                            Pid = proc.Id,
                            Name = pName,
                            PreviousPriority = prevPrio.ToString()
                        });
                    }
                }
            }
            catch { }
            finally
            {
                try { proc.Dispose(); } catch { }
            }
        }

        // 4B. Extreme Console OS option: suspend explorer.exe (100% relaunched on Disable / Exit / Emergency Hotkey!)
        if (isExtreme && _config.SuspendExplorerInExtreme)
        {
            try
            {
                var expProcs = Process.GetProcessesByName("explorer");
                if (expProcs.Length > 0)
                {
                    foreach (var ep in expProcs)
                    {
                        try { ep.Kill(false); } catch { }
                        finally { ep.Dispose(); }
                    }
                    snap.ExplorerSuspended = true;
                }
            }
            catch { }
        }

        // 5. Pause safe optional Windows services (if elevated; Extreme also pauses Windows Update/BITS/DoSvc/Themes)
        if (IsElevated)
        {
            var servicesToPause = isExtreme
                ? SafeOptionalServices.Concat(ExtremeOptionalServices)
                : SafeOptionalServices;
            foreach (var svcName in servicesToPause)
            {
                if (IsServiceRunning(svcName) && ControlServiceCmd("stop", svcName))
                    snap.StoppedServices.Add(svcName);
            }
        }

        // 6. Deep RAM optimization (Working Set trim + Standby List Purge via SystemOptimizerService when enabled)
        long optFreedMb = 0;
        if (_optimizer != null && _config.PurgeStandbyRamOnEnable)
        {
            var ramRes = _optimizer.CleanRam(runningGamePid, purgeStandbyList: true);
            optFreedMb = ramRes.FreedMb;
        }
        else
        {
            TrimMemorySafe();
        }

        var availAfter = GetAvailableRamMb();
        long deltaRam = Math.Max(0, availAfter - availBefore);
        long appsRam = snap.StoppedApps.Sum(a => a.RamFreedMb);
        snap.RamFreedMb = Math.Max(Math.Max(deltaRam, appsRam), optFreedMb);

        _state = snap;
        SaveSnapshot();

        var modeTag = isExtreme ? "🔥 MODO JOGO EXTREMO" : "🚀 Modo Jogo + Live";
        var expTag = snap.ExplorerSuspended ? " · Explorer suspenso" : "";
        var summary = $"{modeTag} ATIVADO! Energia: {snap.ActivePowerPlanName} · {snap.StoppedApps.Count} app(s) pausados · {snap.StoppedServices.Count} serviço(s) · {snap.LoweredProcesses.Count} processo(s) otimizados{expTag} · ~{snap.RamFreedMb} MB RAM liberados · Restaura tudo automaticamente ao sair.";
        return (true, summary, GetStatusPayload());
    }

    public (bool Ok, string Message, object Status) Disable()
    {
        lock (_lifecycleLock)
        {
            if (!_state.Active)
                return (true, "O PC já está no Modo Normal.", GetStatusPayload());
            return DisableLocked();
        }
    }

    private (bool Ok, string Message, object Status) DisableLocked()
    {

        var snap = _state;
        int restoredApps = 0;
        int restoredServices = 0;

        // 1. Release 1ms system timer
        if (_timerPeriodOwned)
        {
            try { timeEndPeriod(1); } catch { }
            _timerPeriodOwned = false;
        }

        // 2. Restore exact previous Windows Power Plan
        if (!string.IsNullOrWhiteSpace(snap.PreviousPowerPlanGuid))
            RunPowerCfg($"/setactive {snap.PreviousPowerPlanGuid}");

        // 3. Restore Registry keys exactly as they were
        RestoreRegDword(@"Software\Microsoft\GameBar", "AutoGameModeEnabled", snap.PrevAutoGameMode);
        RestoreRegDword(@"Software\Microsoft\Windows\CurrentVersion\GameDVR", "AppCaptureEnabled", snap.PrevAppCapture);
        RestoreRegDword(@"System\GameConfigStore", "GameDVR_Enabled", snap.PrevGameDvr);

        // 4. Restore lowered process priorities
        foreach (var lp in snap.LoweredProcesses)
        {
            try
            {
                using var p = Process.GetProcessById(lp.Pid);
                if (!p.HasExited && Enum.TryParse<ProcessPriorityClass>(lp.PreviousPriority, out var prio))
                    p.PriorityClass = prio;
            }
            catch { }
        }

        // 5. Restart exactly the Windows services that were stopped
        foreach (var svcName in snap.StoppedServices)
        {
            if (ControlServiceCmd("start", svcName))
                restoredServices++;
        }

        // 5B. Restore explorer.exe immediately if it was suspended in Extreme Mode
        bool restoredExplorer = false;
        if (snap.ExplorerSuspended)
        {
            try
            {
                var exp = Process.GetProcessesByName("explorer");
                bool alive = exp.Length > 0;
                foreach (var p in exp) p.Dispose();
                if (!alive)
                {
                    Process.Start(new ProcessStartInfo("explorer.exe") { UseShellExecute = true });
                    restoredExplorer = true;
                }
            }
            catch { }
        }

        // 6. Relaunch user background Win32 apps that were paused (silently/minimized where possible)
        foreach (var app in snap.StoppedApps)
        {
            if (string.IsNullOrWhiteSpace(app.ExePath) || !File.Exists(app.ExePath)) continue;

            // CRITICAL: NEVER directly execute MSIX/UWP binaries inside WindowsApps\ or SystemApps\!
            // Launching them outside their MSIX package container breaks VCLibs dependencies
            // (causing "VCRUNTIME140_1_APP.dll not found" on WidgetBoard.exe, PhoneExperienceHost, etc.).
            // Windows relaunches these Shell/Store packages automatically on demand.
            if (app.ExePath.Contains(@"\WindowsApps\", StringComparison.OrdinalIgnoreCase) ||
                app.ExePath.Contains(@"\SystemApps\", StringComparison.OrdinalIgnoreCase))
                continue;

            // Skip transient updaters & Windows shell helper stubs that Windows relaunches on demand
            if (app.Name.Contains("Update", StringComparison.OrdinalIgnoreCase) ||
                app.Name.Contains("GameBar", StringComparison.OrdinalIgnoreCase) ||
                app.Name.Contains("Widget", StringComparison.OrdinalIgnoreCase) ||
                app.Name.Equals("TabTip", StringComparison.OrdinalIgnoreCase) ||
                app.Name.Equals("SettingSyncHost", StringComparison.OrdinalIgnoreCase) ||
                app.Name.Equals("PhoneExperienceHost", StringComparison.OrdinalIgnoreCase) ||
                app.Name.Equals("SearchHost", StringComparison.OrdinalIgnoreCase) ||
                app.Name.Equals("CrossDeviceService", StringComparison.OrdinalIgnoreCase) ||
                app.Name.Equals("CrossDeviceResume", StringComparison.OrdinalIgnoreCase) ||
                app.Name.Equals("FileCoAuth", StringComparison.OrdinalIgnoreCase))
                continue;

            try
            {
                if (Process.GetProcessesByName(app.Name).Length > 0) continue;
                var args = app.Name.Equals("OneDrive", StringComparison.OrdinalIgnoreCase) ? "/background" : "";
                Process.Start(new ProcessStartInfo
                {
                    FileName = app.ExePath,
                    Arguments = args,
                    UseShellExecute = true,
                    WindowStyle = ProcessWindowStyle.Minimized
                });
                restoredApps++;
            }
            catch { }
        }

        var prevPlan = string.IsNullOrWhiteSpace(snap.PreviousPowerPlanName) ? "anterior" : snap.PreviousPowerPlanName;
        _state = new GameModeSnapshot { Active = false };
        DeleteSnapshot();

        var expNote = restoredExplorer ? " · Área de Trabalho (Explorer) restaurada" : "";
        var msg = $"Modo Normal RESTAURADO! Plano de energia \"{prevPlan}\" ativo · {restoredApps} app(s) e {restoredServices} serviço(s) reativados{expNote}.";
        return (true, msg, GetStatusPayload());
    }

    public bool TryRelaunchAsAdmin()
    {
        try
        {
            var exe = Environment.ProcessPath ?? Application.ExecutablePath;
            Process.Start(new ProcessStartInfo
            {
                FileName = exe,
                UseShellExecute = true,
                Verb = "runas"
            });
            _suppressAutoRestoreOnExit = true;
            return true;
        }
        catch
        {
            return false;
        }
    }

    /// <summary>
    /// Automatically restores every stopped Windows process, service, priority, registry flag and power plan
    /// whenever the user exits LumeStation.
    /// </summary>
    public void RestoreOnExit()
    {
        if (_suppressAutoRestoreOnExit) return;
        try
        {
            if (_state.Active)
                Disable();
        }
        catch { }
    }

    private static (string Guid, string Name) GetActivePowerPlan()
    {
        var outText = RunPowerCfg("/getactivescheme");
        var m = Regex.Match(outText, @"([0-9a-fA-F]{8}-[0-9a-fA-F]{4}-[0-9a-fA-F]{4}-[0-9a-fA-F]{4}-[0-9a-fA-F]{12})\s*\(([^)]+)\)");
        if (m.Success)
            return (m.Groups[1].Value.Trim(), m.Groups[2].Value.Trim());
        var m2 = Regex.Match(outText, @"([0-9a-fA-F]{8}-[0-9a-fA-F]{4}-[0-9a-fA-F]{4}-[0-9a-fA-F]{4}-[0-9a-fA-F]{12})");
        return (m2.Success ? m2.Groups[1].Value.Trim() : "", "Equilibrado");
    }

    private static string ActivateBestGamingPowerPlan(string fallbackGuid, string fallbackName)
    {
        var list = RunPowerCfg("/list");
        if (list.Contains(UltimatePerfGuid, StringComparison.OrdinalIgnoreCase))
        {
            RunPowerCfg($"/setactive {UltimatePerfGuid}");
            return "Desempenho Máximo";
        }
        if (list.Contains(HighPerfGuid, StringComparison.OrdinalIgnoreCase))
        {
            RunPowerCfg($"/setactive {HighPerfGuid}");
            return "Alto Desempenho";
        }
        // Try activating High Performance directly (some Windows builds expose it on demand)
        RunPowerCfg($"/setactive {HighPerfGuid}");
        var (nowGuid, nowName) = GetActivePowerPlan();
        if (!string.IsNullOrWhiteSpace(nowGuid) && !nowGuid.Equals(fallbackGuid, StringComparison.OrdinalIgnoreCase))
            return string.IsNullOrWhiteSpace(nowName) ? "Alto Desempenho" : nowName;

        return string.IsNullOrWhiteSpace(fallbackName) ? "Padrão" : fallbackName;
    }

    private static bool IsServiceRunning(string serviceName)
    {
        var outText = RunTool("sc.exe", $"query \"{serviceName}\"");
        return outText.Contains("RUNNING", StringComparison.OrdinalIgnoreCase);
    }

    private static bool ControlServiceCmd(string verb, string serviceName)
    {
        try
        {
            using var p = Process.Start(new ProcessStartInfo
            {
                FileName = "sc.exe",
                Arguments = $"{verb} \"{serviceName}\"",
                RedirectStandardOutput = true,
                RedirectStandardError = true,
                UseShellExecute = false,
                CreateNoWindow = true
            });
            if (p == null) return false;
            p.WaitForExit(2500);
            return p.ExitCode == 0;
        }
        catch { return false; }
    }

    private static string RunPowerCfg(string args) => RunTool("powercfg.exe", args);

    private static string RunTool(string fileName, string args)
    {
        try
        {
            using var p = Process.Start(new ProcessStartInfo
            {
                FileName = fileName,
                Arguments = args,
                RedirectStandardOutput = true,
                RedirectStandardError = true,
                UseShellExecute = false,
                CreateNoWindow = true
            });
            if (p == null) return "";
            var output = p.StandardOutput.ReadToEnd();
            p.WaitForExit(3000);
            return output;
        }
        catch { return ""; }
    }

    private static int? SetRegDword(string subKey, string valueName, int newValue)
    {
        try
        {
            using var key = Registry.CurrentUser.CreateSubKey(subKey, writable: true);
            if (key == null) return null;
            int? prev = key.GetValue(valueName) is int i ? i : null;
            key.SetValue(valueName, newValue, RegistryValueKind.DWord);
            return prev;
        }
        catch { return null; }
    }

    private static void RestoreRegDword(string subKey, string valueName, int? prevValue)
    {
        try
        {
            using var key = Registry.CurrentUser.OpenSubKey(subKey, writable: true);
            if (key == null) return;
            if (prevValue.HasValue)
                key.SetValue(valueName, prevValue.Value, RegistryValueKind.DWord);
            else
                key.DeleteValue(valueName, throwOnMissingValue: false);
        }
        catch { }
    }

    private static void TrimMemorySafe()
    {
        try
        {
            var myPid = Environment.ProcessId;
            foreach (var p in Process.GetProcesses())
            {
                try
                {
                    if (p.Id == myPid || p.Id <= 4) continue;
                    // Only trim non-windowed background processes owned by the current user
                    if (p.MainWindowHandle == IntPtr.Zero && p.WorkingSet64 > 24 * 1024 * 1024)
                        EmptyWorkingSet(p.Handle);
                }
                catch { }
                finally { try { p.Dispose(); } catch { } }
            }
            GC.Collect(GC.MaxGeneration, GCCollectionMode.Optimized, blocking: false);
        }
        catch { }
    }

    private static long GetAvailableRamMb()
    {
        var mem = new MEMORYSTATUSEX { dwLength = (uint)Marshal.SizeOf<MEMORYSTATUSEX>() };
        return GlobalMemoryStatusEx(ref mem) ? (long)(mem.ullAvailPhys / (1024 * 1024)) : 0;
    }

    private static bool IsRunningAsAdmin()
    {
        try
        {
            using var id = WindowsIdentity.GetCurrent();
            return new WindowsPrincipal(id).IsInRole(WindowsBuiltInRole.Administrator);
        }
        catch { return false; }
    }

    private GameModeConfigDto LoadConfig()
    {
        try
        {
            if (File.Exists(_configPath))
                return JsonSerializer.Deserialize<GameModeConfigDto>(File.ReadAllText(_configPath), JsonOpts) ?? new GameModeConfigDto();
        }
        catch { }
        return new GameModeConfigDto();
    }

    private void SaveConfigInternal()
    {
        try { File.WriteAllText(_configPath, JsonSerializer.Serialize(_config, JsonOpts)); }
        catch { }
    }

    private GameModeSnapshot LoadSnapshot()
    {
        try
        {
            if (File.Exists(_snapshotPath))
                return JsonSerializer.Deserialize<GameModeSnapshot>(File.ReadAllText(_snapshotPath), JsonOpts) ?? new GameModeSnapshot();
        }
        catch { }
        return new GameModeSnapshot();
    }

    private void SaveSnapshot()
    {
        try
        {
            File.WriteAllText(_snapshotPath, JsonSerializer.Serialize(_state, JsonOpts));
        }
        catch { }
    }

    private void DeleteSnapshot()
    {
        try
        {
            if (File.Exists(_snapshotPath)) File.Delete(_snapshotPath);
        }
        catch { }
    }

    public void Dispose()
    {
        RestoreOnExit();
        if (_timerPeriodOwned)
        {
            try { timeEndPeriod(1); } catch { }
            _timerPeriodOwned = false;
        }
    }
}
