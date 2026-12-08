using System.Diagnostics;

namespace TrackpadSwitch;

internal static class Program
{
    [STAThread]
    static int Main(string[] args)
    {
        ApplicationConfiguration.Initialize();
        // From the keep-alive task: start only if the app has stopped on its own.
        bool background = args.Length > 0 && args[0] == "--background";
        if (background)
        {
            if (Mutex.TryOpenExisting(Installer.MutexName, out var running)) { running.Dispose(); return 0; }
            if (File.Exists(Installer.QuitByUserFile) || !Installer.IsRunningInstalled) return 0;
            args = [];
        }
        if (args.Length > 0)
        {
            if (args[0] != "--uninstall") return Command(args);
            if (MessageBox.Show("Remove Trackpad Switch from this PC?", "Trackpad Switch", MessageBoxButtons.OKCancel, MessageBoxIcon.Question) == DialogResult.OK)
                Installer.Uninstall();
            return 0;
        }

        var config = Config.Load();
        if (!Installer.IsRunningInstalled) return InstallAndStart(config);

        using var mutex = new Mutex(true, Installer.MutexName, out bool first);
        if (!first) // already running: show its setup window
        {
            if (background) return 0;
            using var show = new EventWaitHandle(false, EventResetMode.AutoReset, Installer.ShowSetupEvent);
            show.Set();
            return 0;
        }
        try { File.Delete(Installer.QuitByUserFile); } catch { }
        if (background) Log.Write("started again by the keep-alive task (the app had stopped)");
        Installer.StartsAtSignIn = Installer.StartsAtSignIn; // creates the keep-alive task on copies installed before it existed

        // So that a crash leaves a reason in the log.
        Application.SetUnhandledExceptionMode(UnhandledExceptionMode.CatchException);
        Application.ThreadException += (_, e) => Log.Write("error in the tray: " + e.Exception);
        AppDomain.CurrentDomain.UnhandledException += (_, e) => Log.Write("crashed: " + e.ExceptionObject);
        Application.Run(new TrayApp(config));
        Log.Write("stopped");
        return 0;
    }

    /// <summary>Started from a download: set up if needed, install a copy (or upgrade the one that's there), and start it.</summary>
    static int InstallAndStart(Config config)
    {
        bool start = Installer.StartsAtSignIn;
        if (!config.Complete)
        {
            using var setup = new SetupForm(config, installing: true);
            if (setup.ShowDialog() != DialogResult.OK) return 0;
            start = setup.StartAtSignIn;
        }
        try
        {
            Installer.StopRunning();
            Installer.Install();
            Installer.StartsAtSignIn = start;
            Process.Start(new ProcessStartInfo(Installer.InstalledExe) { UseShellExecute = true });
            return 0;
        }
        catch (Exception ex)
        {
            MessageBox.Show("Trackpad Switch couldn't be installed:\n\n" + ex.Message, "Trackpad Switch", MessageBoxButtons.OK, MessageBoxIcon.Error);
            return 1;
        }
    }

    // For testing (pipe the output to see it):
    //   TrackpadSwitch scan              list Bluetooth devices: known ones, and any discoverable right now
    //   TrackpadSwitch pair [seconds]    wait for a trackpad to become discoverable, then pair it
    //   TrackpadSwitch unpair            forget the trackpad on this PC
    //   TrackpadSwitch test              check the KVM detection and the Mac command
    //   TrackpadSwitch preview <png>     save a picture of the setup window
    static int Command(string[] args)
    {
        var clock = Stopwatch.StartNew();
        void Say(string s) => Console.WriteLine($"[{clock.Elapsed.TotalSeconds,6:F1}s] {s}");
        try
        {
            switch (args[0].ToLowerInvariant())
            {
                case "scan":
                    foreach (var d in Bluetooth.Find(inquiry: true)) Say(d.ToString());
                    Say("scan finished");
                    return 0;

                case "pair":
                {
                    int seconds = args.Length > 1 && int.TryParse(args[1], out int n) ? n : 240;
                    Say($"looking for a trackpad for up to {seconds} s");
                    while (clock.Elapsed.TotalSeconds < seconds)
                    {
                        var found = Bluetooth.Find(inquiry: true).Where(d => d.IsTrackpad).ToList();
                        if (found.Count > 1) { Say("more than one trackpad found, so not pairing any of them"); return 2; }
                        if (found.Count == 1)
                        {
                            Say("found " + found[0]);
                            if (found[0].Authenticated) { Say("already paired"); return 0; }
                            try { Bluetooth.Pair(found[0], Say); Say("paired"); return 0; }
                            catch (InvalidOperationException ex) { Say(ex.Message + " (trying again)"); }
                        }
                        Thread.Sleep(500);
                    }
                    Say("no trackpad could be paired in time");
                    return 1;
                }

                case "unpair":
                {
                    var known = Bluetooth.Find(inquiry: false).Where(d => d.IsTrackpad && d.Authenticated).ToList();
                    if (known.Count != 1) { Say(known.Count == 0 ? "no trackpad is paired here" : "more than one trackpad is paired; not removing any"); return 1; }
                    Bluetooth.Remove(known[0]);
                    Say("removed " + known[0]);
                    return 0;
                }

                case "test":
                    return SelfTest.Run();

                case "preview":
                {
                    using var form = new SetupForm(Config.Load(), installing: true) { StartPosition = FormStartPosition.Manual, Location = new Point(-20000, -20000), ShowInTaskbar = false };
                    form.Show();
                    Application.DoEvents();
                    using var bmp = new Bitmap(form.Width, form.Height);
                    form.DrawToBitmap(bmp, new Rectangle(Point.Empty, form.Size));
                    bmp.Save(args[1]);
                    return 0;
                }

                default:
                    Say("commands: scan | pair [seconds] | unpair | test | preview <png>");
                    return 64;
            }
        }
        catch (Exception ex)
        {
            Say("failed: " + ex);
            return 1;
        }
    }
}

