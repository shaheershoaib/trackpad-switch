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
/// When to check that a released trackpad was taken. A released trackpad that nobody pairs stops answering between 33 s and
/// 64 s later, until it's woken by hand. That happens when the KVM goes to a computer that can't take it (off, asleep,
/// restarting, or a Mac whose WindowServer just crashed). So 25 s after releasing it, this PC tries to pair it again; if that
/// works nobody had it: hold it 3 s, release it, and repeat every 25 s for as long as the KVM is away (no time limit since
/// 2026-12-07: after a 10-minute limit the trackpad fell asleep on the Mac's side). A failed pair means another computer has
/// it: stop. No network needed.
/// </summary>
internal sealed class KeepAwake
{
    public const double FirstAfter = 25, Every = 25, HoldFor = 3;
    double releasedAt = -1, next;

    public bool Active => releasedAt >= 0;
    /// <summary>Rounds done since the release.</summary>
    public int Count { get; private set; }

    /// <summary>The trackpad was released because the KVM is on another computer.</summary>
    public void Released(double now) { releasedAt = now; next = now + FirstAfter; Count = 0; }
    public void KeptAwake(double now) { next = now + Every; Count++; }
    public void Stop() => releasedAt = -1;

    /// <summary>Whether a round is due.</summary>
    public bool Due(double now) => Active && now >= next;
}

/// <summary>
/// The 15 s after a fresh pairing. On 2026-12-07 the trackpad ended its new connection to the Mac 0.36 s after it was made,
/// and nothing paired it again until the next switch. So: once Windows has shown it connected, a reading of "not connected"
/// that lasts over a second means it dropped, and it's paired again. Only after it has been seen connected, so a Windows
/// that doesn't report the connection can't cause a loop. After 15 s a trackpad switched off isn't chased.
/// </summary>
internal sealed class Settle
{
    public const double Window = 15, DropAfter = 1.2;
    public enum Result { None, Connected, Dropped, NeverConnected }
    double pairedAt = -1, downSince = -1;
    bool seen;

    public bool Active => pairedAt >= 0;
    public double ConnectedAfter { get; private set; }

    public void Paired(double now) { pairedAt = now; downSince = -1; seen = false; }

    public Result Check(double now, bool paired, bool connected)
    {
        if (!Active) return Result.None;
        if (!paired) { pairedAt = -1; return Result.None; } // released meanwhile
        if (now - pairedAt > Window) { pairedAt = -1; return seen ? Result.None : Result.NeverConnected; }
        if (connected)
        {
            downSince = -1;
            if (seen) return Result.None;
            seen = true;
            ConnectedAfter = now - pairedAt;
            return Result.Connected;
        }
        if (!seen) return Result.None;
        if (downSince < 0) { downSince = now; return Result.None; }
        if (now - downSince < DropAfter) return Result.None;
        pairedAt = -1;
        return Result.Dropped;
    }
}

/// <summary>
/// Follows the KVM: when it's on this PC the trackpad is paired here; when it leaves, the trackpad is released so the
/// computer it went to can take it (a Magic Trackpad only remembers one computer, so each swap is a fresh pairing, about 5 s).
/// </summary>
internal sealed class Switcher(Config config)
{
    volatile bool running = true, automatic = true;
    volatile int request; // 1 = connect now, 2 = release now

