using System.Diagnostics;
using System.Runtime.InteropServices;
using System.Text.Json;

namespace LumeConsole.Services;

public sealed class QuickResumeStateDto
{
    public bool HibernationEnabled { get; set; }
    public bool GameSuspended { get; set; }
    public string? SuspendedGameId { get; set; }
    public string? SuspendedGameName { get; set; }
    public string? SuspendedPlatform { get; set; }
    public int SuspendedPid { get; set; }
    public long SuspendedAt { get; set; }
    public bool PendingHibernateWake { get; set; }
    public bool WaitingUserUnpause { get; set; }
    public string? ActiveAntiCheat { get; set; }
    public bool AntiCheatDetected => !string.IsNullOrWhiteSpace(ActiveAntiCheat);
    public string? LastResumeMessage { get; set; }
}

/// <summary>
/// Xbox-inspired Hybrid Quick Resume for Windows PCs & Handhelds (ROG Ally, Legion Go, MSI Claw, etc.):
/// 1. Instant Process Suspend / Resume (NtSuspendProcess / NtResumeProcess -> 0% CPU while paused!)
/// 2. True S4 Hibernation Quick Resume (0% battery drain in backpack + kernel preserves RAM & GPU state!)
/// 3. Automatic Anti-Cheat Guard (never suspends processes when kernel anti-cheats are detected!)
/// 4. Triple safety net: automatically resumes any suspended game on wake or on LumeStation exit.
/// </summary>
public sealed class QuickResumeService
{
    private const uint PROCESS_SUSPEND_RESUME = 0x0800;

    [DllImport("kernel32.dll", SetLastError = true)]
    private static extern IntPtr OpenProcess(uint dwDesiredAccess, bool bInheritHandle, int dwProcessId);

    [DllImport("kernel32.dll", SetLastError = true)]
    private static extern bool CloseHandle(IntPtr hObject);

    [DllImport("ntdll.dll")]
    private static extern int NtSuspendProcess(IntPtr processHandle);

    [DllImport("ntdll.dll")]
    private static extern int NtResumeProcess(IntPtr processHandle);

    [DllImport("powrprof.dll")]
    [return: MarshalAs(UnmanagedType.U1)]
    private static extern bool IsPwrHibernateAllowed();

    private static readonly JsonSerializerOptions JsonOpts = new()
    {
        WriteIndented = true,
        PropertyNamingPolicy = JsonNamingPolicy.CamelCase,
        PropertyNameCaseInsensitive = true
    };

    private static readonly HashSet<string> KnownAntiCheatProcesses = new(StringComparer.OrdinalIgnoreCase)
    {
        "EasyAntiCheat", "EasyAntiCheat_EOS", "BEService", "BEDaisy",
        "vgc", "vgtray", "EAAntiCheat", "EAAntiCheat.GameService", "EAAntiCheat.GameServiceLauncher",
        "GameGuard", "GameMon", "GameMon64", "XignCode", "xxd-0.xem",
        "mhyprot2", "HoYoKProtect", "FACEITClient", "FACEITService",
        "PunkBuster", "PnkBstrA", "PnkBstrB", "randgrid", "atvi-randgrid",
        "nProtect", "ACE-Guard", "SGuard64", "SGuardSvc64"
    };

    private readonly SettingsStore _store;
    private readonly object _lock = new();
    private readonly List<int> _suspendedPids = new();
    private QuickResumeStateDto _state = new();

    private string StatePath => Path.Combine(_store.ActiveProfileDir, "quick-resume.json");

    public QuickResumeService(SettingsStore store)
    {
        _store = store;
        LoadPersistedState();
    }

    public void ReloadForActiveProfile()
    {
        lock (_lock)
        {
            LoadPersistedState();
        }
    }

    public static bool IsHibernationEnabled()
    {
        try { return IsPwrHibernateAllowed(); }
        catch { return false; }
    }

    public static string? DetectActiveAntiCheat()
    {
        try
        {
            foreach (var p in Process.GetProcesses())
            {
                try
                {
                    if (KnownAntiCheatProcesses.Contains(p.ProcessName))
                        return p.ProcessName;
                }
                catch { }
                finally
                {
                    try { p.Dispose(); } catch { }
                }
            }
        }
        catch { }
        return null;
    }

