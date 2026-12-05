using System.Diagnostics;
using System.Text.Json;
using System.Text.Json.Serialization;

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
    /// <summary>A USB device the KVM moves between the computers (found in setup), e.g. USB\VID_17E9&amp;PID_600B.</summary>
    public string KvmDevice { get; set; } = "";

    [JsonIgnore] public bool Complete => Trackpad.Length > 0 && KvmDevice.Length > 0;

    [JsonIgnore] public ulong Address => Trackpad.Length == 0 ? 0 : Convert.ToUInt64(Trackpad.Replace(":", ""), 16);

    static string FilePath => Path.Combine(Log.Dir, "config.json");

    public static Config Load()
    {
        Config c = new();
        try { if (File.Exists(FilePath)) c = JsonSerializer.Deserialize<Config>(File.ReadAllText(FilePath)) ?? c; }
        catch (Exception ex) { Log.Write("config: " + ex.Message); }
        if (c.Trackpad.Length == 0)
        {
            var paired = Bluetooth.Find(inquiry: false).Where(d => d.Authenticated && d.IsTrackpad).ToList();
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

/// <summary>
/// Follows the KVM: when it's on this PC the trackpad is paired here; when it leaves, the trackpad is released so the
/// other one can take it (a Magic Trackpad only remembers one computer, so each swap is a fresh pairing, about 5 s).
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
        string? hub = here ? Usb.HubOf(config.KvmDevice) : null; // comes back about 2 s before the KVM device itself
        Log.Write($"started; KVM is {(here ? "on this PC" : "on the other computer")}, trackpad {config.Trackpad}, hub {hub}");
        if (!here) SetStatus("KVM is on the other computer");
        var clock = Stopwatch.StartNew();
        double lastTick = 0, awaySince = -1, graceUntil = 0, nextTry = 0, arrivedAt = 0, cabledAt = -60, nextDrop = 0, keyboardAt = 0;
        int drops = 0; // how often the keyboard may still be sent to the other computer
        bool keyboardWasHere = false, hubGone = false, keyboardConnected = Keyboard.ConnectedHere;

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

                // Keys held when the keyboard's connection ends stay held in Windows (a stuck Ctrl makes every key a shortcut).
                bool connectedNow = Keyboard.ConnectedHere;
                if (connectedNow != keyboardConnected)
                {
                    keyboardConnected = connectedNow;
                    StuckKeys.Release(connectedNow ? "keyboard connected" : "keyboard disconnected");
                }

                bool present = KvmHere();
                if (present && Keyboard.OnCable) cabledAt = now;
                if (present) awaySince = -1;
                else if (awaySince < 0) awaySince = now;

                if (present && !here)
                {
                    here = true;
                    Log.Write("KVM arrived");
                    hub = Usb.HubOf(config.KvmDevice);
                    if (automatic) { wantPaired = true; nextTry = 0; arrivedAt = now; }
                }
                else if (!present && here && now - awaySince > 1.2 && now > graceUntil)
                {
                    here = false;
                    Log.Write("KVM left");
                    if (automatic) { wantPaired = false; Release(); }
                    if (automatic) SetStatus("KVM is on the other computer");
                    drops = now - cabledAt < 10 ? 0 : 3; // on its cable the keyboard moves with the KVM by itself
                    nextDrop = 0;
                    keyboardAt = now;
                }

                // It also comes back later: when it's turned on it returns to the computer it used last. If the other
                // computer is off it keeps coming back, so that's 3 times at most, until it has been gone for 20 s.
                bool away = automatic && !here && !present, keyboardHere = away && Keyboard.ConnectedHere;
                if (keyboardHere && !keyboardWasHere) Log.Write("keyboard is on this PC, the KVM isn't");
                if (keyboardHere && now - keyboardAt > 20) drops = 3;
                if (keyboardHere) keyboardAt = now;
                keyboardWasHere = keyboardHere;

                // After a swap it can get here before the KVM device does, so wait a little. The KVM's hub is here by then.
                bool hubHere = hub != null && Usb.Locate(hub) != null;
                hubGone = !present && hub != null && (hubGone || !hubHere);
                if (hubGone && hubHere) nextDrop = now + 8;
                else if (away && !keyboardHere) nextDrop = now + (hubGone ? 1.5 : 8);
                if (keyboardHere && drops > 0 && now >= nextDrop)
                {
                    drops--;
                    var sw = Stopwatch.StartNew();
                    Keyboard.Drop();
                    Log.Write($"keyboard sent to the other computer in {sw.Elapsed.TotalSeconds:F1} s");
                    StuckKeys.Release("keyboard sent away");
                    nextDrop = clock.Elapsed.TotalSeconds + 8;
                }

                // Not while the KVM is away (unless asked to by hand): the other computer is taking the trackpad.
                if (wantPaired && (present || manual) && now >= nextTry)
                {
                    bool ok = Connect();
                    if (ok) manual = false;
                    // Retry quickly while the other computer may still be letting go, then less and less often.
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
        if (Usb.TrackpadOnCable) { SetStatus("Trackpad connected by cable"); return true; }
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
