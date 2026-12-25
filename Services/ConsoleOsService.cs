using System.Diagnostics;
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

    public bool LaunchedWithConsoleOsFlag { get; }
    public bool LaunchedInShellMode { get; }

    public ConsoleOsService(bool launchedWithConsoleOsFlag, bool launchedInShellMode = false)
    {
        LaunchedWithConsoleOsFlag = launchedWithConsoleOsFlag;
        LaunchedInShellMode = launchedInShellMode;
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
            ExplorerRunning = IsExplorerRunning()
        };
    }

    public static bool IsExplorerRunning()
    {
        try
        {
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
            if (!IsExplorerRunning())
            {
                var winDir = Environment.GetFolderPath(Environment.SpecialFolder.Windows);
                var explorerExe = Path.Combine(winDir, "explorer.exe");
                Process.Start(new ProcessStartInfo
                {
                    FileName = File.Exists(explorerExe) ? explorerExe : "explorer.exe",
                    UseShellExecute = true
                });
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
