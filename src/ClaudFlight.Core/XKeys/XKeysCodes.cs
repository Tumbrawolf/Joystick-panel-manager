namespace ClaudFlight.Core.XKeys;

/// <summary>The codes an original P.I. Engineering X-keys (the "memory resident" USB models) stores
/// for each key: HID keyboard usages (page 7), plus a few of its own. Its keyboard mode is a boot
/// keyboard that only reports usages up to 0x65 (the Menu key), so F13-F24 and media keys can't be
/// sent.</summary>
public static class XKeysCodes
{
    /// <summary>Lets go of the key whose code follows.</summary>
    public const byte Release = 0xFE;

    /// <summary>Pauses for the following byte's number of hundredths of a second.</summary>
    public const byte Delay = 0xFD;

    /// <summary>Longest single delay, in milliseconds (255 hundredths).</summary>
    public const int MaxDelayMs = 2550;

    private static readonly Dictionary<int, byte> CodeByVKey = Build();
    private static readonly Dictionary<byte, int> VKeyByCode = CodeByVKey.ToDictionary(p => p.Value, p => p.Key);

    public static bool TryGetCode(int vkey, out byte code) => CodeByVKey.TryGetValue(vkey, out code);

    public static bool TryGetVKey(byte code, out int vkey) => VKeyByCode.TryGetValue(code, out vkey);

    private static Dictionary<int, byte> Build()
    {
        var map = new Dictionary<int, byte>();
        for (var i = 0; i < 26; i++) map[0x41 + i] = (byte)(0x04 + i);   // A-Z
        for (var i = 1; i <= 9; i++) map[0x30 + i] = (byte)(0x1D + i);   // 1-9
        map[0x30] = 0x27;                                                 // 0
        map[0x0D] = 0x28; map[0x1B] = 0x29; map[0x08] = 0x2A; map[0x09] = 0x2B; map[0x20] = 0x2C;
        map[0xBD] = 0x2D; map[0xBB] = 0x2E; map[0xDB] = 0x2F; map[0xDD] = 0x30; map[0xDC] = 0x31;
        map[0xBA] = 0x33; map[0xDE] = 0x34; map[0xC0] = 0x35; map[0xBC] = 0x36; map[0xBE] = 0x37; map[0xBF] = 0x38;
        for (var i = 0; i < 12; i++) map[0x70 + i] = (byte)(0x3A + i);   // F1-F12
        map[0x91] = 0x47; map[0x13] = 0x48;                               // Scroll Lock, Pause
        map[0x2D] = 0x49; map[0x24] = 0x4A; map[0x21] = 0x4B; map[0x2E] = 0x4C; map[0x23] = 0x4D; map[0x22] = 0x4E;
        map[0x27] = 0x4F; map[0x25] = 0x50; map[0x28] = 0x51; map[0x26] = 0x52; // arrows
        map[0x6F] = 0x54; map[0x6A] = 0x55; map[0x6D] = 0x56; map[0x6B] = 0x57;
        for (var i = 1; i <= 9; i++) map[0x60 + i] = (byte)(0x58 + i);   // Numpad 1-9
        map[0x60] = 0x62; map[0x6E] = 0x63;                               // Numpad 0, Numpad .
        map[0x5D] = 0x65;                                                 // Menu
        // Modifiers have their own codes: left Ctrl, Shift, Alt (F3 is Win), then the right ones
        // (F7 is right Win). ClaudFlight never sends the Windows key, so keys using it stay as they are.
        map[0xA2] = 0xF0; map[0xA0] = 0xF1; map[0xA4] = 0xF2;
        map[0xA3] = 0xF4; map[0xA1] = 0xF5; map[0xA5] = 0xF6;
        return map;
    }
}
