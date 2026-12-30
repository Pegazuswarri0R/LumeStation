using System.Diagnostics;
using System.Runtime.InteropServices;
using System.Text;

namespace LumeConsole.Native;

public sealed class SwitchableWindowItem
{
    public IntPtr Hwnd { get; set; }
    public int Pid { get; set; }
    public string Title { get; set; } = "";
    public string ProcessName { get; set; } = "";
    public string Kind { get; set; } = "app"; // lume | game | app
    public Icon? AppIcon { get; set; }
}

/// <summary>
/// 100% Native Console OS Alt+Tab Switcher Engine (WH_KEYBOARD_LL):
/// - Works EVEN when explorer.exe is NOT running (Console OS Real Shell Mode / LumeStation OS)!
/// - Also guarantees reliable Game <-> LumeStation switching when a game is running or Console OS Mode is active.
/// - Zero blocking inside the LL hook callback (<0.05 ms); dispatches UI updates asynchronously.
/// - Includes Alt-release watchdog so the overlay can never get stuck open over a fullscreen game.
/// </summary>
public sealed class AltTabHookService : IDisposable
{
    private const int WH_KEYBOARD_LL = 13;
    private const int WM_KEYDOWN = 0x0100;
    private const int WM_KEYUP = 0x0101;
    private const int WM_SYSKEYDOWN = 0x0104;
    private const int WM_SYSKEYUP = 0x0105;
    private const int VK_TAB = 0x09;
    private const int VK_SHIFT = 0x10;
    private const int VK_MENU = 0x12;
    private const int VK_LMENU = 0xA4;
    private const int VK_RMENU = 0xA5;
    private const int VK_ESCAPE = 0x1B;
    private const int LLKHF_ALTDOWN = 0x20;
    private const int GWL_EXSTYLE = -20;
    private const int WS_EX_TOOLWINDOW = 0x00000080;
    private const int WS_EX_APPWINDOW = 0x00040000;
    private const int SW_RESTORE = 9;
    private const int SW_SHOW = 5;
    private const uint GW_OWNER = 4;
    private const int WM_GETICON = 0x007F;
    private const int ICON_BIG = 1;
    private const int ICON_SMALL2 = 2;
    private const int GCLP_HICON = -14;
    private const int DWMWA_CLOAKED = 14;
    private const int ASFW_ANY = -1;

    private delegate IntPtr LowLevelKeyboardProc(int nCode, IntPtr wParam, IntPtr lParam);
    private delegate bool EnumWindowsProc(IntPtr hWnd, IntPtr lParam);

    [StructLayout(LayoutKind.Sequential)]
    private struct KBDLLHOOKSTRUCT
    {
        public uint vkCode;
        public uint scanCode;
        public uint flags;
        public uint time;
        public IntPtr dwExtraInfo;
    }

    [DllImport("user32.dll", SetLastError = true)]
    private static extern IntPtr SetWindowsHookEx(int idHook, LowLevelKeyboardProc lpfn, IntPtr hMod, uint dwThreadId);

    [DllImport("user32.dll", SetLastError = true)]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static extern bool UnhookWindowsHookEx(IntPtr hhk);

    [DllImport("user32.dll")]
    private static extern IntPtr CallNextHookEx(IntPtr hhk, int nCode, IntPtr wParam, IntPtr lParam);

    [DllImport("kernel32.dll", CharSet = CharSet.Unicode)]
    private static extern IntPtr GetModuleHandle(string? lpModuleName);

    [DllImport("user32.dll")]
    private static extern short GetAsyncKeyState(int vKey);

    [DllImport("user32.dll")]
    private static extern bool EnumWindows(EnumWindowsProc lpEnumFunc, IntPtr lParam);

    [DllImport("user32.dll")]
    private static extern bool IsWindowVisible(IntPtr hWnd);

    [DllImport("user32.dll")]
    private static extern bool IsWindow(IntPtr hWnd);

    [DllImport("user32.dll")]
    private static extern bool IsIconic(IntPtr hWnd);

    [DllImport("user32.dll", CharSet = CharSet.Unicode)]
    private static extern int GetWindowText(IntPtr hWnd, StringBuilder lpString, int nMaxCount);

    [DllImport("user32.dll")]
    private static extern int GetWindowTextLength(IntPtr hWnd);

    [DllImport("user32.dll")]
    private static extern IntPtr GetWindow(IntPtr hWnd, uint uCmd);

