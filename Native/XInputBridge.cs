using System.Runtime.InteropServices;

namespace LumeConsole.Native;

/// <summary>
/// Direct XInput reader via xinput1_4.dll (including undocumented ordinal 100 XInputGetStateEx
/// to capture the Xbox Guide button even when the console UI does not have focus).
/// </summary>
public sealed class XInputBridge : IDisposable
{
    [StructLayout(LayoutKind.Sequential)]
    private struct XInputGamepad
    {
        public ushort wButtons;
        public byte bLeftTrigger;
        public byte bRightTrigger;
        public short sThumbLX;
        public short sThumbLY;
        public short sThumbRX;
        public short sThumbRY;
    }

    [StructLayout(LayoutKind.Sequential)]
    private struct XInputState
    {
        public uint dwPacketNumber;
        public XInputGamepad Gamepad;
    }

    [StructLayout(LayoutKind.Sequential)]
    private struct XInputBatteryInformation
    {
        public byte BatteryType;
        public byte BatteryLevel;
    }

    [DllImport("xinput1_4.dll", EntryPoint = "#100")]
    private static extern uint XInputGetStateEx(uint dwUserIndex, out XInputState pState);

    [DllImport("xinput1_4.dll", EntryPoint = "XInputGetState")]
    private static extern uint XInputGetStateStd(uint dwUserIndex, out XInputState pState);

    [DllImport("xinput1_4.dll", EntryPoint = "XInputGetBatteryInformation")]
    private static extern uint XInputGetBatteryInformation(uint dwUserIndex, byte devType, out XInputBatteryInformation pBatteryInformation);

    [DllImport("xinput1_4.dll", EntryPoint = "XInputEnable")]
    private static extern void XInputEnable([MarshalAs(UnmanagedType.Bool)] bool enable);

    [DllImport("xinput9_1_0.dll", EntryPoint = "XInputGetState")]
    private static extern uint XInputGetState910(uint dwUserIndex, out XInputState pState);

    [StructLayout(LayoutKind.Sequential)]
    private struct JOYINFOEX
    {
        public int dwSize;
        public int dwFlags;
        public int dwXpos, dwYpos, dwZpos, dwRpos, dwUpos, dwVpos;
        public int dwButtons;
        public int dwButtonNumber;
        public int dwPOV;
        public int dwReserved1, dwReserved2;
    }

    [DllImport("winmm.dll")]
    private static extern uint joyGetPosEx(uint uJoyID, ref JOYINFOEX pji);

    [StructLayout(LayoutKind.Sequential)]
    private struct MOUSEINPUT
    {
        public int dx;
        public int dy;
        public uint mouseData;
        public uint dwFlags;
        public uint time;
        public IntPtr dwExtraInfo;
    }

    [StructLayout(LayoutKind.Explicit)]
    private struct InputUnion
    {
        [FieldOffset(0)] public MOUSEINPUT mi;
        [FieldOffset(0)] private readonly long _pad1;
        [FieldOffset(8)] private readonly long _pad2;
        [FieldOffset(16)] private readonly long _pad3;
        [FieldOffset(24)] private readonly long _pad4;
    }

    [StructLayout(LayoutKind.Sequential)]
    private struct INPUT
    {
        public uint type;
        public InputUnion U;
    }

    [DllImport("user32.dll", SetLastError = true)]
    private static extern uint SendInput(uint nInputs, INPUT[] pInputs, int cbSize);

    private const uint INPUT_MOUSE = 0;
    private const uint MOUSEEVENTF_MOVE = 0x0001;
    private const uint MOUSEEVENTF_LEFTDOWN = 0x0002;
    private const uint MOUSEEVENTF_LEFTUP = 0x0004;
    private const uint MOUSEEVENTF_RIGHTDOWN = 0x0008;
    private const uint MOUSEEVENTF_RIGHTUP = 0x0010;
    private const uint MOUSEEVENTF_WHEEL = 0x0800;

