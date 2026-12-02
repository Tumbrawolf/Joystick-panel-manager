using System.Runtime.InteropServices;

namespace ClaudFlight.Core.Keyboard;

/// <summary>Synthesizes keyboard input via Windows' SendInput API - the same mechanism legitimate
/// macro/remapping tools use. This makes real key-down/key-up events indistinguishable at the OS
/// level from a physical keystroke, which is exactly what's needed for a game to react to it, but
/// is also why some anti-cheat systems flag background input injection - only enable this for
/// games/situations where that's acceptable.</summary>
internal static class KeyboardInjector
{
    private const int InputKeyboard = 1;
    private const uint KeyEventFKeyUp = 0x0002;

    [StructLayout(LayoutKind.Sequential)]
    private struct KeyboardInput
    {
        public ushort VirtualKey;
        public ushort ScanCode;
        public uint Flags;
        public uint Time;
        public IntPtr ExtraInfo;
    }

    /// <summary>The real Win32 union also includes MOUSEINPUT and HARDWAREINPUT variants we never
    /// use, but its size is still determined by the largest of the three (32 bytes on x64) - since
    /// this only declares the keyboard variant, Size=32 must be set explicitly, or the resulting
    /// INPUT struct undersizes to 32 bytes instead of the real 40. SendInput validates the cbSize
    /// it's given against the size Windows actually expects and silently rejects (ERROR_INVALID_PARAMETER,
    /// returning 0 events sent) anything that doesn't match - verified empirically.</summary>
    [StructLayout(LayoutKind.Explicit, Size = 32)]
    private struct InputUnion
    {
        [FieldOffset(0)] public KeyboardInput Keyboard;
    }

    [StructLayout(LayoutKind.Sequential)]
    private struct Input
    {
        public int Type;
        public InputUnion Union;
    }

    [DllImport("user32.dll", SetLastError = true)]
    private static extern uint SendInput(uint numInputs, Input[] inputs, int size);

    private const uint KeyEventFExtendedKey = 0x0001;
    private const uint MapVkVkToVscEx = 4;

    [DllImport("user32.dll")]
    private static extern uint MapVirtualKey(uint code, uint mapType);

    [DllImport("user32.dll")]
    private static extern IntPtr GetForegroundWindow();

    [DllImport("user32.dll")]
    private static extern uint GetWindowThreadProcessId(IntPtr window, out uint processId);

    /// <summary>Raised (once per program) when Windows looks to be throwing away the keys sent to the
    /// program in front: it's running as administrator and ClaudFlight isn't, or SendInput refused
    /// them. The argument is that program's name, if known.</summary>
    public static event Action<string?>? Blocked;

    private static uint _checkedProcessId;
    private static bool _checkedBlocked;

    public static void KeyDown(int virtualKeyCode) => Send(virtualKeyCode, up: false);
    public static void KeyUp(int virtualKeyCode) => Send(virtualKeyCode, up: true);

    /// <summary>Sends the key with its scan code as well as its virtual-key code: games that read
    /// the keyboard through DirectInput or raw input (most flight sims) go by the scan code and
    /// ignore a key without one. Keys that have an E0 prefix on a real keyboard (arrows, Insert,
    /// Home, Page Up, Numpad /, Right Ctrl, Right Alt...) get the extended flag so they aren't
    /// taken for their numpad twins. Pause (E1 1D 45 on a real keyboard) can't be described in one
    /// scan code, so it goes by its virtual-key code alone.</summary>
    private static void Send(int virtualKeyCode, bool up)
    {
        ushort scan = 0;
        uint extended = 0;
        var code = MapVirtualKey((uint)virtualKeyCode, MapVkVkToVscEx);
        switch (code & 0xFF00)
        {
            case 0x0000:
                scan = (ushort)(code & 0xFF);
                break;
            case 0xE000:
                scan = (ushort)(code & 0xFF);
                extended = KeyEventFExtendedKey;
                break;
            default:
                break; // 0xE100 (Pause): no scan code, see above.
        }
        var input = new Input
        {
            Type = InputKeyboard,
            Union = new InputUnion
            {
                Keyboard = new KeyboardInput
                {
                    VirtualKey = (ushort)virtualKeyCode,
                    ScanCode = scan,
                    Flags = (up ? KeyEventFKeyUp : 0) | extended,
                },
            },
        };
        var sent = SendInput(1, [input], Marshal.SizeOf<Input>());
        if (!up) CheckBlocked(sent == 0);
    }

    /// <summary>Windows silently drops simulated keys aimed at a program running with higher rights
    /// than the sender (and SendInput doesn't always say so), so look at the program in front.</summary>
    private static void CheckBlocked(bool refused)
    {
        GetWindowThreadProcessId(GetForegroundWindow(), out var processId);
        if (processId == 0) return;
        if (processId == _checkedProcessId && !refused) return;
        var wasBlocked = processId == _checkedProcessId && _checkedBlocked;
        _checkedProcessId = processId;
        _checkedBlocked = refused || Elevation.IsAboveUs(processId);
        if (_checkedBlocked && !wasBlocked) Blocked?.Invoke(Elevation.ProcessName(processId));
    }
}
