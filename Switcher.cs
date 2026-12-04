using System.Diagnostics;
using System.Runtime.InteropServices;
using System.Text.Json;

namespace TrackpadSwitch;

internal static class Log
{
    public static readonly string Dir = Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData), "TrackpadSwitch");
    public static readonly string FilePath = Path.Combine(Dir, "log.txt");
    static readonly object gate = new();

    public static void Write(string s)
    {
        lock (gate)
        {
            try
            {
                Directory.CreateDirectory(Dir);
                if (File.Exists(FilePath) && new FileInfo(FilePath).Length > 1_000_000) File.Delete(FilePath);
                File.AppendAllText(FilePath, $"{DateTime.Now:yyyy-MM-dd HH:mm:ss.fff} {s}{Environment.NewLine}");
            }
            catch { /* logging must never break switching */ }
        }
    }
}

internal sealed class Config
{
    /// <summary>The trackpad's Bluetooth address (found automatically the first time it's paired here).</summary>
    public string Trackpad { get; set; } = "";
    /// <summary>A USB device the KVM moves between the computers: the Plugable dock that drives the side monitors.</summary>
    public string KvmDevice { get; set; } = @"USB\VID_17E9&PID_600B";

    public ulong Address => Trackpad.Length == 0 ? 0 : Convert.ToUInt64(Trackpad.Replace(":", ""), 16);

    static string FilePath => Path.Combine(Log.Dir, "config.json");

    public static Config Load()
    {
        Config c = new();
        try { if (File.Exists(FilePath)) c = JsonSerializer.Deserialize<Config>(File.ReadAllText(FilePath)) ?? c; }
        catch (Exception ex) { Log.Write("config: " + ex.Message); }
        if (c.Trackpad.Length == 0)
        {
            var paired = Bluetooth.Find(inquiry: false).Where(d => d.Authenticated && d.Name.Contains("trackpad", StringComparison.OrdinalIgnoreCase)).ToList();
            if (paired.Count == 1) { c.Trackpad = paired[0].AddressText; c.Save(); }
        }
        return c;
    }

    public void Save()
    {
        Directory.CreateDirectory(Log.Dir);
        File.WriteAllText(FilePath, JsonSerializer.Serialize(this, new JsonSerializerOptions { WriteIndented = true }));
    }
}

internal static class Usb
{
    /// <summary>Is a USB device with this ID prefix (USB\VID_xxxx&amp;PID_xxxx) connected right now?</summary>
    public static bool Present(string id)
    {
        const int Enumerator = 0x1, PresentOnly = 0x100;
        if (CM_Get_Device_ID_List_SizeW(out int len, id, Enumerator | PresentOnly) != 0 || len <= 1) return false;
        var buf = new char[len];
        return CM_Get_Device_ID_ListW(id, buf, len, Enumerator | PresentOnly) == 0 && buf[0] != '\0';
    }

    [DllImport("cfgmgr32.dll", CharSet = CharSet.Unicode)] static extern int CM_Get_Device_ID_List_SizeW(out int len, string filter, int flags);
    [DllImport("cfgmgr32.dll", CharSet = CharSet.Unicode)] static extern int CM_Get_Device_ID_ListW(string filter, [Out] char[] buf, int len, int flags);
}

/// <summary>
/// Follows the KVM: when it's on this PC the trackpad is paired here; when it leaves, the trackpad is released so the
/// Mac can take it (a Magic Trackpad only remembers one computer, so each swap is a fresh pairing, about 5 s).
/// </summary>
internal sealed class Switcher(Config config)
{
    volatile bool running = true, automatic = true;
    volatile int request; // 1 = connect now, 2 = release now

    public event Action<string>? StatusChanged;
    public string Status { get; private set; } = "Starting…";

    public bool Automatic { get => automatic; set { automatic = value; Log.Write("automatic switching " + (value ? "on" : "off")); } }
    public void ConnectNow() => request = 1;
    public void ReleaseNow() => request = 2;
    public void Stop() => running = false;
    public void Start() => new Thread(Loop) { IsBackground = true, Name = "switcher" }.Start();