    private const ushort BTN_UP = 0x0001;
    private const ushort BTN_DOWN = 0x0002;
    private const ushort BTN_LEFT = 0x0004;
    private const ushort BTN_RIGHT = 0x0008;
    private const ushort BTN_START = 0x0010;
    private const ushort BTN_BACK = 0x0020;
    private const ushort BTN_LS = 0x0040;
    private const ushort BTN_RS = 0x0080;
    private const ushort BTN_LB = 0x0100;
    private const ushort BTN_RB = 0x0200;
    private const ushort BTN_GUIDE = 0x0400;
    private const ushort BTN_A = 0x1000;
    private const ushort BTN_B = 0x2000;
    private const ushort BTN_X = 0x4000;
    private const ushort BTN_Y = 0x8000;

    private const short StickDeadzone = 12000;
    private const float RightStickDeadzone = 5200f;
    private const byte TriggerClickThreshold = 155;
    private const int RepeatDelayMs = 420;
    private const int RepeatRateMs = 140;

    private static readonly (string Name, ushort Mask)[] NavButtons =
    [
        ("up", BTN_UP),
        ("down", BTN_DOWN),
        ("left", BTN_LEFT),
        ("right", BTN_RIGHT),
        ("lb", BTN_LB),
        ("rb", BTN_RB),
        ("confirm", BTN_A),
        ("cancel", BTN_B),
        ("x", BTN_X),
        ("y", BTN_Y),
        ("menu", BTN_START),
        ("back", BTN_BACK),
    ];

    private readonly CancellationTokenSource _cts = new();
    private readonly Thread _thread;
    private bool _useEx = true;
    private volatile bool _lowPower;
    private volatile bool _overlayNavActive;
    private volatile bool _forceRescan;
    private long _wakeFastPollUntil;

    public void SetLowPowerMode(bool lowPower) => _lowPower = lowPower;
    public void SetOverlayNavActive(bool active) => _overlayNavActive = active;

    /// <summary>
    /// Refreshes Windows XInput enumeration after S4 Hibernate / Sleep wake or WM_DEVICECHANGE
    /// so Bluetooth and USB wireless dongles (Xbox / GameSir / 8BitDo / DualSense) are detected immediately.
    /// </summary>
    public void RefreshAfterWake(bool resetConnectedState = false)
    {
        try { XInputEnable(true); } catch { }
        _lowPower = false;
        _forceRescan = true;
        if (resetConnectedState)
        {
            ConnectedSlot = -1;
        }
        _wakeFastPollUntil = Environment.TickCount64 + 60_000;
    }

    public event Action<string>? OnAction;
    public event Action? OnGuidePressed;
    public event Action? OnQuickComboPressed;
    public event Action? OnQamUpComboPressed;
    public event Action? OnScreenshotComboPressed;
    public event Action? OnRightStickMouseActive;
    public event Action<bool, int, string>? OnConnectionChanged;

    /// <summary>
    /// Guard predicate evaluated before emulating mouse via Right Stick (returns true only when LumeStation is foreground).
    /// </summary>
    public Func<bool>? ShouldEmulateMouse { get; set; }

    public bool IsConnected { get; private set; }
    public int ConnectedSlot { get; private set; } = -1;
    public string BatteryStatus { get; private set; } = "unknown"; // wired | full | medium | low | empty | unknown

    public string ReadBatteryForSlot(int slot)
    {
        if (slot < 0 || slot > 3) return "unknown";
        try
        {
            if (XInputGetBatteryInformation((uint)slot, 0 /* BATTERY_DEVTYPE_GAMEPAD */, out var info) == 0)
            {
                if (info.BatteryType == 1) return "wired";
                if (info.BatteryType == 0) return "unknown";
                return info.BatteryLevel switch
                {
                    0 => "empty",
                    1 => "low",
                    2 => "medium",
                    3 => "full",
                    _ => "unknown"
                };
            }
        }
        catch { }
        return "unknown";
    }

    public XInputBridge()
    {
        _thread = new Thread(PollLoop)
        {
            IsBackground = true,
            Name = "LumeXInputWorker"
        };
    }

