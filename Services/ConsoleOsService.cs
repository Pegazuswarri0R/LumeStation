using System.Diagnostics;
using System.Runtime.InteropServices;
using Microsoft.Win32;

namespace LumeConsole.Services;

public sealed class ConsoleOsStatusDto
{
    public bool Enabled { get; set; }
    public bool StartWithWindows { get; set; }
    public bool ShellReplaceEnabled { get; set; }
    public bool ShellBootChooser { get; set; } = true;
    public bool AutoGameModeOnBoot { get; set; }
    public bool ReturnToLumeOnGameExit { get; set; }
    public bool LaunchedInConsoleOsArg { get; set; }
    public bool LaunchedInShellMode { get; set; }
    public bool LaunchedOneShotShell { get; set; }
    public bool ExplorerRunning { get; set; }
    public string EmergencyDesktopShortcut { get; set; } = "Ctrl + Alt + Shift + D";
}

/// <summary>
/// Manages LumeStation's "Console OS" Total-Focus & True Shell Replacement (Steam Deck style):
/// - Safe Windows startup registration (HKCU\...\Run, zero UAC required) with --console-os
/// - Optional True Shell Mode (HKCU\...\Winlogon\Shell — user-only, zero HKLM edits!) booting straight into LumeStation without Explorer
/// - Triple Anti-Black-Screen protection (auto-launches explorer.exe on desktop switch, exit, or fatal crash)
/// - Native Power Menu actions (Sleep, Restart, Shutdown) and quick Windows Settings (Wi-Fi, Bluetooth, Sound, Display)
/// </summary>
public sealed class ConsoleOsService
{
    private const string RunKeyPath = @"Software\Microsoft\Windows\CurrentVersion\Run";
    private const string RunValueName = "LumeStation";
    private const string WinlogonKeyPath = @"Software\Microsoft\Windows NT\CurrentVersion\Winlogon";
    private const string ShellValueName = "Shell";

    [DllImport("user32.dll", CharSet = CharSet.Unicode)]
    private static extern IntPtr FindWindow(string? lpClassName, string? lpWindowName);

    public bool LaunchedWithConsoleOsFlag { get; }
    public bool LaunchedInShellMode { get; }
    public bool LaunchedOneShotShell { get; }

    public ConsoleOsService(bool launchedWithConsoleOsFlag, bool launchedInShellMode = false, bool launchedOneShotShell = false)
    {
        LaunchedWithConsoleOsFlag = launchedWithConsoleOsFlag;
        LaunchedInShellMode = launchedInShellMode;
        LaunchedOneShotShell = launchedOneShotShell;
    }

    /// <summary>
    /// Called immediately at the top of Program.Main when booted via --one-shot-shell.
    /// Removes the temporary HKCU Winlogon Shell entry on the very first millisecond of boot
    /// so the current session stays pure Console OS (zero explorer.exe), while the next boot
    /// is 100% guaranteed to return to the normal Windows Desktop — even after a power outage!
    /// </summary>
    public static void ConsumeOneShotShellFlagStatic()
    {
        try
        {
            using var key = Registry.CurrentUser.OpenSubKey(WinlogonKeyPath, writable: true);
            var val = key?.GetValue(ShellValueName) as string;
            if (!string.IsNullOrWhiteSpace(val) &&
                val.Contains("--one-shot-shell", StringComparison.OrdinalIgnoreCase))
            {
                key!.DeleteValue(ShellValueName, throwOnMissingValue: false);
            }
        }
        catch { }
    }

