using System.Runtime.InteropServices;

namespace TrackpadSwitch;

/// <summary>
/// When a keyboard's Bluetooth connection ends while a key is down, Windows never gets the key-up, so it goes on
/// treating the key as held. A stuck Ctrl turns every key press into a shortcut (2026-12-05: Left Ctrl was stuck after
/// a KVM swap). Right after the HHKB comes or goes, this lets go of any modifier Windows still thinks is held.
/// </summary>
internal static class StuckKeys
{
    const uint KeyUp = 0x0002, Extended = 0x0001;
    const byte Unassigned = 0xE8; // a key nothing uses, pressed first so a lone Win or Alt key-up opens no menu

    static readonly (string Name, byte Vk, bool Extended)[] Modifiers =
    [
        ("Left Ctrl", 0xA2, false), ("Right Ctrl", 0xA3, true),
        ("Left Shift", 0xA0, false), ("Right Shift", 0xA1, false),
        ("Left Alt", 0xA4, false), ("Right Alt", 0xA5, true),
        ("Left Win", 0x5B, true), ("Right Win", 0x5C, true),
    ];

    /// <summary>Lets go of every modifier Windows thinks is held. A key-up for a key that isn't down does nothing.</summary>
    public static void Release(string why)
    {
        try
        {
            var held = Modifiers.Where(m => (GetAsyncKeyState(m.Vk) & 0x8000) != 0).ToList();
            if (held.Count == 0) return;
            if (held.Any(m => m.Name.EndsWith("Win") || m.Name.EndsWith("Alt")))
            {
                keybd_event(Unassigned, 0, 0, UIntPtr.Zero);
                keybd_event(Unassigned, 0, KeyUp, UIntPtr.Zero);
            }
            foreach (var m in held) keybd_event(m.Vk, (byte)MapVirtualKey(m.Vk, 0), KeyUp | (m.Extended ? Extended : 0), UIntPtr.Zero);
            Log.Write($"let go of {string.Join(", ", held.Select(m => m.Name))} ({why})");
        }
        catch (Exception ex) { Log.Write("releasing held keys: " + ex.Message); }
    }

    [DllImport("user32.dll")] static extern short GetAsyncKeyState(int vk);
    [DllImport("user32.dll")] static extern uint MapVirtualKey(uint code, uint type);
    [DllImport("user32.dll")] static extern void keybd_event(byte vk, byte scan, uint flags, UIntPtr extra);
}