    public void Start() => _thread.Start();

    private bool TryRead(out ushort buttons, out XInputGamepad rawPad, out int slot)
    {
        bool wakeWindow = Environment.TickCount64 < _wakeFastPollUntil;
        if (_forceRescan || wakeWindow)
        {
            if (_forceRescan)
            {
                _forceRescan = false;
                try { XInputEnable(true); } catch { }
            }
            for (uint i = 0; i < 4; i++)
            {
                if (TryReadSlot(i, out buttons, out rawPad))
                {
                    slot = (int)i;
                    return true;
                }
            }
            // Fallback: probe xinput9_1_0.dll & winmm joyGetPosEx (helps USB/BT GameSir & DInput adapters right after S4 wake!)
            for (uint i = 0; i < 4; i++)
            {
                if (TryReadSlot910(i, out buttons, out rawPad))
                {
                    slot = (int)i;
                    return true;
                }
            }
            if (TryReadWinMmJoystick(out buttons, out rawPad, out slot))
                return true;

            buttons = 0;
            rawPad = default;
            slot = -1;
            return false;
        }

        // Fast path: if a controller is already connected, poll ONLY its active slot first (avoids 3x USB HID checks)
        if (IsConnected && ConnectedSlot is >= 0 and < 4)
        {
            if (TryReadSlot((uint)ConnectedSlot, out buttons, out rawPad))
            {
                slot = ConnectedSlot;
                return true;
            }
        }

        for (uint i = 0; i < 4; i++)
        {
            if (IsConnected && i == (uint)ConnectedSlot) continue;
            if (TryReadSlot(i, out buttons, out rawPad))
            {
                slot = (int)i;
                return true;
            }
        }

        buttons = 0;
        rawPad = default;
        slot = -1;
        return false;
    }

    private bool TryReadSlot910(uint i, out ushort buttons, out XInputGamepad rawPad)
    {
        try
        {
            if (XInputGetState910(i, out var state) == 0)
            {
                rawPad = state.Gamepad;
                ushort b = state.Gamepad.wButtons;
                if (!_lowPower)
                {
                    if (state.Gamepad.sThumbLY > StickDeadzone) b |= BTN_UP;
                    if (state.Gamepad.sThumbLY < -StickDeadzone) b |= BTN_DOWN;
                    if (state.Gamepad.sThumbLX < -StickDeadzone) b |= BTN_LEFT;
                    if (state.Gamepad.sThumbLX > StickDeadzone) b |= BTN_RIGHT;
                }
                buttons = b;
                return true;
            }
        }
        catch { }
        buttons = 0;
        rawPad = default;
        return false;
    }

    private bool TryReadWinMmJoystick(out ushort buttons, out XInputGamepad rawPad, out int slot)
    {
        try
        {
            for (uint id = 0; id < 4; id++)
            {
                var info = new JOYINFOEX { dwSize = Marshal.SizeOf<JOYINFOEX>(), dwFlags = 0xFF };
                if (joyGetPosEx(id, ref info) == 0)
                {
                    ushort b = 0;
                    if ((info.dwButtons & 0x0001) != 0) b |= BTN_A;
                    if ((info.dwButtons & 0x0002) != 0) b |= BTN_B;
                    if ((info.dwButtons & 0x0004) != 0) b |= BTN_X;
                    if ((info.dwButtons & 0x0008) != 0) b |= BTN_Y;
                    if ((info.dwButtons & 0x0010) != 0) b |= BTN_LB;
                    if ((info.dwButtons & 0x0020) != 0) b |= BTN_RB;
                    if ((info.dwButtons & 0x0040) != 0) b |= BTN_BACK;
                    if ((info.dwButtons & 0x0080) != 0) b |= BTN_START;
                    if (info.dwPOV != 65535)
                    {
                        if (info.dwPOV is >= 31500 or <= 4500) b |= BTN_UP;
                        else if (info.dwPOV is >= 13500 and <= 22500) b |= BTN_DOWN;
                        else if (info.dwPOV is > 4500 and < 13500) b |= BTN_RIGHT;
                        else if (info.dwPOV is > 22500 and < 31500) b |= BTN_LEFT;
                    }
                    rawPad = new XInputGamepad { wButtons = b };
                    buttons = b;
                    slot = (int)id;
                    return true;
                }
            }
        }
        catch { }
        buttons = 0;
        rawPad = default;
        slot = -1;
        return false;
    }