    /// <summary>
    /// Schedules a single-session Console OS reboot (zero explorer.exe on next login only)
    /// without permanently changing Windows startup for other family/work sessions.
    /// </summary>
    public static (bool Ok, string Message) RebootIntoOneShotConsoleOs()
    {
        try
        {
            var exe = Environment.ProcessPath ?? Process.GetCurrentProcess().MainModule?.FileName ?? "";
            if (string.IsNullOrWhiteSpace(exe) || !File.Exists(exe))
                return (false, "Não foi possível localizar o executável do LumeStation.");

            using var key = Registry.CurrentUser.CreateSubKey(WinlogonKeyPath, writable: true);
            if (key == null)
                return (false, "Não foi possível acessar a chave Winlogon do usuário.");

            key.SetValue(ShellValueName, $"\"{exe}\" --console-os --shell-mode --one-shot-shell", RegistryValueKind.String);

            Process.Start(new ProcessStartInfo
            {
                FileName = "shutdown.exe",
                Arguments = "/r /t 0",
                UseShellExecute = false,
                CreateNoWindow = true
            });
            return (true, "Reiniciando em Modo Console OS (sessão única)... No próximo boot o Windows voltará normal!");
        }
        catch (Exception ex)
        {
            return (false, $"Erro ao reiniciar em Modo Console OS: {ex.Message}");
        }
    }

    public bool IsStartWithWindowsRegistered()
    {
        try
        {
            using var key = Registry.CurrentUser.OpenSubKey(RunKeyPath, writable: false);
            var val = key?.GetValue(RunValueName) as string;
            return !string.IsNullOrWhiteSpace(val);
        }
        catch { return false; }
    }

    public bool IsShellReplacementRegistered()
    {
        try
        {
            using var key = Registry.CurrentUser.OpenSubKey(WinlogonKeyPath, writable: false);
            var val = key?.GetValue(ShellValueName) as string;
            return !string.IsNullOrWhiteSpace(val) &&
                   val.Contains("LumeStation", StringComparison.OrdinalIgnoreCase);
        }
        catch { return false; }
    }

    public (bool Ok, string Message) SetStartWithWindows(bool enabled, bool consoleOsArg)
    {
        try
        {
            using var key = Registry.CurrentUser.CreateSubKey(RunKeyPath, writable: true);
            if (key == null) return (false, "Não foi possível acessar a inicialização do usuário no Registro.");

            if (enabled)
            {
                var exe = Environment.ProcessPath ?? Process.GetCurrentProcess().MainModule?.FileName ?? "";
                if (string.IsNullOrWhiteSpace(exe))
                    return (false, "Não foi possível localizar o executável do LumeStation.");
                var flag = consoleOsArg ? " --console-os" : "";
                key.SetValue(RunValueName, $"\"{exe}\"{flag}", RegistryValueKind.String);
                return (true, consoleOsArg
                    ? "LumeStation configurado para iniciar direto em Modo Console OS com o Windows!"
                    : "LumeStation configurado para iniciar automaticamente com o Windows!");
            }
            else
            {
                if (key.GetValue(RunValueName) != null)
                    key.DeleteValue(RunValueName, throwOnMissingValue: false);
                return (true, "Inicialização automática com o Windows desativada.");
            }
        }
        catch (Exception ex)
        {
            return (false, $"Erro ao atualizar inicialização do Windows: {ex.Message}");
        }
    }