    public QuickResumeStateDto GetStatus()
    {
        lock (_lock)
        {
            PruneDeadSuspendedPidsLocked();
            _state.HibernationEnabled = IsHibernationEnabled();
            _state.ActiveAntiCheat = DetectActiveAntiCheat();
            return new QuickResumeStateDto
            {
                HibernationEnabled = _state.HibernationEnabled,
                GameSuspended = _state.GameSuspended,
                SuspendedGameId = _state.SuspendedGameId,
                SuspendedGameName = _state.SuspendedGameName,
                SuspendedPlatform = _state.SuspendedPlatform,
                SuspendedPid = _state.SuspendedPid,
                SuspendedAt = _state.SuspendedAt,
                PendingHibernateWake = _state.PendingHibernateWake,
                WaitingUserUnpause = _state.WaitingUserUnpause,
                ActiveAntiCheat = _state.ActiveAntiCheat,
                LastResumeMessage = _state.LastResumeMessage
            };
        }
    }

    public bool IsWaitingUserUnpause
    {
        get { lock (_lock) { return _state.WaitingUserUnpause; } }
    }

    /// <summary>
    /// Instantly freezes the target game process (0% CPU, instant pause even in games without a pause button).
    /// Automatically blocked if a kernel anti-cheat is detected.
    /// </summary>
    public (bool Ok, string Message, QuickResumeStateDto Status) SuspendGame(
        int? pid,
        string? gameId,
        string? gameName,
        string? platform,
        bool silentForHibernate = false)
    {
        var ac = DetectActiveAntiCheat();
        if (!string.IsNullOrWhiteSpace(ac))
        {
            return (false,
                $"🛡️ Proteção Anti-Cheat: '{ac}' detectado — congelamento de processo bloqueado por segurança!",
                GetStatus());
        }

        if (pid is not int targetPid || targetPid <= 4 || targetPid == Environment.ProcessId)
        {
            return (false, "Nenhum processo de jogo elegível em execução para congelar.", GetStatus());
        }

        lock (_lock)
        {
            PruneDeadSuspendedPidsLocked();
            if (_state.GameSuspended && _suspendedPids.Contains(targetPid))
                return (true, $"{gameName ?? "Jogo"} já está congelado (0% CPU).", GetStatus());

            // Suspend target PID safely
            if (!TryNtSuspend(targetPid))
            {
                return (false,
                    $"Não foi possível pausar o processo de {gameName ?? "jogo"} (pode exigir privilégios elevados ou proteção DRM).",
                    GetStatus());
            }

            _suspendedPids.Clear();
            _suspendedPids.Add(targetPid);
            _state.GameSuspended = true;
            _state.SuspendedGameId = gameId;
            _state.SuspendedGameName = string.IsNullOrWhiteSpace(gameName) ? "Jogo" : gameName.Trim();
            _state.SuspendedPlatform = platform ?? "PC";
            _state.SuspendedPid = targetPid;
            _state.SuspendedAt = DateTimeOffset.UtcNow.ToUnixTimeMilliseconds();
            _state.LastResumeMessage = null;
            SaveLocked();

            return (true,
                silentForHibernate
                    ? $"{_state.SuspendedGameName} preparado para Hibernação Quick Resume."
                    : $"⏸ {_state.SuspendedGameName} congelado (0% CPU)! Clique em 'Retomar' quando quiser voltar no exato frame.",
                GetStatus());
        }
    }

    /// <summary>
    /// Unfreezes any suspended game process instantly and clears suspended state.
    /// </summary>
    public (bool Ok, string Message, QuickResumeStateDto Status) ResumeGame()
    {
        lock (_lock)
        {
            var gameName = _state.SuspendedGameName ?? "Jogo";
            bool hadAny = _state.GameSuspended || _suspendedPids.Count > 0;
            int resumed = 0;

            foreach (var pid in _suspendedPids.ToList())
            {
                if (TryNtResume(pid)) resumed++;
            }
            if (resumed == 0 && _state.SuspendedPid > 4 && !_suspendedPids.Contains(_state.SuspendedPid))
            {
                if (TryNtResume(_state.SuspendedPid)) resumed++;
            }

            _suspendedPids.Clear();
            _state.GameSuspended = false;
            _state.SuspendedPid = 0;
            _state.SuspendedAt = 0;
            _state.PendingHibernateWake = false;
            _state.WaitingUserUnpause = false;
            SaveLocked();

            if (!hadAny)
                return (false, "Nenhum jogo congelado no momento.", GetStatus());

            var msg = resumed > 0
                ? $"▶ {gameName} retomado instantaneamente!"
                : $"O processo de {gameName} já havia sido encerrado.";
            _state.LastResumeMessage = msg;
            return (resumed > 0, msg, GetStatus());
        }
    }

