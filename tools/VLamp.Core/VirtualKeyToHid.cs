namespace VLamp.Core;

/// <summary>
/// Maps Win32 virtual-key codes (what the layout JSON stores) to HID Keyboard/Keypad page (0x07)
/// usages (what LampAttributesResponseReport.InputBinding carries). Windows maps the binding back
/// to a VirtualKey for LampArray.GetIndicesForKey.
/// </summary>
public static class VirtualKeyToHid
{
    private static readonly Dictionary<int, byte> Map = Build();

    /// <summary>Generic modifiers, used only when no side-specific key is listed for the lamp.</summary>
    private static readonly Dictionary<int, byte> GenericModifiers = new()
    {
        [0x10] = 0xE1, // VK_SHIFT   -> Left Shift
        [0x11] = 0xE0, // VK_CONTROL -> Left Control
        [0x12] = 0xE2, // VK_MENU    -> Left Alt
    };

    public static bool TryGetUsage(int virtualKey, out byte usage) => Map.TryGetValue(virtualKey, out usage);

    public static bool IsGenericModifier(int virtualKey) => GenericModifiers.ContainsKey(virtualKey);

    public static bool TryGetGenericModifierUsage(int virtualKey, out byte usage) =>
        GenericModifiers.TryGetValue(virtualKey, out usage);

    private static Dictionary<int, byte> Build()
    {
        var m = new Dictionary<int, byte>();

        for (int i = 0; i < 26; i++) m[0x41 + i] = (byte)(0x04 + i);   // A..Z
        for (int i = 0; i < 9; i++) m[0x31 + i] = (byte)(0x1E + i);    // 1..9
        m[0x30] = 0x27;                                                 // 0

        m[0x0D] = 0x28; // Enter
        m[0x1B] = 0x29; // Escape
        m[0x08] = 0x2A; // Backspace
        m[0x09] = 0x2B; // Tab
        m[0x20] = 0x2C; // Space
        m[0xBD] = 0x2D; // OEM_MINUS  - _
        m[0xBB] = 0x2E; // OEM_PLUS   = +
        m[0xDB] = 0x2F; // OEM_4      [ {
        m[0xDD] = 0x30; // OEM_6      ] }
        m[0xDC] = 0x31; // OEM_5      \ |
        m[0xBA] = 0x33; // OEM_1      ; :
        m[0xDE] = 0x34; // OEM_7      ' "
        m[0xC0] = 0x35; // OEM_3      ` ~
        m[0xBC] = 0x36; // OEM_COMMA
        m[0xBE] = 0x37; // OEM_PERIOD
        m[0xBF] = 0x38; // OEM_2      / ?
        m[0xE2] = 0x64; // OEM_102    ISO \ |
        m[0x14] = 0x39; // Caps Lock

        for (int i = 0; i < 12; i++) m[0x70 + i] = (byte)(0x3A + i);   // F1..F12
        for (int i = 0; i < 12; i++) m[0x7C + i] = (byte)(0x68 + i);   // F13..F24

        m[0x2C] = 0x46; // Print Screen (VK_SNAPSHOT)
        m[0x91] = 0x47; // Scroll Lock
        m[0x13] = 0x48; // Pause
        m[0x2D] = 0x49; // Insert
        m[0x24] = 0x4A; // Home
        m[0x21] = 0x4B; // Page Up
        m[0x2E] = 0x4C; // Delete
        m[0x23] = 0x4D; // End
        m[0x22] = 0x4E; // Page Down
        m[0x27] = 0x4F; // Right
        m[0x25] = 0x50; // Left
        m[0x28] = 0x51; // Down
        m[0x26] = 0x52; // Up

        m[0x90] = 0x53; // Num Lock
        m[0x6F] = 0x54; // Keypad /
        m[0x6A] = 0x55; // Keypad *
        m[0x6D] = 0x56; // Keypad -
        m[0x6B] = 0x57; // Keypad +
        for (int i = 0; i < 9; i++) m[0x61 + i] = (byte)(0x59 + i);    // Keypad 1..9
        m[0x60] = 0x62; // Keypad 0
        m[0x6E] = 0x63; // Keypad .
        m[0x5D] = 0x65; // Application (menu)

        m[0xA2] = 0xE0; // Left Control
        m[0xA0] = 0xE1; // Left Shift
        m[0xA4] = 0xE2; // Left Alt
        m[0x5B] = 0xE3; // Left Windows
        m[0xA3] = 0xE4; // Right Control
        m[0xA1] = 0xE5; // Right Shift
        m[0xA5] = 0xE6; // Right Alt
        m[0x5C] = 0xE7; // Right Windows
        return m;
    }
}