    /// <summary>
    /// Configures user-scoped Windows Shell replacement (HKCU\...\Winlogon\Shell).
    /// Safe: only affects the current Windows user account (never HKLM) and auto-restores explorer.exe on exit or Desktop switch.
    /// </summary>
    public (bool Ok, string Message) SetShellReplacement(bool enabled)
    {
        try
        {
            using var key = Registry.CurrentUser.CreateSubKey(WinlogonKeyPath, writable: true);
            if (key == null) return (false, "Não foi possível acessar a chave Winlogon do usuário.");

            if (enabled)
            {
                var exe = Environment.ProcessPath ?? Process.GetCurrentProcess().MainModule?.FileName ?? "";
                if (string.IsNullOrWhiteSpace(exe) || !File.Exists(exe))
                    return (false, "Não foi possível localizar o executável do LumeStation.");

                key.SetValue(ShellValueName, $"\"{exe}\" --console-os --shell-mode", RegistryValueKind.String);
                // Clear HKCU Run key so Windows doesn't spawn LumeStation twice when Shell mode is active
                try
                {
                    using var runKey = Registry.CurrentUser.OpenSubKey(RunKeyPath, writable: true);
                    if (runKey?.GetValue(RunValueName) != null)
                        runKey.DeleteValue(RunValueName, throwOnMissingValue: false);
                }
                catch { }

                return (true, "Modo Console OS Real (Shell) ativado! No próximo login do Windows o PC abrirá direto no LumeStation (use 'Ir para o Windows' ou Ctrl+Alt+Shift+D quando quiser o Desktop).");
            }
            else
            {
                if (key.GetValue(ShellValueName) != null)
                    key.DeleteValue(ShellValueName, throwOnMissingValue: false);
                return (true, "Modo Shell Real desativado! O Windows voltará a carregar a Área de Trabalho normalmente no próximo boot.");
            }
        }
        catch (Exception ex)
        {
            return (false, $"Erro ao alterar Modo Shell do Windows: {ex.Message}");
        }
    }

    public ConsoleOsStatusDto BuildStatus(LumePrefs prefs)
    {
        bool reg = IsStartWithWindowsRegistered();
        bool shellReg = IsShellReplacementRegistered();
        if (prefs.StartWithWindows != reg) prefs.StartWithWindows = reg;
        if (prefs.ShellReplaceMode != shellReg) prefs.ShellReplaceMode = shellReg;

        return new ConsoleOsStatusDto
        {
            Enabled = prefs.ConsoleOsMode,
            StartWithWindows = reg,
            ShellReplaceEnabled = shellReg,
            ShellBootChooser = prefs.ShellBootChooser,
            AutoGameModeOnBoot = prefs.AutoGameModeOnBoot,
            ReturnToLumeOnGameExit = prefs.ReturnToLumeOnGameExit,
            LaunchedInConsoleOsArg = LaunchedWithConsoleOsFlag,
            LaunchedInShellMode = LaunchedInShellMode,
            LaunchedOneShotShell = LaunchedOneShotShell,
            ExplorerRunning = IsDesktopShellRunning()
        };
    }

    /// <summary>
    /// Returns true only when the real Windows Desktop Shell (Taskbar / Shell_TrayWnd) is active,
    /// not merely a standalone File Explorer window.
    /// </summary>
    public static bool IsDesktopShellRunning()
    {
        try { return FindWindow("Shell_TrayWnd", null) != IntPtr.Zero; }
        catch { return IsExplorerRunning(); }
    }

    public static bool IsExplorerRunning()
    {
        try
        {
            if (FindWindow("Shell_TrayWnd", null) != IntPtr.Zero) return true;
            var procs = Process.GetProcessesByName("explorer");
            bool running = procs.Length > 0;
            foreach (var p in procs) p.Dispose();
            return running;
        }
        catch { return true; }
    }

