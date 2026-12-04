using System.Runtime.InteropServices;

namespace TrackpadSwitch;

/// <summary>
/// An HHKB with the "bt_follow" firmware remembers both computers and moves to the other one when its connection drops.
/// Windows can't drop a single Bluetooth Low Energy device, so Bluetooth is turned off for a moment.
/// </summary>
internal static class Keyboard
{
    const string CableId = @"USB\VID_CAFE&PID_4014";
    static readonly Usb.PropertyKey Connected = new(new Guid("83da6326-97a6-4088-9453-a1923f573b29"), 15);

    public static bool OnCable => Usb.Present(CableId);

    /// <summary>Connected to this PC over Bluetooth right now?</summary>
    public static bool ConnectedHere => Usb.Instances("BTHLE").Any(i =>
        Usb.Locate(i) is { } node && Usb.Property(node, Usb.FriendlyName)?.StartsWith("HHKB") == true && Usb.Raw(node, Connected) is [not 0, ..]);

    /// <summary>Turn Bluetooth off and on again. Every Bluetooth device on this PC disconnects for a moment.</summary>
    public static void Drop()
    {
        var radio = Radio();
        radio.GetRadioState(out int before);
        if (before != 0) return; // Bluetooth is already off: leave it that way
        try
        {
            radio.SetRadioState(1, 5);
            Thread.Sleep(1000);
        }
        finally
        {
            for (int i = 0; i < 10; i++) // never leave Bluetooth off
            {
                try { radio.SetRadioState(0, 5); radio.GetRadioState(out int now); if (now == 0) break; }
                catch (COMException ex) { Log.Write("turning Bluetooth back on: " + ex.Message); }
                Thread.Sleep(500);
            }
        }
    }

    // Windows' own switch for the Bluetooth radio (the one airplane mode uses); needs no admin rights. 0 = on, 1 = off.
    static IRadioInstance Radio()
    {
        var manager = (IMediaRadioManager)Activator.CreateInstance(Type.GetTypeFromCLSID(new Guid("afd198ac-5f30-4e89-a789-5ddf60a69366"))!)!;
        manager.GetRadioInstances(out var all);
        all.GetCount(out uint count);
        if (count == 0) throw new InvalidOperationException("no Bluetooth radio");
        all.GetAt(0, out var radio);
        return radio;
    }

    [ComImport, Guid("6cfdcab5-fc47-42a5-9241-074b58830e73"), InterfaceType(ComInterfaceType.InterfaceIsIUnknown)]
    interface IMediaRadioManager
    {
        void GetRadioInstances(out IRadioInstanceCollection radios);
        void OnSystemRadioStateChange(int state, uint seconds);
    }

    [ComImport, Guid("e5791fae-5665-4e0c-95be-5fde31644185"), InterfaceType(ComInterfaceType.InterfaceIsIUnknown)]
    interface IRadioInstanceCollection
    {
        void GetCount(out uint count);
        void GetAt(uint index, out IRadioInstance radio);
    }

    [ComImport, Guid("70aa1c9e-f2b4-4c61-86d3-6b9fb75fd1a2"), InterfaceType(ComInterfaceType.InterfaceIsIUnknown)]
    interface IRadioInstance
    {
        void GetRadioManagerSignature(out Guid id);
        void GetInstanceSignature([MarshalAs(UnmanagedType.BStr)] out string id);
        void GetFriendlyName(uint language, [MarshalAs(UnmanagedType.BStr)] out string name);
        void GetRadioState(out int state);
        void SetRadioState(int state, uint seconds);
    }
}