    private bool TryReadSlot(uint i, out ushort buttons, out XInputGamepad rawPad)
    {
        uint res;
        XInputState state;
        if (_useEx)
        {
            try
            {
                res = XInputGetStateEx(i, out state);
            }
            catch
            {
                _useEx = false;
                res = XInputGetStateStd(i, out state);
            }
        }
        else
        {
            res = XInputGetStateStd(i, out state);
        }

        if (res == 0)
        {
            rawPad = state.Gamepad;
            ushort b = state.Gamepad.wButtons;
            if (!_lowPower)
            {
                if (state.Gamepad.sThumbLY > StickDeadzone) b |= BTN_UP;
                if (state.Gamepad.sThumbLY < -StickDeadzone) b |= BTN_DOWN;
                if (state.Gamepad.sThumbLX < -StickDeadzone) b |= BTN_LEFT;
                if (state.Gamepad.sThumbLX > StickDeadzone) b |= BTN_RIGHT;
            }
            buttons = b;
            return true;
        }
        buttons = 0;
        rawPad = default;
        return false;
    }

    private static void SendMouseEvent(uint flags, int dx = 0, int dy = 0, int mouseData = 0)
    {
        var input = new INPUT
        {
            type = INPUT_MOUSE,
            U = new InputUnion
            {
                mi = new MOUSEINPUT
                {
                    dx = dx,
                    dy = dy,
                    mouseData = unchecked((uint)mouseData),
                    dwFlags = flags
                }
            }
        };
        SendInput(1, [input], Marshal.SizeOf<INPUT>());
    }

