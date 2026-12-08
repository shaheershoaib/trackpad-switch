using System.ComponentModel;
using System.Runtime.InteropServices;

namespace TrackpadSwitch;

internal sealed record BtDevice(ulong Address, string Name, uint Class, bool Connected, bool Remembered, bool Authenticated)
{
    public string AddressText => string.Join(":", Enumerable.Range(0, 6).Select(i => ((Address >> (8 * (5 - i))) & 0xFF).ToString("X2")));

    /// <summary>By name, or (for renamed and localized ones) by the Bluetooth class a Magic Trackpad reports.</summary>
    public bool IsTrackpad => Name.Contains("trackpad", StringComparison.OrdinalIgnoreCase) || (Class & 0x1FFC) == 0x0594;

    public override string ToString() =>
        $"{AddressText}  \"{Name}\"  class=0x{Class:X6}  connected={Connected} remembered={Remembered} paired={Authenticated}";
}

/// <summary>Bluetooth Classic discovery and pairing through Windows' built-in API (bthprops.cpl).</summary>
internal static class Bluetooth
{
    static readonly Guid HidService = new("00001124-0000-1000-8000-00805f9b34fb");

    /// <summary>Devices Windows knows about, plus (with inquiry) ones in range that are discoverable right now.</summary>
    public static List<BtDevice> Find(bool inquiry, byte timeoutUnits = 4)
    {
        var result = new List<BtDevice>();
        var search = new SearchParams
        {
            dwSize = Marshal.SizeOf<SearchParams>(),
            fReturnAuthenticated = 1, fReturnRemembered = 1, fReturnUnknown = 1, fReturnConnected = 1,
            fIssueInquiry = inquiry ? 1 : 0,
            cTimeoutMultiplier = timeoutUnits, // x 1.28 s
        };
        var info = NewInfo();
        IntPtr h = BluetoothFindFirstDevice(ref search, ref info);
        if (h == IntPtr.Zero) return result; // nothing found
        try
        {
            do
            {
                result.Add(ToDevice(info));
                info = NewInfo();
            }
            while (BluetoothFindNextDevice(h, ref info));
        }
        finally { BluetoothFindDeviceClose(h); }
        return result;
    }

    /// <summary>Pair ("just works", no PIN) and turn on the keyboard/mouse (HID) service.</summary>
    public static void Pair(BtDevice device, Action<string> log)
    {
        var info = NewInfo();
        info.Address = device.Address;
        // Windows may not know it (released earlier, no search since): pairing by address alone still works.
        if (BluetoothGetDeviceInfo(IntPtr.Zero, ref info) != 0) { info = NewInfo(); info.Address = device.Address; }

        AuthCallback callback = (IntPtr _, IntPtr p) =>
        {
            // BLUETOOTH_AUTHENTICATION_CALLBACK_PARAMS: device info, method, io capability, requirements, number.
            int o = Marshal.SizeOf<DeviceInfo>();
            uint method = (uint)Marshal.ReadInt32(p, o);
            uint number = (uint)Marshal.ReadInt32(p, o + 12);
            log($"pairing request, method {method}");
            var response = new AuthResponse { address = device.Address, method = method, value = number };
            uint r = BluetoothSendAuthenticationResponseEx(IntPtr.Zero, ref response);
            if (r != 0) log($"pairing reply failed: {Describe(r)}");
            return true;
        };
        Check(BluetoothRegisterForAuthenticationEx(ref info, out IntPtr reg, callback, IntPtr.Zero), "listen for the pairing request");
        try
        {
            const int MitmNotRequiredGeneralBonding = 4;
            Check(BluetoothAuthenticateDeviceEx(IntPtr.Zero, IntPtr.Zero, ref info, IntPtr.Zero, MitmNotRequiredGeneralBonding), "pair");
        }
        finally
        {
            BluetoothUnregisterAuthentication(reg);
            GC.KeepAlive(callback);
        }

        var hid = HidService;
        uint s = BluetoothSetServiceState(IntPtr.Zero, ref info, ref hid, 1);
        log(s == 0 ? "input service enabled" : $"input service: {Describe(s)}"); // "already enabled" is fine
    }

    /// <summary>
    /// Whether Windows has a Bluetooth adapter at all. On 2026-12-07 the PC's adapter dropped off after a crash and every
    /// pair failed at once with 259 ("No more data is available") for hours; this tells that apart from a trackpad that
    /// doesn't answer.
    /// </summary>
    public static bool RadioPresent()
    {
        var p = new FindRadioParams { dwSize = Marshal.SizeOf<FindRadioParams>() };
        IntPtr find = BluetoothFindFirstRadio(ref p, out IntPtr radio);
        if (find == IntPtr.Zero) return false;
        CloseHandle(radio);
        BluetoothFindRadioClose(find);
        return true;
    }

