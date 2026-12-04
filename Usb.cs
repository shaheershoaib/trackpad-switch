using System.Runtime.InteropServices;
using System.Text;

namespace TrackpadSwitch;

/// <summary>Connected USB devices, identified by "VID_xxxx&amp;PID_xxxx" (the same numbers a Mac sees).</summary>
internal static class Usb
{
    const int Enumerator = 0x1, PresentOnly = 0x100;

    /// <summary>Is a USB device with this ID prefix (USB\VID_xxxx&amp;PID_xxxx) connected right now?</summary>
    public static bool Present(string id) => id.Length > 0 && Instances(id).Count > 0;

    /// <summary>An Apple Magic Trackpad plugged in by cable (Lightning or USB-C model).</summary>
    public static bool TrackpadOnCable => Present(@"USB\VID_05AC&PID_0324") || Present(@"USB\VID_05AC&PID_0265");

    /// <summary>The IDs of every connected USB device (not its individual functions, and not the PC's own root hubs).</summary>
    public static HashSet<string> Connected() => Instances("USB")
        .Select(i => i.Split('\\'))
        .Where(p => p.Length == 3 && p[1].StartsWith("VID_", StringComparison.OrdinalIgnoreCase) && !p[1].Contains("&MI_", StringComparison.OrdinalIgnoreCase))
        .Select(p => p[1].ToUpperInvariant())
        .ToHashSet();

    /// <summary>A readable name for a connected device: what the device calls itself, else Windows' name for it.</summary>
    public static string Name(string id)
    {
        foreach (var instance in Instances(@"USB\" + id))
        {
            if (Locate(instance) is not { } node) continue;
            foreach (var key in new[] { BusReportedName, FriendlyName, Description })
                if (Property(node, key) is { Length: > 0 } s) return s;
        }
        return "USB device";
    }

    /// <summary>Instance IDs of the connected devices under an enumerator ("USB", "BTHLE") or ID prefix.</summary>
    public static List<string> Instances(string filter)
    {
        if (CM_Get_Device_ID_List_SizeW(out int len, filter, Enumerator | PresentOnly) != 0 || len <= 1) return new();
        var buf = new char[len];
        if (CM_Get_Device_ID_ListW(filter, buf, len, Enumerator | PresentOnly) != 0) return new();
        return new string(buf).Split('\0', StringSplitOptions.RemoveEmptyEntries).ToList();
    }

    /// <summary>The hub a device is plugged into.</summary>
    public static string? HubOf(string id) => Instances(id).FirstOrDefault() is { } i && Locate(i) is { } node ? Property(node, Parent) : null;

    public static uint? Locate(string instance) => CM_Locate_DevNodeW(out uint node, instance, 0) == 0 ? node : null;

    public static string? Property(uint node, PropertyKey key) => Raw(node, key) is { } b ? Encoding.Unicode.GetString(b).TrimEnd('\0').Trim() : null;

    public static byte[]? Raw(uint node, PropertyKey key)
    {
        uint size = 0;
        CM_Get_DevNode_PropertyW(node, ref key, out _, null, ref size, 0);
        if (size == 0) return null;
        var buf = new byte[size];
        return CM_Get_DevNode_PropertyW(node, ref key, out _, buf, ref size, 0) == 0 ? buf : null;
    }

    [StructLayout(LayoutKind.Sequential)]
    public struct PropertyKey(Guid set, uint id) { public Guid Set = set; public uint Id = id; }

    static readonly PropertyKey Parent = new(new Guid("4340a6c5-93fa-4706-972c-7b648008a5a7"), 8);
    static readonly PropertyKey BusReportedName = new(new Guid("540b947e-8b40-45bc-a8a2-6a0b894cbda2"), 4);
    public static readonly PropertyKey FriendlyName = new(new Guid("a45c254e-df1c-4efd-8020-67d146a850e0"), 14);
    static readonly PropertyKey Description = new(new Guid("a45c254e-df1c-4efd-8020-67d146a850e0"), 2);

    [DllImport("cfgmgr32.dll", CharSet = CharSet.Unicode)] static extern int CM_Get_Device_ID_List_SizeW(out int len, string filter, int flags);
    [DllImport("cfgmgr32.dll", CharSet = CharSet.Unicode)] static extern int CM_Get_Device_ID_ListW(string filter, [Out] char[] buf, int len, int flags);
    [DllImport("cfgmgr32.dll", CharSet = CharSet.Unicode)] static extern int CM_Locate_DevNodeW(out uint node, string id, int flags);
    [DllImport("cfgmgr32.dll")] static extern int CM_Get_DevNode_PropertyW(uint node, ref PropertyKey key, out uint type, [Out] byte[]? buf, ref uint size, int flags);
}

/// <summary>
/// Works out which USB devices the KVM moves, by watching what disappears when it's switched away and what comes back.
/// Feed it the connected devices a couple of times a second.
/// </summary>
internal sealed class KvmDetector(HashSet<string> baseline)
{
    public enum Step { SwitchAway, SwitchBack, Settling, Done }

    readonly HashSet<string> gone = new();
    double settleUntil;

    public Step State { get; private set; } = Step.SwitchAway;
    /// <summary>Devices the KVM moved, best marker first.</summary>
    public List<string> Moved { get; private set; } = new();

    public void Update(HashSet<string> now, double seconds, Func<string, string> name)
    {
        switch (State)
        {
            case Step.SwitchAway or Step.SwitchBack:
                gone.UnionWith(baseline.Except(now));
                if (State == Step.SwitchAway && gone.Count > 0) State = Step.SwitchBack;
                else if (State == Step.SwitchBack && gone.Any(now.Contains)) { State = Step.Settling; settleUntil = seconds + 5; }
                break;
            case Step.Settling when seconds >= settleUntil: // hubs and docks take a few seconds to come back
                Moved = gone.Where(now.Contains).Where(id => !IsTrackpad(id)).OrderBy(id => Rank(id, name(id))).ThenBy(id => id).ToList();
                State = Step.Done;
                break;
        }
    }

    static bool IsTrackpad(string id) => id is "VID_05AC&PID_0324" or "VID_05AC&PID_0265";

    /// <summary>Prefer things that stay plugged into the KVM; plain hubs last, since identical ones are common elsewhere.</summary>
    static int Rank(string id, string name)
    {
        bool Has(params string[] words) => words.Any(w => name.Contains(w, StringComparison.OrdinalIgnoreCase));
        if (id.StartsWith("VID_17E9")) return 0;                           // DisplayLink dock: drives the KVM's monitors
        if (Has("dock", "LAN", "ethernet")) return 1;
        if (Has("hub", "billboard")) return 9;
        if (Has("receiver", "dongle", "wireless")) return 6;                // easily moved to another port
        if (Has("storage", "flash", "disk", "phone", "charg")) return 7;    // easily unplugged
        return 3;
    }
}