    /// <summary>Test hook: while this file exists, behave as if the KVM were on the other computer.</summary>
    static string AwayFile => Path.Combine(Log.Dir, "simulate-away");

    bool KvmHere() => !File.Exists(AwayFile) && Usb.Present(config.KvmDevice);

    void Loop()
    {
        // At startup only take the trackpad if the KVM is here; never release it just because we were started.
        bool here = KvmHere(), wantPaired = here, manual = false;
        Log.Write($"started; KVM is {(here ? "on this PC" : "on the other computer")}, trackpad {config.Trackpad}");
        if (!here) SetStatus("KVM is on the other computer");
        var clock = Stopwatch.StartNew();
        double lastTick = 0, awaySince = -1, graceUntil = 0, nextTry = 0, arrivedAt = 0;

        while (running)
        {
            Thread.Sleep(400);
            try
            {
                double now = clock.Elapsed.TotalSeconds;
                if (now - lastTick > 5) graceUntil = now + 15; // just woke from sleep: USB devices come back one by one

                int r = Interlocked.Exchange(ref request, 0);
                if (r == 1) { wantPaired = manual = true; nextTry = 0; arrivedAt = now; }
                if (r == 2) { wantPaired = manual = false; Release(); }

                bool present = KvmHere();
                if (present) awaySince = -1;
                else if (awaySince < 0) awaySince = now;

                if (present && !here)
                {
                    here = true;
                    Log.Write("KVM arrived");
                    if (automatic) { wantPaired = true; nextTry = 0; arrivedAt = now; }
                }
                else if (!present && here && now - awaySince > 1.2 && now > graceUntil)
                {
                    here = false;
                    Log.Write("KVM left");
                    if (automatic) { wantPaired = false; Release(); }
                    if (automatic) SetStatus("KVM is on the other computer");
                }

                // Not while the KVM is away (unless asked to by hand): the other computer is taking the trackpad.
                if (wantPaired && (present || manual) && now >= nextTry)
                {
                    bool ok = Connect();
                    if (ok) manual = false;
                    // Retry quickly while the Mac may still be letting go, then less and less often.
                    double t = clock.Elapsed.TotalSeconds, waited = t - arrivedAt;
                    nextTry = t + (ok ? 5 : waited < 90 ? 0.5 : waited < 900 ? 10 : 60);
                    if (!ok && waited > 25) SetStatus("Trackpad not found: turn it off and on");
                }
            }
            catch (Exception ex) { Log.Write("error: " + ex.Message); }
            lastTick = clock.Elapsed.TotalSeconds; // after the work, so slow Bluetooth calls don't look like a sleep
        }
    }

    /// <summary>Make sure the trackpad is paired here. True if it is (or if it's plugged in by cable).</summary>
    bool Connect()
    {
        if (config.Address == 0) { SetStatus("No trackpad set up"); return true; }
        if (Usb.Present(@"USB\VID_05AC&PID_0324")) { SetStatus("Trackpad connected by cable"); return true; }
        if (Bluetooth.Get(config.Address) is { Authenticated: true }) { SetStatus("Trackpad connected to this PC"); return true; }

        if (!Status.StartsWith("Trackpad not found")) SetStatus("Connecting the trackpad…");
        var sw = Stopwatch.StartNew();
        try
        {
            Bluetooth.Pair(new BtDevice(config.Address, "", 0, false, false, false), _ => { });
            Log.Write($"trackpad paired in {sw.Elapsed.TotalSeconds:F1} s");
            SetStatus("Trackpad connected to this PC");
            return true;
        }
        catch (InvalidOperationException ex)
        {
            Log.Write($"not yet ({sw.Elapsed.TotalSeconds:F1} s): {ex.Message}");
            return false;
        }
    }

    void Release()
    {
        if (config.Address == 0 || Bluetooth.Get(config.Address) is not { Authenticated: true } device) return;
        var sw = Stopwatch.StartNew();
        Bluetooth.Remove(device);
        Log.Write($"trackpad released in {sw.Elapsed.TotalSeconds:F1} s");
        SetStatus("Trackpad released");
    }

    void SetStatus(string s)
    {
        if (s == Status) return;
        Status = s;
        StatusChanged?.Invoke(s);
    }
}
