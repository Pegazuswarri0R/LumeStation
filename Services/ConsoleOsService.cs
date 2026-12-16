using System.Diagnostics;
using Microsoft.Win32;

namespace LumeConsole.Services;

public sealed class ConsoleOsStatusDto
{
    public bool Enabled { get; set; }
    public bool StartWithWindows { get; set; }
    public bool AutoGameModeOnBoot { get; set; }
    public bool ReturnToLumeOnGameExit { get; set; }
    public bool LaunchedInConsoleOsArg { get; set; }
    public string EmergencyDesktopShortcut { get; set; } = "Ctrl + Alt + Shift + D";
}

/// <summary>
/// Manages LumeStation's "Console OS" Total-Focus Experience:
/// - Safe Windows startup registration (HKCU Run key, zero UAC required) with --console-os flag
/// - Automatic borderless Big Picture fullscreen focus + optional Auto Game Mode on console start
/// - Automatic return to LumeStation when a game exits
/// - Guaranteed instant emergency return to Windows Desktop
/// </summary>
public sealed class ConsoleOsService
{
    private const string RunKeyPath = @"Software\Microsoft\Windows\CurrentVersion\Run";
    private const string RunValueName = "LumeStation";

    public bool LaunchedWithConsoleOsFlag { get; }

    public ConsoleOsService(bool launchedWithConsoleOsFlag)
    {
        LaunchedWithConsoleOsFlag = launchedWithConsoleOsFlag;
    }

    public bool IsStartWithWindowsRegistered()
    {
        try
        {
            using var key = Registry.CurrentUser.OpenSubKey(RunKeyPath, writable: false);
            var val = key?.GetValue(RunValueName) as string;
            return !string.IsNullOrWhiteSpace(val);
        }
        catch
        {
            return false;
        }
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

    public ConsoleOsStatusDto BuildStatus(LumePrefs prefs)
    {
        bool reg = IsStartWithWindowsRegistered();
        if (prefs.StartWithWindows != reg)
            prefs.StartWithWindows = reg;

        return new ConsoleOsStatusDto
        {
            Enabled = prefs.ConsoleOsMode,
            StartWithWindows = reg,
            AutoGameModeOnBoot = prefs.AutoGameModeOnBoot,
            ReturnToLumeOnGameExit = prefs.ReturnToLumeOnGameExit,
            LaunchedInConsoleOsArg = LaunchedWithConsoleOsFlag
        };
    }

    public void EnsureExplorerRunningIfNeeded()
    {
        try
        {
            var procs = Process.GetProcessesByName("explorer");
            bool running = procs.Length > 0;
            foreach (var p in procs) p.Dispose();
            if (!running)
                Process.Start(new ProcessStartInfo("explorer.exe") { UseShellExecute = true });
        }
        catch { }
    }
}
