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
}