    public static void EnsureExplorerRunningStatic()
    {
        try
        {
            if (IsDesktopShellRunning()) return;

            // On Windows 10/11, if HKCU\...\Winlogon\Shell points to a custom shell (LumeStation),
            // launching explorer.exe directly often opens only a File Explorer folder instead of
            // initializing the Desktop + Taskbar! Temporarily clear HKCU Shell while explorer.exe
            // boots Shell_TrayWnd, then immediately restore it so the next reboot still enters LumeStation.
            string? savedShell = null;
            try
            {
                using var key = Registry.CurrentUser.OpenSubKey(WinlogonKeyPath, writable: true);
                var current = key?.GetValue(ShellValueName) as string;
                if (!string.IsNullOrWhiteSpace(current) &&
                    current.Contains("LumeStation", StringComparison.OrdinalIgnoreCase))
                {
                    savedShell = current;
                    key!.DeleteValue(ShellValueName, throwOnMissingValue: false);
                }
            }
            catch { }

            try
            {
                var winDir = Environment.GetFolderPath(Environment.SpecialFolder.Windows);
                var explorerExe = Path.Combine(winDir, "explorer.exe");
                Process.Start(new ProcessStartInfo
                {
                    FileName = File.Exists(explorerExe) ? explorerExe : "explorer.exe",
                    UseShellExecute = true
                });

                // Wait briefly for Shell_TrayWnd (Taskbar & Desktop) to register before restoring HKCU Shell
                for (int i = 0; i < 24; i++)
                {
                    Thread.Sleep(150);
                    if (FindWindow("Shell_TrayWnd", null) != IntPtr.Zero) break;
                }
            }
            finally
            {
                if (!string.IsNullOrWhiteSpace(savedShell))
                {
                    try
                    {
                        using var key = Registry.CurrentUser.CreateSubKey(WinlogonKeyPath, writable: true);
                        key?.SetValue(ShellValueName, savedShell, RegistryValueKind.String);
                    }
                    catch { }
                }
            }
        }
        catch { }
    }

    public void EnsureExplorerRunningIfNeeded() => EnsureExplorerRunningStatic();

    public static (bool Ok, string Message) OpenWindowsSettings(string page)
    {
        var uri = (page ?? "").Trim().ToLowerInvariant() switch
        {
            "wifi" => "ms-settings:network-wifi",
            "network" => "ms-settings:network-status",
            "bluetooth" => "ms-settings:bluetooth",
            "sound" => "ms-settings:sound",
            "display" => "ms-settings:display",
            "power" => "ms-settings:powersleep",
            _ => "ms-settings:"
        };
        try
        {
            Process.Start(new ProcessStartInfo { FileName = uri, UseShellExecute = true });
            return (true, $"Abrindo configurações ({page})...");
        }
        catch (Exception ex)
        {
            return (false, $"Não foi possível abrir configurações do Windows: {ex.Message}");
        }
    }

    public static (bool Ok, string Message) ExecuteSystemPower(string action)
    {
        try
        {
            switch ((action ?? "").Trim().ToLowerInvariant())
            {
                case "sleep":
                    Application.SetSuspendState(PowerState.Suspend, force: false, disableWakeEvent: false);
                    return (true, "Suspendendo o PC...");
                case "restart":
                    Process.Start(new ProcessStartInfo
                    {
                        FileName = "shutdown.exe",
                        Arguments = "/r /t 0",
                        UseShellExecute = false,
                        CreateNoWindow = true
                    });
                    return (true, "Reiniciando o PC...");
                case "shutdown":
                    Process.Start(new ProcessStartInfo
                    {
                        FileName = "shutdown.exe",
                        Arguments = "/s /t 0",
                        UseShellExecute = false,
                        CreateNoWindow = true
                    });
                    return (true, "Desligando o PC...");
                default:
                    return (false, "Ação de energia desconhecida.");
            }
        }
        catch (Exception ex)
        {
            return (false, $"Erro ao executar ação de energia: {ex.Message}");
        }
    }

    // ─────────────────────────── AUTO MAX NATIVE REFRESH RATE (60Hz -> 120/144/165/180/240Hz) ───────────────────────────
    [StructLayout(LayoutKind.Sequential, CharSet = CharSet.Unicode)]
    private struct DEVMODEW
    {
        [MarshalAs(UnmanagedType.ByValTStr, SizeConst = 32)]
        public string dmDeviceName;
        public ushort dmSpecVersion;
        public ushort dmDriverVersion;
        public ushort dmSize;
        public ushort dmDriverExtra;
        public uint dmFields;
        public int dmPositionX;
        public int dmPositionY;
        public uint dmDisplayOrientation;
        public uint dmDisplayFixedOutput;
        public short dmColor;
        public short dmDuplex;
        public short dmYResolution;
        public short dmTTOption;
        public short dmCollate;
        [MarshalAs(UnmanagedType.ByValTStr, SizeConst = 32)]
        public string dmFormName;
        public ushort dmLogPixels;
        public uint dmBitsPerPel;
        public uint dmPelsWidth;
        public uint dmPelsHeight;
        public uint dmDisplayFlags;
        public uint dmDisplayFrequency;
        public uint dmICMMethod;
        public uint dmICMIntent;
        public uint dmMediaType;
        public uint dmDitherType;
        public uint dmReserved1;
        public uint dmReserved2;
        public uint dmPanningWidth;
        public uint dmPanningHeight;
    }