    private void PollLoop()
    {
        ushort prev = 0;
        long guideDownAt = 0;
        bool comboFired = false;
        bool quickComboFired = false;
        bool qamUpComboFired = false;
        bool screenshotComboFired = false;
        var held = new Dictionary<string, (long Since, long LastRepeat)>();

        long lastBatteryPoll = 0;
        long lastMouseNotify = 0;
        float accumX = 0f;
        float accumY = 0f;
        float accumWheel = 0f;
        bool mouseLeftDown = false;
        bool mouseRightDown = false;

        while (!_cts.IsCancellationRequested)
        {
            bool rightStickActive = false;
            try
            {
                long now = Environment.TickCount64;
                bool connected = TryRead(out ushort buttons, out XInputGamepad rawPad, out int slot);
                bool pollBattery = connected && (now - lastBatteryPoll > 15000 || !IsConnected || slot != ConnectedSlot);
                string bat = BatteryStatus;
                if (!connected) bat = "unknown";
                else if (pollBattery)
                {
                    bat = ReadBatteryForSlot(slot);
                    lastBatteryPoll = now;
                }

                if (connected != IsConnected || slot != ConnectedSlot || bat != BatteryStatus)
                {
                    IsConnected = connected;
                    ConnectedSlot = slot;
                    BatteryStatus = bat;
                    OnConnectionChanged?.Invoke(connected, slot, bat);
                }

                // Guide + RB -> Instant Screenshot to LumeStation Gallery (cancels short Guide release!)
                bool shotNow = (buttons & (BTN_GUIDE | BTN_RB)) == (BTN_GUIDE | BTN_RB);
                if (shotNow && !screenshotComboFired)
                {
                    screenshotComboFired = true;
                    guideDownAt = 0; // prevent Guide release from opening QAM
                    OnScreenshotComboPressed?.Invoke();
                }
                else if (!shotNow)
                {
                    screenshotComboFired = false;
                }

                // Guide button: trigger on short release (< 550ms) so holding doesn't collide with OS actions
                bool guideNow = (buttons & BTN_GUIDE) != 0;
                bool guidePrev = (prev & BTN_GUIDE) != 0;
                if (guideNow && !guidePrev)
                {
                    guideDownAt = now;
                }
                else if (!guideNow && guidePrev && guideDownAt > 0)
                {
                    if (now - guideDownAt < 550)
                        OnGuidePressed?.Invoke();
                    guideDownAt = 0;
                }

                // Fallback combo: Start + Back together -> same as Guide
                bool comboNow = (buttons & (BTN_START | BTN_BACK)) == (BTN_START | BTN_BACK);
                if (comboNow && !comboFired)
                {
                    comboFired = true;
                    OnGuidePressed?.Invoke();
                }
                else if (!comboNow)
                {
                    comboFired = false;
                }

                // Top Quick Access Bar combo: LB + RB + Digital D-Pad Up (strictly uses rawPad.wButtons so left stick never misfires!)
                const ushort QamUpComboMask = BTN_LB | BTN_RB | BTN_UP;
                bool qamUpNow = (rawPad.wButtons & QamUpComboMask) == QamUpComboMask;
                if (qamUpNow && !qamUpComboFired)
                {
                    qamUpComboFired = true;
                    OnQamUpComboPressed?.Invoke();
                }
                else if (!qamUpNow)
                {
                    qamUpComboFired = false;
                }

                // Quick combo: LB + RB + Start (works globally even during games!)
                const ushort QuickComboMask = BTN_LB | BTN_RB | BTN_START;
                bool qComboNow = (buttons & QuickComboMask) == QuickComboMask;
                if (qComboNow && !quickComboFired)
                {
                    quickComboFired = true;
                    OnQuickComboPressed?.Invoke();
                }
                else if (!qComboNow)
                {
                    quickComboFired = false;
                }

                // Right Analog Stick -> Full-Controller Virtual Mouse (ONLY when LumeStation is foreground!)
                bool canMouse = connected && !_lowPower && (ShouldEmulateMouse?.Invoke() ?? false);
                if (canMouse)
                {
                    float rx = rawPad.sThumbRX;
                    float ry = rawPad.sThumbRY;
                    float mag = MathF.Sqrt(rx * rx + ry * ry);
                    bool lsHeld = (rawPad.wButtons & BTN_LS) != 0;

                    if (mag > RightStickDeadzone)
                    {
                        rightStickActive = true;
                        float norm = Math.Clamp((mag - RightStickDeadzone) / (32767f - RightStickDeadzone), 0f, 1f);
                        // Quadratic + linear blend: pixel-precise at small tilts, fast sweep across ultrawide at full tilt
                        float curved = norm * (0.28f + 0.72f * norm);
                        float dirX = rx / mag;
                        float dirY = -ry / mag; // Invert Y for screen coordinates

                        if (lsHeld)
                        {
                            // Hold L3 + Right Stick Up/Down -> Smooth Mouse Wheel Scroll
                            accumWheel += -dirY * curved * 95f;
                            int wheelStep = (int)accumWheel;
                            if (Math.Abs(wheelStep) >= 24)
                            {
                                SendMouseEvent(MOUSEEVENTF_WHEEL, mouseData: wheelStep);
                                accumWheel -= wheelStep;
                            }
                        }
                        else
                        {
                            const float maxSpeedPx = 22.0f; // ~1375 px/s at 60Hz (16ms tick)
                            accumX += dirX * curved * maxSpeedPx;
                            accumY += dirY * curved * maxSpeedPx;
                            int dx = (int)MathF.Truncate(accumX);
                            int dy = (int)MathF.Truncate(accumY);
                            if (dx != 0 || dy != 0)
                            {
                                SendMouseEvent(MOUSEEVENTF_MOVE, dx: dx, dy: dy);
                                accumX -= dx;
                                accumY -= dy;
                            }
                        }

                        if (now - lastMouseNotify >= 220)
                        {
                            lastMouseNotify = now;
                            OnRightStickMouseActive?.Invoke();
                        }
                    }
                    else
                    {
                        accumX = 0f;
                        accumY = 0f;
                        accumWheel = 0f;
                    }

                    // R3 (Right Stick Click) or RT (Right Trigger) -> Left Mouse Click / Hold / Drag
                    bool wantLeft = (rawPad.wButtons & BTN_RS) != 0 || rawPad.bRightTrigger >= TriggerClickThreshold;
                    if (wantLeft && !mouseLeftDown)
                    {
                        mouseLeftDown = true;
                        OnRightStickMouseActive?.Invoke();
                        SendMouseEvent(MOUSEEVENTF_LEFTDOWN);
                    }
                    else if (!wantLeft && mouseLeftDown)
                    {
                        mouseLeftDown = false;
                        SendMouseEvent(MOUSEEVENTF_LEFTUP);
                    }

                    // LT (Left Trigger) -> Right Mouse Click (Context Menu!)
                    bool wantRight = rawPad.bLeftTrigger >= TriggerClickThreshold;
                    if (wantRight && !mouseRightDown)
                    {
                        mouseRightDown = true;
                        OnRightStickMouseActive?.Invoke();
                        SendMouseEvent(MOUSEEVENTF_RIGHTDOWN);
                    }
                    else if (!wantRight && mouseRightDown)
                    {
                        mouseRightDown = false;
                        SendMouseEvent(MOUSEEVENTF_RIGHTUP);
                    }
                }
                else
                {
                    if (mouseLeftDown) { mouseLeftDown = false; SendMouseEvent(MOUSEEVENTF_LEFTUP); }
                    if (mouseRightDown) { mouseRightDown = false; SendMouseEvent(MOUSEEVENTF_RIGHTUP); }
                    accumX = 0f;
                    accumY = 0f;
                    accumWheel = 0f;
                }

                // In low-power mode (gaming/background), ONLY listen for Guide/Combos unless the Top Quick Access Bar is open!
                if (!_lowPower || _overlayNavActive)
                {
                    foreach (var (name, mask) in NavButtons)
                    {
                        bool isDown = (buttons & mask) != 0;
                        bool wasDown = (prev & mask) != 0;

                        if (isDown && !wasDown)
                        {
                            OnAction?.Invoke(name);
                            held[name] = (now, now);
                        }
                        else if (isDown && wasDown && held.TryGetValue(name, out var h))
                        {
                            if (name is "up" or "down" or "left" or "right" or "lb" or "rb")
                            {
                                if (now - h.Since >= RepeatDelayMs && now - h.LastRepeat >= RepeatRateMs)
                                {
                                    OnAction?.Invoke(name);
                                    held[name] = (h.Since, now);
                                }
                            }
                        }
                        else if (!isDown && wasDown)
                        {
                            held.Remove(name);
                        }
                    }
                }
                else
                {
                    held.Clear();
                }

                prev = buttons;
            }
            catch
            {
                // Ignore transient DLL errors and continue polling
            }

            // Adaptive sleep: 120ms during wake controller reconnect window, 650ms disconnected, 180ms gaming, 28ms QAM/nav, 16ms Right Stick mouse
            bool wakeFast = Environment.TickCount64 < _wakeFastPollUntil;
            int sleepMs = !IsConnected ? (wakeFast ? 120 : 650) : (_overlayNavActive ? 28 : (_lowPower ? 180 : (rightStickActive ? 16 : 28)));
            Thread.Sleep(sleepMs);
        }

        if (mouseLeftDown) { try { SendMouseEvent(MOUSEEVENTF_LEFTUP); } catch { } }
        if (mouseRightDown) { try { SendMouseEvent(MOUSEEVENTF_RIGHTUP); } catch { } }
    }

    public void Dispose()
    {
        _cts.Cancel();
        try { _thread.Join(200); } catch { }
        _cts.Dispose();
    }
}
