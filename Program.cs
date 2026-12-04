using System.Diagnostics;

namespace TrackpadSwitch;

internal static class Program
{
    // No arguments: the tray app that follows the KVM. For testing (pipe the output to see it):
    //   TrackpadSwitch scan              list Bluetooth devices: known ones, and any discoverable right now
    //   TrackpadSwitch pair [seconds]    wait for a trackpad to become discoverable, then pair it
    //   TrackpadSwitch unpair            forget the trackpad on this PC
    // Only ever pairs or removes a device whose name contains "trackpad".
    [STAThread]
    static int Main(string[] args)
    {
        if (args.Length > 0) return Command(args);

        using var mutex = new Mutex(true, @"Local\TrackpadSwitch", out bool first);
        if (!first) return 0; // already running
        ApplicationConfiguration.Initialize();
        Application.Run(new TrayApp());
        return 0;
    }

    static int Command(string[] args)
    {
        var clock = Stopwatch.StartNew();
        void Say(string s) => Console.WriteLine($"[{clock.Elapsed.TotalSeconds,6:F1}s] {s}");
        static bool IsTrackpad(BtDevice d) => d.Name.Contains("trackpad", StringComparison.OrdinalIgnoreCase);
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
                        var found = Bluetooth.Find(inquiry: true).Where(IsTrackpad).ToList();
                        if (found.Count > 1)
                        {
                            Say("more than one trackpad found, so not pairing any of them:");
                            foreach (var d in found) Say("  " + d);
                            return 2;
                        }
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
                    var known = Bluetooth.Find(inquiry: false).Where(d => IsTrackpad(d) && d.Authenticated).ToList();
                    if (known.Count != 1) { Say(known.Count == 0 ? "no trackpad is paired here" : "more than one trackpad is paired; not removing any"); return 1; }
                    Bluetooth.Remove(known[0]);
                    Say("removed " + known[0]);
                    return 0;
                }

                default:
                    Say("commands: scan | pair [seconds] | unpair");
                    return 64;
            }
        }
        catch (Exception ex)
        {
            Say("failed: " + ex.Message);
            return 1;
        }
    }
}