    [DllImport("user32.dll", CharSet = CharSet.Unicode)]
    private static extern bool EnumDisplaySettingsExW(string? lpszDeviceName, int iModeNum, ref DEVMODEW lpDevMode, uint dwFlags);

    [DllImport("user32.dll", CharSet = CharSet.Unicode)]
    private static extern int ChangeDisplaySettingsExW(string? lpszDeviceName, ref DEVMODEW lpDevMode, IntPtr hwnd, uint dwflags, IntPtr lParam);

    private const int ENUM_CURRENT_SETTINGS = -1;
    private const uint DM_DISPLAYFREQUENCY = 0x00400000;
    private const uint CDS_UPDATEREGISTRY = 0x00000001;
    private const uint CDS_TEST = 0x00000002;
    private const int DISP_CHANGE_SUCCESSFUL = 0;

    /// <summary>
    /// On fresh Windows / LumeStation OS boots, high-refresh monitors (120/144/165/180/240 Hz)
    /// default to 60 Hz until manually changed. When current refresh rate is &lt;= 65 Hz,
    /// safely tests and upgrades the primary display to the highest refresh rate supported at
    /// the exact same native resolution and color depth, persisting it to the Windows Registry.
    /// </summary>
    public static (bool Changed, int OldHz, int NewHz, int Width, int Height) EnsureMaxNativeRefreshRate()
    {
        try
        {
            var cur = new DEVMODEW { dmSize = (ushort)Marshal.SizeOf<DEVMODEW>() };
            if (!EnumDisplaySettingsExW(null, ENUM_CURRENT_SETTINGS, ref cur, 0))
                return (false, 0, 0, 0, 0);

            int curHz = (int)cur.dmDisplayFrequency;
            int w = (int)cur.dmPelsWidth;
            int h = (int)cur.dmPelsHeight;
            if (w <= 0 || h <= 0 || curHz <= 0 || curHz > 65)
                return (false, curHz, curHz, w, h);

            DEVMODEW best = cur;
            int bestHz = curHz;

            for (int modeIdx = 0; modeIdx < 2048; modeIdx++)
            {
                var cand = new DEVMODEW { dmSize = (ushort)Marshal.SizeOf<DEVMODEW>() };
                if (!EnumDisplaySettingsExW(null, modeIdx, ref cand, 0))
                    break;

                if (cand.dmPelsWidth == cur.dmPelsWidth &&
                    cand.dmPelsHeight == cur.dmPelsHeight &&
                    cand.dmBitsPerPel == cur.dmBitsPerPel &&
                    cand.dmDisplayOrientation == cur.dmDisplayOrientation &&
                    (int)cand.dmDisplayFrequency > bestHz &&
                    cand.dmDisplayFrequency <= 540)
                {
                    bestHz = (int)cand.dmDisplayFrequency;
                    best = cand;
                }
            }

            if (bestHz <= curHz)
                return (false, curHz, curHz, w, h);

            best.dmFields = DM_DISPLAYFREQUENCY;
            if (ChangeDisplaySettingsExW(null, ref best, IntPtr.Zero, CDS_TEST, IntPtr.Zero) != DISP_CHANGE_SUCCESSFUL)
                return (false, curHz, curHz, w, h);

            if (ChangeDisplaySettingsExW(null, ref best, IntPtr.Zero, CDS_UPDATEREGISTRY, IntPtr.Zero) == DISP_CHANGE_SUCCESSFUL)
                return (true, curHz, bestHz, w, h);

            return (false, curHz, curHz, w, h);
        }
        catch
        {
            return (false, 0, 0, 0, 0);
        }
    }