    /// <summary>
    /// Executes Hybrid Quick Resume S4 Hibernation:
    /// 1. Verifies Windows Hibernation (S4) is enabled
    /// 2. Checkpoints playtime/state
    /// 3. Safely freezes single-player game (skipped automatically if Anti-Cheat is active)
    /// 4. Triggers Windows S4 Hibernate (0% battery drain, RAM + GPU preserved on SSD!)
    /// </summary>
    public (bool Ok, bool NeedEnableHibernate, string Message, QuickResumeStateDto Status) TriggerHibernateQuickResume(
        RunningGameInfo running,
        Action? beforeHibernateCheckpoint = null)
    {
        if (!IsHibernationEnabled())
        {
            return (false, true,
                "A Hibernação (S4) do Windows está desativada neste PC. Clique em 'Ativar Hibernação' para habilitar o Quick Resume com 0% de gasto de bateria!",
                GetStatus());
        }

        try { beforeHibernateCheckpoint?.Invoke(); } catch { }

        bool frozeBeforeSleep = false;
        string? ac = DetectActiveAntiCheat();

        lock (_lock)
        {
            _state.PendingHibernateWake = true;
            if (running.Running)
            {
                _state.SuspendedGameId = running.GameId;
                _state.SuspendedGameName = running.Name;
                _state.SuspendedPlatform = running.Platform;
                _state.SuspendedPid = running.Pid ?? 0;
            }
            SaveLocked();
        }

        if (running.Running && running.Pid is int pid && pid > 4 && string.IsNullOrWhiteSpace(ac))
        {
            var (sOk, _, _) = SuspendGame(pid, running.GameId, running.Name, running.Platform, silentForHibernate: true);
            if (sOk)
            {
                frozeBeforeSleep = true;
                Thread.Sleep(320); // allow GPU command queue & audio buffer to settle cleanly before S4
            }
        }

        try
        {
            bool ok = Application.SetSuspendState(PowerState.Hibernate, force: false, disableWakeEvent: false);
            if (!ok)
            {
                if (frozeBeforeSleep) ResumeGame();
                return (false, false, "O Windows recusou o pedido de hibernação (verifique energia/espaço em disco).", GetStatus());
            }

            var detail = running.Running
                ? (frozeBeforeSleep
                    ? $"⚡ Quick Resume ativado para {running.Name} (Hibernação S4 · 0% bateria)!"
                    : $"⚡ Hibernação S4 ativada para {running.Name} (modo seguro Anti-Cheat)!")
                : "⚡ Hibernação S4 do Windows iniciada (0% bateria)!";
            return (true, false, detail, GetStatus());
        }
        catch (Exception ex)
        {
            if (frozeBeforeSleep) ResumeGame();
            return (false, false, $"Erro ao hibernar: {ex.Message}", GetStatus());
        }
    }

    /// <summary>
    /// Called automatically when Windows wakes from Hibernate/Sleep (SystemEvents.PowerModeChanged -> Resume).
    /// IMPORTANT: Keeps the suspended game PAUSED until the player's controller reconnects and the player
    /// explicitly confirms unpause — preventing unpaused gameplay while a Bluetooth/wireless gamepad is still off!
    /// </summary>
    public (bool HadQuickResume, bool GameStillAlive, bool StillPaused, string? GameId, string? GameName, string Message, QuickResumeStateDto Status) HandleSystemWake()
    {
        lock (_lock)
        {
            bool had = _state.PendingHibernateWake || _state.GameSuspended;
            var gid = _state.SuspendedGameId;
            var gname = _state.SuspendedGameName;
            int pid = _state.SuspendedPid;

            if (!had)
                return (false, false, false, null, null, "", GetStatus());

            bool alive = (pid > 4 && IsProcessAlive(pid)) || _suspendedPids.Any(IsProcessAlive);
            _state.PendingHibernateWake = false;

            if (alive)
            {
                _state.WaitingUserUnpause = true;
                SaveLocked();
                var msg = _state.GameSuspended
                    ? $"⏸ {gname ?? "Jogo"} mantido em PAUSE — reconecte seu controle e aperte Ⓐ / Start para retomar!"
                    : $"⚡ {gname ?? "Jogo"} pronto — reconecte seu controle e clique para voltar ao jogo!";
                _state.LastResumeMessage = msg;
                return (true, true, _state.GameSuspended, gid, gname, msg, GetStatus());
            }
            else
            {
                _suspendedPids.Clear();
                _state.GameSuspended = false;
                _state.SuspendedPid = 0;
                _state.WaitingUserUnpause = false;
                SaveLocked();
                var msg = !string.IsNullOrWhiteSpace(gname)
                    ? $"O jogo {gname} foi encerrado durante a hibernação — pronto para reabrir em 1 clique!"
                    : "Sistema restaurado da hibernação!";
                _state.LastResumeMessage = msg;
                return (true, false, false, gid, gname, msg, GetStatus());
            }
        }
    }