    /// <summary>The state Windows has for one device, without searching. Null if Windows doesn't know it.</summary>
    public static BtDevice? Get(ulong address)
    {
        var info = NewInfo();
        info.Address = address;
        return BluetoothGetDeviceInfo(IntPtr.Zero, ref info) == 0 ? ToDevice(info) : null;
    }

    /// <summary>Forget the device on this PC.</summary>
    public static void Remove(BtDevice device)
    {
        ulong a = device.Address;
        Check(BluetoothRemoveDevice(ref a), "remove the pairing");
    }

    static void Check(uint error, string what)
    {
        if (error != 0) throw new InvalidOperationException($"Couldn't {what}: {Describe(error)}");
    }

    static string Describe(uint e) => $"{new Win32Exception((int)e).Message} ({e})";

    static DeviceInfo NewInfo() => new() { dwSize = Marshal.SizeOf<DeviceInfo>(), szName = "" };

    static BtDevice ToDevice(DeviceInfo i) =>
        new(i.Address, i.szName ?? "", i.ulClassofDevice, i.fConnected != 0, i.fRemembered != 0, i.fAuthenticated != 0);

    // ---------------- interop ----------------

    [StructLayout(LayoutKind.Sequential)]
    struct SearchParams
    {
        public int dwSize, fReturnAuthenticated, fReturnRemembered, fReturnUnknown, fReturnConnected, fIssueInquiry;
        public byte cTimeoutMultiplier;
        public IntPtr hRadio;
    }

    [StructLayout(LayoutKind.Sequential)]
    struct SystemTime { public ushort y, m, dow, d, h, min, s, ms; }

    [StructLayout(LayoutKind.Sequential, CharSet = CharSet.Unicode)]
    struct DeviceInfo
    {
        public int dwSize;
        public ulong Address;
        public uint ulClassofDevice;
        public int fConnected, fRemembered, fAuthenticated;
        public SystemTime stLastSeen, stLastUsed;
        [MarshalAs(UnmanagedType.ByValTStr, SizeConst = 248)] public string szName;
    }

    // BLUETOOTH_AUTHENTICATE_RESPONSE: the union (32 bytes) starts at 12; only its first number is used here.
    [StructLayout(LayoutKind.Explicit, Size = 48)]
    struct AuthResponse
    {
        [FieldOffset(0)] public ulong address;
        [FieldOffset(8)] public uint method;
        [FieldOffset(12)] public uint value;
        [FieldOffset(44)] public byte negativeResponse;
    }

    [return: MarshalAs(UnmanagedType.Bool)]
    delegate bool AuthCallback(IntPtr param, IntPtr callbackParams);

    const string Dll = "bthprops.cpl";
    [DllImport(Dll, SetLastError = true, CharSet = CharSet.Unicode)] static extern IntPtr BluetoothFindFirstDevice(ref SearchParams p, ref DeviceInfo i);
    [DllImport(Dll, SetLastError = true, CharSet = CharSet.Unicode)] static extern bool BluetoothFindNextDevice(IntPtr h, ref DeviceInfo i);
    [DllImport(Dll)] static extern bool BluetoothFindDeviceClose(IntPtr h);
    [DllImport(Dll, CharSet = CharSet.Unicode)] static extern uint BluetoothGetDeviceInfo(IntPtr radio, ref DeviceInfo i);
    [DllImport(Dll, CharSet = CharSet.Unicode)] static extern uint BluetoothRegisterForAuthenticationEx(ref DeviceInfo i, out IntPtr reg, AuthCallback cb, IntPtr param);
    [DllImport(Dll)] static extern bool BluetoothUnregisterAuthentication(IntPtr reg);
    [DllImport(Dll)] static extern uint BluetoothSendAuthenticationResponseEx(IntPtr radio, ref AuthResponse r);
    [DllImport(Dll, CharSet = CharSet.Unicode)] static extern uint BluetoothAuthenticateDeviceEx(IntPtr hwnd, IntPtr radio, ref DeviceInfo i, IntPtr oob, int requirements);
    [DllImport(Dll, CharSet = CharSet.Unicode)] static extern uint BluetoothSetServiceState(IntPtr radio, ref DeviceInfo i, ref Guid service, uint flags);
    [DllImport(Dll)] static extern uint BluetoothRemoveDevice(ref ulong address);
    [StructLayout(LayoutKind.Sequential)] struct FindRadioParams { public int dwSize; }
    [DllImport(Dll, SetLastError = true)] static extern IntPtr BluetoothFindFirstRadio(ref FindRadioParams p, out IntPtr radio);
    [DllImport(Dll)] static extern bool BluetoothFindRadioClose(IntPtr find);
    [DllImport("kernel32.dll")] static extern bool CloseHandle(IntPtr h);
}