/// <summary>Checks that don't touch Bluetooth or any device.</summary>
internal static class SelfTest
{
    public static int Run()
    {
        int failed = 0;
        void Check(string what, bool ok) { Console.WriteLine((ok ? "ok    " : "FAIL  ") + what); if (!ok) failed++; }

        // Made-up setup: everything but the mouse is plugged into the KVM.
        const string dock = "VID_17E9&PID_600B", hub = "VID_05E3&PID_0610", keyboard = "VID_04FE&PID_0021", mouse = "VID_1532&PID_00E6", trackpad = "VID_05AC&PID_0324";
        string Name(string id) => id == hub ? "USB2.0 Hub" : id == keyboard ? "Keyboard" : "Device";
        HashSet<string> all = new() { dock, hub, keyboard, mouse, trackpad }, away = new() { mouse };

        var d = new KvmDetector(all);
        d.Update(all, 0, Name);
        Check("waits while nothing changes", d.State == KvmDetector.Step.SwitchAway);
        d.Update(away, 3, Name);
        Check("notices the KVM leaving", d.State == KvmDetector.Step.SwitchBack);
        d.Update(new() { mouse, hub }, 20, Name);
        Check("notices it coming back", d.State == KvmDetector.Step.Settling);
        d.Update(all, 22, Name);
        Check("waits for slow devices", d.State == KvmDetector.Step.Settling);
        d.Update(all, 26, Name);
        Check("prefers the dock, hub last", d.State == KvmDetector.Step.Done && d.Moved.SequenceEqual(new[] { dock, keyboard, hub }));
        Check("ignores what stayed, and the trackpad itself", !d.Moved.Contains(mouse) && !d.Moved.Contains(trackpad));

        Check("Mac command carries both values", SetupForm.MacCommand("AA:BB:CC:DD:EE:FF", dock).EndsWith(" trackpad-switch aa-bb-cc-dd-ee-ff 17e9:600b"));
        Check("lists USB devices", Usb.Connected().All(id => id.StartsWith("VID_"))); // a build server may have none
        Check("a made-up device isn't present", !Usb.Present(@"USB\VID_FFFF&PID_FFFF") && !Usb.Present(""));
        Check("a Magic Trackpad is recognised by class", new BtDevice(1, "Renamed", 0x002594, false, false, false).IsTrackpad);
        Check("a game controller isn't a trackpad", !new BtDevice(1, "DualSense", 0x002508, false, false, false).IsTrackpad);

        // Keeping a released trackpad awake until another computer takes it.
        var k = new KeepAwake();
        Check("keep-awake: nothing before a release", !k.Due(100));
        k.Released(0);
        Check("keep-awake: not in the first 25 s", !k.Due(24.6));
        Check("keep-awake: tries at 25 s", k.Due(25));
        k.KeptAwake(33);
        Check("keep-awake: then every 25 s", !k.Due(57.9) && k.Due(58) && k.Count == 1);
        k.KeptAwake(3600);
        Check("keep-awake: no time limit (still going after an hour)", !k.Due(3624) && k.Due(3625) && k.Active);
        k.Released(4000); k.Stop();
        Check("keep-awake: stops when another computer has it", !k.Due(4100));
        Console.WriteLine($"      (this PC has a Bluetooth adapter: {(Bluetooth.RadioPresent() ? "yes" : "no")})");

        // Right after pairing: the connection must stay.
        var s = new Settle();
        Check("settle: nothing before a pairing", s.Check(0, true, false) == Settle.Result.None);
        s.Paired(0);
        Check("settle: waits for the connection", s.Check(0.4, true, false) == Settle.Result.None && s.Check(0.8, true, false) == Settle.Result.None);
        Check("settle: notes the connection once", s.Check(1.2, true, true) == Settle.Result.Connected && s.ConnectedAfter == 1.2 &&
                                                  s.Check(1.6, true, true) == Settle.Result.None);
        Check("settle: a blip under a second isn't a drop", s.Check(2.0, true, false) == Settle.Result.None &&
                                                           s.Check(2.4, true, true) == Settle.Result.None);
        Check("settle: a drop is caught", s.Check(3.0, true, false) == Settle.Result.None && s.Check(4.4, true, false) == Settle.Result.Dropped && !s.Active);
        s.Paired(10);
        Check("settle: never seen connected is only noted, never re-paired",
              Enumerable.Range(1, 37).All(i => s.Check(10 + i * 0.4, true, false) == Settle.Result.None) &&
              s.Check(25.2, true, false) == Settle.Result.NeverConnected && !s.Active);
        s.Paired(30); s.Check(31, true, true);
        Check("settle: after 15 s a switched-off trackpad isn't chased", s.Check(45.5, true, false) == Settle.Result.None && !s.Active);
        s.Paired(50);
        Check("settle: stops if it was released meanwhile", s.Check(51, false, false) == Settle.Result.None && !s.Active);
        Console.WriteLine(failed + " failed");
        return failed;
    }
}