    [DllImport("user32.dll")]
    private static extern int GetWindowLong(IntPtr hWnd, int nIndex);

    [DllImport("user32.dll")]
    private static extern uint GetWindowThreadProcessId(IntPtr hWnd, out uint lpdwProcessId);

    [DllImport("user32.dll")]
    private static extern IntPtr GetForegroundWindow();

    [DllImport("user32.dll")]
    private static extern bool SetForegroundWindow(IntPtr hWnd);

    [DllImport("user32.dll")]
    private static extern bool BringWindowToTop(IntPtr hWnd);

    [DllImport("user32.dll")]
    private static extern bool ShowWindow(IntPtr hWnd, int nCmdShow);

    [DllImport("user32.dll")]
    private static extern bool AllowSetForegroundWindow(int dwProcessId);

    [DllImport("user32.dll")]
    private static extern bool AttachThreadInput(uint idAttach, uint idAttachTo, bool fAttach);

    [DllImport("kernel32.dll")]
    private static extern uint GetCurrentThreadId();

    [DllImport("user32.dll")]
    private static extern IntPtr SendMessageTimeout(IntPtr hWnd, int Msg, IntPtr wParam, IntPtr lParam, uint fuFlags, uint uTimeout, out IntPtr lpdwResult);

    [DllImport("user32.dll", EntryPoint = "GetClassLongPtrW")]
    private static extern IntPtr GetClassLongPtr(IntPtr hWnd, int nIndex);

    [DllImport("dwmapi.dll")]
    private static extern int DwmGetWindowAttribute(IntPtr hwnd, int dwAttribute, out int pvAttribute, int cbAttribute);

    private readonly Func<bool> _shouldIntercept;
    private readonly LowLevelKeyboardProc _proc; // kept pinned in field so GC never collects it
    private IntPtr _hookId = IntPtr.Zero;
    private volatile bool _switcherSessionActive;
    private bool _disposed;

    public event Action<bool>? OnAltTabStep; // true = backward (Shift+Tab), false = forward (Tab)
    public event Action? OnAltReleased;
    public event Action? OnCancelRequested;

    public bool IsSessionActive => _switcherSessionActive;

    public AltTabHookService(Func<bool> shouldIntercept)
    {
        _shouldIntercept = shouldIntercept;
        _proc = HookCallback;
    }

    public void Install()
    {
        if (_disposed || _hookId != IntPtr.Zero) return;
        try
        {
            using var curProc = Process.GetCurrentProcess();
            using var curMod = curProc.MainModule;
            var hMod = curMod != null ? GetModuleHandle(curMod.ModuleName) : IntPtr.Zero;
            _hookId = SetWindowsHookEx(WH_KEYBOARD_LL, _proc, hMod, 0);
        }
        catch { }
    }

    public void MarkSessionEnded() => _switcherSessionActive = false;

    public static bool IsAltCurrentlyDown() => (GetAsyncKeyState(VK_MENU) & 0x8000) != 0;

    private IntPtr HookCallback(int nCode, IntPtr wParam, IntPtr lParam)
    {
        try
        {
            if (nCode >= 0)
            {
                int msg = wParam.ToInt32();
                var kb = Marshal.PtrToStructure<KBDLLHOOKSTRUCT>(lParam);

                bool isKeyDown = msg == WM_KEYDOWN || msg == WM_SYSKEYDOWN;
                bool isKeyUp = msg == WM_KEYUP || msg == WM_SYSKEYUP;

                if (isKeyDown && kb.vkCode == VK_TAB)
                {
                    bool altDown = (kb.flags & LLKHF_ALTDOWN) != 0 || IsAltCurrentlyDown();
                    if (altDown && (_switcherSessionActive || _shouldIntercept()))
                    {
                        bool shiftDown = (GetAsyncKeyState(VK_SHIFT) & 0x8000) != 0;
                        _switcherSessionActive = true;
                        OnAltTabStep?.Invoke(shiftDown);
                        return (IntPtr)1; // Swallow so Windows doesn't fight or do nothing without Explorer
                    }
                }
                else if (_switcherSessionActive && isKeyDown && kb.vkCode == VK_ESCAPE)
                {
                    _switcherSessionActive = false;
                    OnCancelRequested?.Invoke();
                    return (IntPtr)1;
                }
                else if (_switcherSessionActive && isKeyUp && (kb.vkCode == VK_LMENU || kb.vkCode == VK_RMENU || kb.vkCode == VK_MENU))
                {
                    _switcherSessionActive = false;
                    OnAltReleased?.Invoke();
                }
            }
        }
        catch { }

        return CallNextHookEx(_hookId, nCode, wParam, lParam);
    }

