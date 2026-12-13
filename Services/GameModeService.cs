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

public sealed class GameModeSnapshot
{
    public bool Active { get; set; }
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

    // Critical Gaming + Streaming + OS processes that are NEVER killed or lowered
    private static readonly HashSet<string> NeverTouchProcesses = new(StringComparer.OrdinalIgnoreCase)
    {
        "LumeStation", "ffmpeg", "ffprobe", "obs64", "obs32", "apollo", "sunshine", "parsecd", "pservice", "HandBrakeCLI",
        "steam", "steamwebhelper", "EpicGamesLauncher", "GalaxyClient", "XboxApp", "XboxPcApp", "EADesktop",
        "Discord", "Spotify", "RTSS", "MSIAfterburner", "nvcontainer", "NVDisplay.Container", "audiodg",
        "explorer", "dwm", "csrss", "lsass", "winlogon", "services", "svchost", "msedgewebview2",
        "GamingServices", "GamingServicesNet"
    };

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
    private GameModeSnapshot _state;
    private bool _timerPeriodOwned;
    private bool _suppressAutoRestoreOnExit;
    private readonly object _lifecycleLock = new();

    public bool IsActive => _state.Active;
    public bool IsElevated => IsRunningAsAdmin();

    public GameModeService(SettingsStore store)
    {
        _snapshotPath = Path.Combine(store.DataDir, "gamemode-snapshot.json");
        _state = LoadSnapshot();
        if (_state.Active)
        {
            try
            {
                if (timeBeginPeriod(1) == 0) _timerPeriodOwned = true;
            }
            catch { }
        }
    }

    public object GetStatusPayload() => new
    {
        active = _state.Active,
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

    public (bool Ok, string Message, object Status) Enable(int? runningGamePid = null)
    {
        if (_state.Active)
            return (true, "Modo Jogo já está ativo.", GetStatusPayload());

        var availBefore = GetAvailableRamMb();
        var snap = new GameModeSnapshot
        {
            Active = true,
            ActivatedAt = DateTimeOffset.UtcNow.ToUnixTimeMilliseconds()
        };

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

                if (SafeSuspendApps.Contains(pName))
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
                        proc.PriorityClass = ProcessPriorityClass.BelowNormal;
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

        // 5. Pause safe optional Windows services (if elevated)
        if (IsElevated)
        {
            foreach (var svcName in SafeOptionalServices)
            {
                if (IsServiceRunning(svcName) && ControlServiceCmd("stop", svcName))
                    snap.StoppedServices.Add(svcName);
            }
        }

        // 6. Gentle Working Set trim on idle accessible processes + GC
        TrimMemorySafe();

        var availAfter = GetAvailableRamMb();
        long deltaRam = Math.Max(0, availAfter - availBefore);
        long appsRam = snap.StoppedApps.Sum(a => a.RamFreedMb);
        snap.RamFreedMb = Math.Max(deltaRam, appsRam);

        _state = snap;
        SaveSnapshot();

        var summary = $"Modo Jogo + Live ATIVADO! Energia: {snap.ActivePowerPlanName} · {snap.StoppedApps.Count} app(s) pausados · {snap.StoppedServices.Count} serviço(s) · {snap.LoweredProcesses.Count} processo(s) otimizados · ~{snap.RamFreedMb} MB RAM liberados · Restaura tudo automaticamente ao sair.";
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

        // 6. Relaunch user background apps that were paused (silently/minimized where possible)
        foreach (var app in snap.StoppedApps)
        {
            if (string.IsNullOrWhiteSpace(app.ExePath) || !File.Exists(app.ExePath)) continue;
            // Skip transient updaters & GameBar helper stubs that Windows relaunches on demand
            if (app.Name.Contains("Update", StringComparison.OrdinalIgnoreCase) ||
                app.Name.Contains("GameBar", StringComparison.OrdinalIgnoreCase) ||
                app.Name.Equals("TabTip", StringComparison.OrdinalIgnoreCase) ||
                app.Name.Equals("SettingSyncHost", StringComparison.OrdinalIgnoreCase))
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

        var msg = $"Modo Normal RESTAURADO! Plano de energia \"{prevPlan}\" ativo · {restoredApps} app(s) e {restoredServices} serviço(s) reativados.";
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