    public event Action<string>? StatusChanged;
    /// <summary>Something the user has to act on (shown as a notification).</summary>
    public event Action<string>? Notice;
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
        // At startup only take the trackpad if the KVM is here. With the KVM away, a trackpad still paired here (this PC was shut
        // down holding it) is released after the startup wait, so the computer with the KVM can take it.
        bool here = KvmHere(), wantPaired = here, manual = false;
        Log.Write($"started {Installer.Version}; KVM is {(here ? "on this PC" : "on another computer")}, trackpad {config.Trackpad}");
        if (!here) SetStatus("KVM is on another computer");
        var clock = Stopwatch.StartNew();
        double lastTick = 0, awaySince = -1, graceUntil = 15, nextTry = 0, arrivedAt = 0, startupRelease = here ? -1 : 15;
        var awake = new KeepAwake();
        var settle = new Settle();
        bool hasRadio = true;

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
                    awake.Stop();
                    Log.Write("KVM arrived");
                    if (automatic) { wantPaired = true; nextTry = 0; arrivedAt = now; }
                }
                else if (!present && here && now - awaySince > 1.2 && now > graceUntil)
                {
                    here = false;
                    Log.Write("KVM left");
                    if (automatic) { wantPaired = false; if (Release()) awake.Released(clock.Elapsed.TotalSeconds); }
                    if (automatic) SetStatus("KVM is on another computer");
                }

                if (startupRelease >= 0 && now >= startupRelease)
                {
                    startupRelease = -1;
                    if (!here && !present && automatic && !manual && Release())
                    {
                        Log.Write("released the trackpad after starting: the KVM is on another computer");
                        awake.Released(clock.Elapsed.TotalSeconds);
                    }
                }

                // No Bluetooth adapter at all (it dropped off after a crash on 2026-12-07): nothing can pair, so say why once
                // instead of failing every half second, and wait for it to come back.
                bool radio = Bluetooth.RadioPresent();
                if (radio != hasRadio)
                {
                    hasRadio = radio;
                    if (!radio)
                    {
                        Log.Write("this PC's Bluetooth adapter is missing (Windows doesn't see it): nothing can pair until it's back. " +
                                  "A full power-off (shut down, power supply off for 30 s) usually brings it back");
                        SetStatus("Bluetooth adapter missing: shut down and switch the power off");
                        Notice?.Invoke("This PC's Bluetooth adapter is missing, so the trackpad and keyboard can't connect. " +
                                       "Shut down, switch the power supply off for 30 seconds, then turn the PC back on.");
                    }
                    else
                    {
                        Log.Write("the Bluetooth adapter is back");
                        SetStatus(here ? "Connecting the trackpad…" : "KVM is on another computer");
                        nextTry = 0; arrivedAt = now;
                    }
                }
                if (!radio) continue; // (lastTick is set in the finally below)

                // The KVM went to a computer that hasn't taken the trackpad (off, asleep, crashed): keep it from going deaf.
                if (awake.Due(now) && !here && !present && automatic && !manual)
                {
                    if (KeepAwakeOnce(awake.Count)) awake.KeptAwake(clock.Elapsed.TotalSeconds);
                    else awake.Stop();
                }

                // Just paired: make sure the connection stays (it can end right after it's made, seen on the Mac 2026-12-07).
                if (settle.Active)
                {
                    var d = config.Address == 0 ? null : Bluetooth.Get(config.Address);
                    switch (settle.Check(now, d is { Authenticated: true }, d is { Connected: true }))
                    {
                        case Settle.Result.Connected:
                            Log.Write($"trackpad connected {settle.ConnectedAfter:F1} s after pairing");
                            break;
                        case Settle.Result.Dropped:
                            Log.Write("the trackpad dropped right after connecting; pairing it again");
                            if (here && wantPaired) { Release(); nextTry = 0; arrivedAt = now; }
                            break;
                        case Settle.Result.NeverConnected:
                            Log.Write("Windows never showed the trackpad as connected after pairing (only noted)");
                            break;
                    }
                }

                // Not while the KVM is away (unless asked to by hand): the other computer is taking the trackpad.
                if (wantPaired && (present || manual) && now >= nextTry)
                {
                    bool ok = Connect(out bool fresh);
                    if (fresh) settle.Paired(clock.Elapsed.TotalSeconds);
                    if (ok) manual = false;
                    // Retry quickly while the other computer may still be letting go, then less and less often.
                    double t = clock.Elapsed.TotalSeconds, waited = t - arrivedAt;
                    nextTry = t + (ok ? 5 : waited < 90 ? 0.5 : waited < 900 ? 10 : 60);
                    if (!ok && waited > 25) SetStatus("Trackpad not found: turn it off and on");
                }
            }
            catch (Exception ex) { Log.Write("error: " + ex.Message); }
            finally { lastTick = clock.Elapsed.TotalSeconds; } // after the work, so slow Bluetooth calls don't look like a sleep
        }
    }

    /// <summary>Make sure the trackpad is paired here. True if it is (or if it's plugged in by cable).</summary>
    bool Connect(out bool fresh)
    {
        fresh = false;
        if (config.Address == 0) { SetStatus("No trackpad set up"); return true; }
        if (Usb.TrackpadOnCable) { SetStatus("Trackpad connected by cable"); return true; }
        if (Bluetooth.Get(config.Address) is { Authenticated: true }) { SetStatus("Trackpad connected to this PC"); return true; }

        if (!Status.StartsWith("Trackpad not found")) SetStatus("Connecting the trackpad…");
        using var busy = BluetoothLock.Take(TimeSpan.FromSeconds(3));
        if (busy == null) { Log.Write("Bluetooth is busy (another app is changing it), trying again shortly"); return false; }
        var sw = Stopwatch.StartNew();
        try
        {
            Bluetooth.Pair(new BtDevice(config.Address, "", 0, false, false, false), _ => { });
            Log.Write($"trackpad paired in {sw.Elapsed.TotalSeconds:F1} s");
            SetStatus("Trackpad connected to this PC");
            fresh = true;
            return true;
        }
        catch (InvalidOperationException ex)
        {
            Log.Write($"not yet ({sw.Elapsed.TotalSeconds:F1} s): {ex.Message}");
            return false;
        }
    }

    /// <summary>Unpair the trackpad here. True if it was paired and has been released.</summary>
    bool Release()
    {
        if (config.Address == 0 || Bluetooth.Get(config.Address) is not { Authenticated: true } device) return false;
        using var busy = BluetoothLock.Take(TimeSpan.FromSeconds(15));
        if (busy == null) Log.Write("Bluetooth stayed busy for 15 s; releasing the trackpad anyway");
        var sw = Stopwatch.StartNew();
        Bluetooth.Remove(device);
        Log.Write($"trackpad released in {sw.Elapsed.TotalSeconds:F1} s");
        SetStatus("Trackpad released");
        return true;
    }

    /// <summary>
    /// One keep-awake round (see KeepAwake): pair the trackpad here; if that works nobody had taken it, so hold it 3 s and
    /// release it again. False means stop: the pair failed, so another computer has it (or it's already deaf), or it can't
    /// be checked. Holds the shared lock throughout, so HHKB Switch never restarts Bluetooth in the middle of it.
    /// </summary>
    bool KeepAwakeOnce(int round)
    {
        if (config.Address == 0 || Usb.TrackpadOnCable || Bluetooth.Get(config.Address) is { Authenticated: true }) return false;
        using var busy = BluetoothLock.Take(TimeSpan.FromSeconds(3));
        if (busy == null) return true; // another app is changing Bluetooth: try again next round
        var sw = Stopwatch.StartNew();
        try { Bluetooth.Pair(new BtDevice(config.Address, "", 0, false, false, false), _ => { }); }
        catch (InvalidOperationException ex)
        {
            Log.Write($"the trackpad didn't answer here ({sw.Elapsed.TotalSeconds:F1} s, {ex.Message}): another computer has it");
            return false;
        }
        Log.Write(round == 0 ? "nobody took the trackpad: keeping it awake (paired it again, releasing it in 3 s, every 25 s)"
                             : $"still nobody has the trackpad: kept it awake ({round + 1})");
        for (var hold = Stopwatch.StartNew(); hold.Elapsed.TotalSeconds < KeepAwake.HoldFor; Thread.Sleep(200))
        {
            if (KvmHere())
            {
                // Releasing now would only mean pairing it again in 5 s.
                Log.Write("the KVM came back during the keep-awake round: keeping the trackpad");
                return false;
            }
        }
        Release();
        return true;
    }

    void SetStatus(string s)
    {
        if (s == Status) return;
        Status = s;
        StatusChanged?.Invoke(s);
    }
}
