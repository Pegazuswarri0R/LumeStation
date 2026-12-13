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

    private const ushort BTN_UP = 0x0001;
    private const ushort BTN_DOWN = 0x0002;
    private const ushort BTN_LEFT = 0x0004;
    private const ushort BTN_RIGHT = 0x0008;
    private const ushort BTN_START = 0x0010;
    private const ushort BTN_BACK = 0x0020;
    private const ushort BTN_LB = 0x0100;
    private const ushort BTN_RB = 0x0200;
    private const ushort BTN_GUIDE = 0x0400;
    private const ushort BTN_A = 0x1000;
    private const ushort BTN_B = 0x2000;
    private const ushort BTN_X = 0x4000;
    private const ushort BTN_Y = 0x8000;

    private const short StickDeadzone = 12000;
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

    public void SetLowPowerMode(bool lowPower) => _lowPower = lowPower;

    public event Action<string>? OnAction;
    public event Action? OnGuidePressed;
    public event Action<bool, int, string>? OnConnectionChanged;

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

    private bool TryRead(out ushort buttons, out int slot)
    {
        // Fast path: if a controller is already connected, poll ONLY its active slot first (avoids 3x USB HID checks)
        if (IsConnected && ConnectedSlot is >= 0 and < 4)
        {
            if (TryReadSlot((uint)ConnectedSlot, out buttons))
            {
                slot = ConnectedSlot;
                return true;
            }
        }

        for (uint i = 0; i < 4; i++)
        {
            if (IsConnected && i == (uint)ConnectedSlot) continue;
            if (TryReadSlot(i, out buttons))
            {
                slot = (int)i;
                return true;
            }
        }

        buttons = 0;
        slot = -1;
        return false;
    }

    private bool TryReadSlot(uint i, out ushort buttons)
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
        return false;
    }

    private void PollLoop()
    {
        ushort prev = 0;
        long guideDownAt = 0;
        bool comboFired = false;
        var held = new Dictionary<string, (long Since, long LastRepeat)>();

        long lastBatteryPoll = 0;

        while (!_cts.IsCancellationRequested)
        {
            try
            {
                long now = Environment.TickCount64;
                bool connected = TryRead(out ushort buttons, out int slot);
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

                // Fallback combo: Start + Back together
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

                // In low-power mode (gaming/background), ONLY listen for Guide/Start+Back to wake LumeStation
                if (!_lowPower)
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

            // Adaptive sleep: 650ms if no gamepad attached, 180ms when gaming/hibernated, 28ms when actively navigating
            int sleepMs = !IsConnected ? 650 : (_lowPower ? 180 : 28);
            Thread.Sleep(sleepMs);
        }
    }

    public void Dispose()
    {
        _cts.Cancel();
        try { _thread.Join(200); } catch { }
        _cts.Dispose();
    }
}