    /// <summary>
    /// Called ONLY when the player explicitly confirms unpause after wake (once controller is reconnected or via keyboard/mouse).
    /// </summary>
    public (bool Ok, string Message, QuickResumeStateDto Status) ConfirmUserUnpause()
    {
        lock (_lock)
        {
            _state.WaitingUserUnpause = false;
            _state.PendingHibernateWake = false;
            if (_state.GameSuspended || _suspendedPids.Count > 0)
            {
                return ResumeGame();
            }
            var gname = _state.SuspendedGameName ?? "Jogo";
            bool alive = _state.SuspendedPid > 4 && IsProcessAlive(_state.SuspendedPid);
            SaveLocked();
            return (alive, alive ? $"▶ Voltando para {gname}!" : $"{gname} já foi encerrado.", GetStatus());
        }
    }

    /// <summary>
    /// Safety guarantee: ALWAYS unfreezes any suspended game before LumeStation exits so no zombie process remains!
    /// </summary>
    public void ResumeOnExit()
    {
        try
        {
            if (_state.GameSuspended || _suspendedPids.Count > 0)
                ResumeGame();
        }
        catch { }
    }

    public static (bool Ok, string Message) EnableHibernationElevated()
    {
        try
        {
            using var p = Process.Start(new ProcessStartInfo
            {
                FileName = "powercfg.exe",
                Arguments = "/hibernate on",
                UseShellExecute = true,
                Verb = "runas",
                WindowStyle = ProcessWindowStyle.Hidden
            });
            p?.WaitForExit(10_000);
            bool nowOn = IsHibernationEnabled();
            return nowOn
                ? (true, "Hibernação (S4) ativada com sucesso! O Quick Resume com 0% de bateria já está pronto para uso.")
                : (false, "Comando executado, mas o Windows ainda reporta Hibernação desativada (verifique espaço livre em C:).");
        }
        catch (Exception ex)
        {
            return (false, $"Não foi possível ativar a Hibernação (permissão negada ou cancelada): {ex.Message}");
        }
    }

    private void PruneDeadSuspendedPidsLocked()
    {
        _suspendedPids.RemoveAll(pid => !IsProcessAlive(pid));
        if (_state.GameSuspended && _suspendedPids.Count == 0 && !IsProcessAlive(_state.SuspendedPid))
        {
            _state.GameSuspended = false;
            _state.SuspendedPid = 0;
            SaveLocked();
        }
    }

    private static bool IsProcessAlive(int pid)
    {
        if (pid <= 4) return false;
        try
        {
            using var p = Process.GetProcessById(pid);
            return !p.HasExited;
        }
        catch { return false; }
    }

    private static bool TryNtSuspend(int pid)
    {
        IntPtr h = IntPtr.Zero;
        try
        {
            h = OpenProcess(PROCESS_SUSPEND_RESUME, false, pid);
            if (h == IntPtr.Zero) return false;
            return NtSuspendProcess(h) == 0;
        }
        catch { return false; }
        finally { if (h != IntPtr.Zero) CloseHandle(h); }
    }

    private static bool TryNtResume(int pid)
    {
        IntPtr h = IntPtr.Zero;
        try
        {
            h = OpenProcess(PROCESS_SUSPEND_RESUME, false, pid);
            if (h == IntPtr.Zero) return false;
            return NtResumeProcess(h) == 0;
        }
        catch { return false; }
        finally { if (h != IntPtr.Zero) CloseHandle(h); }
    }

    private void LoadPersistedState()
    {
        try
        {
            if (File.Exists(StatePath))
            {
                var loaded = JsonSerializer.Deserialize<QuickResumeStateDto>(File.ReadAllText(StatePath), JsonOpts);
                if (loaded != null) _state = loaded;
            }
        }
        catch { }
    }

    private void SaveLocked()
    {
        try
        {
            Directory.CreateDirectory(Path.GetDirectoryName(StatePath)!);
            File.WriteAllText(StatePath, JsonSerializer.Serialize(_state, JsonOpts));
        }
        catch { }
    }
}