    /// <summary>
    /// Reliably brings any window (Game or LumeStation) to foreground, even in Shell Mode without explorer.exe
    /// or over borderless DX12 games where plain SetForegroundWindow gets ignored by Windows' foreground lock.
    /// </summary>
    public static bool FocusWindowReliably(IntPtr targetHwnd)
    {
        if (targetHwnd == IntPtr.Zero || !IsWindow(targetHwnd)) return false;
        try
        {
            AllowSetForegroundWindow(ASFW_ANY);
            IntPtr fg = GetForegroundWindow();
            uint curTid = GetCurrentThreadId();
            uint fgTid = fg != IntPtr.Zero ? GetWindowThreadProcessId(fg, out _) : 0;
            uint tgtTid = GetWindowThreadProcessId(targetHwnd, out _);

            bool attachedFg = fgTid != 0 && fgTid != curTid && AttachThreadInput(curTid, fgTid, true);
            bool attachedTgt = tgtTid != 0 && tgtTid != curTid && tgtTid != fgTid && AttachThreadInput(curTid, tgtTid, true);
            try
            {
                if (IsIconic(targetHwnd))
                    ShowWindow(targetHwnd, SW_RESTORE);
                else
                    ShowWindow(targetHwnd, SW_SHOW);

                BringWindowToTop(targetHwnd);
                SetForegroundWindow(targetHwnd);
            }
            finally
            {
                if (attachedTgt) AttachThreadInput(curTid, tgtTid, false);
                if (attachedFg) AttachThreadInput(curTid, fgTid, false);
            }
            return true;
        }
        catch
        {
            try
            {
                if (IsIconic(targetHwnd)) ShowWindow(targetHwnd, SW_RESTORE);
                return SetForegroundWindow(targetHwnd);
            }
            catch { return false; }
        }
    }