    /// <summary>
    /// Inside LumeStation OS (VHDX), detects any shared Recomp/Game AppData folders exported at
    /// &lt;HostDrive&gt;:\LumeSharedAppData\* (e.g., Suspect 8.4 GB native game + saves) and creates
    /// transparent NTFS Directory Junctions in %LOCALAPPDATA%\* with zero disk duplication and
    /// shared saves between Host Windows and LumeStation OS!
    /// </summary>
    public static int SyncSharedHostAppDataJunctions()
    {
        int linked = 0;
        try
        {
            var curRoot = Path.GetPathRoot(Environment.SystemDirectory) ?? @"C:\";
            var localAppData = Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData);
            if (string.IsNullOrWhiteSpace(localAppData) || !Directory.Exists(localAppData))
                return 0;

            foreach (var drv in DriveInfo.GetDrives())
            {
                try
                {
                    if (!drv.IsReady || drv.DriveType != DriveType.Fixed) continue;
                    var root = drv.RootDirectory.FullName;
                    if (root.Equals(curRoot, StringComparison.OrdinalIgnoreCase)) continue;

                    var sharedRoot = Path.Combine(root, "LumeSharedAppData");
                    if (!Directory.Exists(sharedRoot)) continue;

                    foreach (var targetDir in Directory.GetDirectories(sharedRoot))
                    {
                        try
                        {
                            var name = Path.GetFileName(targetDir);
                            if (string.IsNullOrWhiteSpace(name)) continue;
                            var linkPath = Path.Combine(localAppData, name);

                            if (Directory.Exists(linkPath))
                            {
                                var info = new DirectoryInfo(linkPath);
                                bool isReparse = (info.Attributes & FileAttributes.ReparsePoint) != 0;
                                bool isEmpty = !isReparse && !Directory.EnumerateFileSystemEntries(linkPath).Any();
                                if (isReparse)
                                {
                                    // Refresh junction in case host drive letter changed between boots
                                    Directory.Delete(linkPath, recursive: false);
                                }
                                else if (isEmpty)
                                {
                                    Directory.Delete(linkPath, recursive: false);
                                }
                                else
                                {
                                    // Only replace if it only contains tiny launcher init files (< 50 MB) while shared target has the full native install (> 200 MB)
                                    long localSize = 0;
                                    try
                                    {
                                        foreach (var f in Directory.EnumerateFiles(linkPath, "*", SearchOption.AllDirectories))
                                        {
                                            localSize += new FileInfo(f).Length;
                                            if (localSize > 50L * 1024 * 1024) break;
                                        }
                                    }
                                    catch { localSize = long.MaxValue; }
                                    if (localSize < 50L * 1024 * 1024 && File.Exists(Path.Combine(targetDir, "native", "suspect-native.exe")))
                                    {
                                        Directory.Delete(linkPath, recursive: true);
                                    }
                                    else
                                    {
                                        continue;
                                    }
                                }
                            }

                            var psi = new ProcessStartInfo
                            {
                                FileName = "cmd.exe",
                                Arguments = $"/c mklink /J \"{linkPath}\" \"{targetDir}\"",
                                UseShellExecute = false,
                                CreateNoWindow = true
                            };
                            using var p = Process.Start(psi);
                            p?.WaitForExit(4000);
                            if (p != null && p.ExitCode == 0)
                                linked++;
                        }
                        catch { }
                    }
                }
                catch { }
            }
        }
        catch { }
        return linked;
    }
}