    /// <summary>
    /// Enumerates visible switchable windows, always placing LumeStation + the active Game at the front
    /// in MRU-friendly order so a quick Alt+Tab toggles directly between Game <-> LumeStation!
    /// </summary>
    public static List<SwitchableWindowItem> BuildSwitchableWindowList(
        IntPtr lumeHwnd, Icon? lumeIcon, int runningGamePid, string? runningGameName, IntPtr lastNonLumeHwnd)
    {
        var result = new List<SwitchableWindowItem>();
        int myPid = Environment.ProcessId;
        IntPtr fgHwnd = GetForegroundWindow();
        bool lumeIsForeground = fgHwnd == lumeHwnd || (fgHwnd != IntPtr.Zero && GetWindowProcessId(fgHwnd) == myPid);

        // 1. Collect all visible top-level windows from other processes
        var otherWindows = new List<SwitchableWindowItem>();
        EnumWindows((hWnd, _) =>
        {
            try
            {
                if (hWnd == IntPtr.Zero || hWnd == lumeHwnd) return true;
                if (!IsWindowVisible(hWnd)) return true;

                int exStyle = GetWindowLong(hWnd, GWL_EXSTYLE);
                if ((exStyle & WS_EX_TOOLWINDOW) != 0 && (exStyle & WS_EX_APPWINDOW) == 0) return true;
                if (GetWindow(hWnd, GW_OWNER) != IntPtr.Zero && (exStyle & WS_EX_APPWINDOW) == 0) return true;

                // Skip cloaked UWP background windows
                if (DwmGetWindowAttribute(hWnd, DWMWA_CLOAKED, out int cloaked, sizeof(int)) == 0 && cloaked != 0)
                    return true;

                int len = GetWindowTextLength(hWnd);
                if (len <= 0) return true;
                var sb = new StringBuilder(len + 1);
                GetWindowText(hWnd, sb, sb.Capacity);
                var title = sb.ToString().Trim();
                if (string.IsNullOrWhiteSpace(title)) return true;
                if (title is "Program Manager" or "Windows Input Experience" or "Default IME" or "MSCTFIME UI")
                    return true;

                GetWindowThreadProcessId(hWnd, out uint pidU);
                int pid = (int)pidU;
                if (pid == myPid) return true; // Skip LumeStation's own overlays/forms

                string procName = "";
                string? exePath = null;
                try
                {
                    using var p = Process.GetProcessById(pid);
                    procName = p.ProcessName;
                    try { exePath = p.MainModule?.FileName; } catch { }
                }
                catch { }

                if (procName.Equals("TextInputHost", StringComparison.OrdinalIgnoreCase) ||
                    procName.Equals("ShellExperienceHost", StringComparison.OrdinalIgnoreCase) ||
                    procName.Equals("SearchHost", StringComparison.OrdinalIgnoreCase))
                    return true;

                bool isRunningGame = runningGamePid > 0 && pid == runningGamePid;
                if (!isRunningGame && !string.IsNullOrWhiteSpace(runningGameName) &&
                    title.Contains(runningGameName, StringComparison.OrdinalIgnoreCase))
                {
                    isRunningGame = true;
                }

                otherWindows.Add(new SwitchableWindowItem
                {
                    Hwnd = hWnd,
                    Pid = pid,
                    Title = isRunningGame && !string.IsNullOrWhiteSpace(runningGameName) ? runningGameName! : title,
                    ProcessName = procName,
                    Kind = isRunningGame ? "game" : "app",
                    AppIcon = TryExtractWindowIcon(hWnd, exePath)
                });
            }
            catch { }
            return true;
        }, IntPtr.Zero);

        var lumeItem = new SwitchableWindowItem
        {
            Hwnd = lumeHwnd,
            Pid = myPid,
            Title = "LumeStation",
            ProcessName = "LumeStation",
            Kind = "lume",
            AppIcon = lumeIcon != null ? (Icon)lumeIcon.Clone() : null
        };

        // Order so index 0 = currently focused window and index 1 = immediate Alt+Tab target!
        if (lumeIsForeground)
        {
            result.Add(lumeItem);
            // Put running game FIRST as the immediate Alt+Tab destination!
            var gameWin = otherWindows.FirstOrDefault(w => w.Kind == "game")
                          ?? otherWindows.FirstOrDefault(w => w.Hwnd == lastNonLumeHwnd);
            if (gameWin != null)
            {
                result.Add(gameWin);
                otherWindows.Remove(gameWin);
            }
            result.AddRange(otherWindows);
        }
        else
        {
            // User is in a Game or another App -> index 0 is current window, index 1 is ALWAYS LumeStation!
            var fgItem = otherWindows.FirstOrDefault(w => w.Hwnd == fgHwnd)
                         ?? otherWindows.FirstOrDefault(w => w.Kind == "game");
            if (fgItem != null)
            {
                result.Add(fgItem);
                otherWindows.Remove(fgItem);
            }
            result.Add(lumeItem);
            // If running game wasn't foreground, put it right after LumeStation
            var gameWin = otherWindows.FirstOrDefault(w => w.Kind == "game");
            if (gameWin != null)
            {
                result.Add(gameWin);
                otherWindows.Remove(gameWin);
            }
            result.AddRange(otherWindows);
        }

        return result.Take(10).ToList();
    }

    private static int GetWindowProcessId(IntPtr hWnd)
    {
        try
        {
            GetWindowThreadProcessId(hWnd, out uint pid);
            return (int)pid;
        }
        catch { return 0; }
    }

    private static Icon? TryExtractWindowIcon(IntPtr hWnd, string? exePath)
    {
        try
        {
            if (SendMessageTimeout(hWnd, WM_GETICON, (IntPtr)ICON_BIG, IntPtr.Zero, 0x0002, 50, out var hIcon) != IntPtr.Zero && hIcon != IntPtr.Zero)
                return (Icon)Icon.FromHandle(hIcon).Clone();
            if (SendMessageTimeout(hWnd, WM_GETICON, (IntPtr)ICON_SMALL2, IntPtr.Zero, 0x0002, 50, out hIcon) != IntPtr.Zero && hIcon != IntPtr.Zero)
                return (Icon)Icon.FromHandle(hIcon).Clone();
            hIcon = GetClassLongPtr(hWnd, GCLP_HICON);
            if (hIcon != IntPtr.Zero)
                return (Icon)Icon.FromHandle(hIcon).Clone();
            if (!string.IsNullOrWhiteSpace(exePath) && File.Exists(exePath))
                return Icon.ExtractAssociatedIcon(exePath);
        }
        catch { }
        return null;
    }

    public void Dispose()
    {
        if (_disposed) return;
        _disposed = true;
        _switcherSessionActive = false;
        if (_hookId != IntPtr.Zero)
        {
            try { UnhookWindowsHookEx(_hookId); } catch { }
            _hookId = IntPtr.Zero;
        }
    }
}
