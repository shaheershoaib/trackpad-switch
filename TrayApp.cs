using System.Diagnostics;

namespace TrackpadSwitch;

/// <summary>Tray icon with the current state and manual controls.</summary>
internal sealed class TrayApp : ApplicationContext
{
    readonly Config config;
    readonly NotifyIcon tray;
    readonly Switcher switcher;
    readonly ToolStripMenuItem status;
    readonly SynchronizationContext ui;
    SetupForm? setup;

    public static Icon AppIcon => Icon.ExtractAssociatedIcon(Environment.ProcessPath!) ?? SystemIcons.Application;

    public TrayApp(Config config)
    {
        this.config = config;
        var menu = new ContextMenuStrip();
        _ = menu.Handle; // installs the UI thread's synchronization context
        ui = SynchronizationContext.Current ?? new WindowsFormsSynchronizationContext();

        switcher = new Switcher(config);
        status = new ToolStripMenuItem(switcher.Status) { Enabled = false };
        menu.Items.Add(status);
        menu.Items.Add(new ToolStripSeparator());
        menu.Items.Add("Connect trackpad to this PC", null, (_, _) => switcher.ConnectNow());
        menu.Items.Add("Release trackpad", null, (_, _) => switcher.ReleaseNow());
        menu.Items.Add(new ToolStripSeparator());
        menu.Items.Add(Toggle("Follow the KVM automatically", true, v => switcher.Automatic = v));
        menu.Items.Add(Toggle("Start when I sign in", Installer.StartsAtSignIn, v => Installer.StartsAtSignIn = v));
        menu.Items.Add("Set up…", null, (_, _) => ShowSetup());
        menu.Items.Add("Open log", null, (_, _) => { if (File.Exists(Log.FilePath)) Open(Log.FilePath); });
        menu.Items.Add("Project page", null, (_, _) => Open(Installer.RepoUrl));
        menu.Items.Add(new ToolStripSeparator());
        menu.Items.Add("Exit", null, (_, _) =>
        {
            Log.Write("Exit chosen from the tray menu");
            try { File.WriteAllText(Installer.QuitByUserFile, DateTime.Now.ToString("s")); } catch { }
            ExitThread();
        });

        tray = new NotifyIcon { Icon = AppIcon, Text = "Trackpad Switch", Visible = true, ContextMenuStrip = menu };
        tray.DoubleClick += (_, _) => ShowSetup();
        switcher.StatusChanged += s => ui.Post(_ =>
        {
            status.Text = s;
            var text = "Trackpad Switch: " + s;
            tray.Text = text[..Math.Min(63, text.Length)];
        }, null);
        switcher.Notice += s => ui.Post(_ => tray.ShowBalloonTip(15000, "Trackpad Switch", s, ToolTipIcon.Warning), null);

        OnSignal(Installer.ExitEvent, () => { Log.Write("asked to exit by another copy (an upgrade or the uninstaller)"); ExitThread(); });
        OnSignal(Installer.ShowSetupEvent, ShowSetup);
        switcher.Start();
    }

    /// <summary>Another copy of the app (an upgrade, the uninstaller, or a second launch) can ask for this.</summary>
    void OnSignal(string name, Action action)
    {
        var e = new EventWaitHandle(false, EventResetMode.AutoReset, name);
        new Thread(() => { while (true) { e.WaitOne(); ui.Post(_ => action(), null); } }) { IsBackground = true }.Start();
    }

    void ShowSetup()
    {
        if (setup != null) { setup.Activate(); return; }
        setup = new SetupForm(config, installing: false);
        try { if (setup.ShowDialog() == DialogResult.OK) { Installer.StartsAtSignIn = setup.StartAtSignIn; Log.Write("settings changed"); } }
        finally { setup.Dispose(); setup = null; }
    }

    static void Open(string target) => Process.Start(new ProcessStartInfo(target) { UseShellExecute = true });

    static ToolStripMenuItem Toggle(string text, bool initial, Action<bool> set)
    {
        var item = new ToolStripMenuItem(text) { Checked = initial, CheckOnClick = true };
        item.CheckedChanged += (_, _) => set(item.Checked);
        return item;
    }

    protected override void ExitThreadCore()
    {
        switcher.Stop();
        tray.Visible = false;
        tray.Dispose();
        base.ExitThreadCore();
    }
}
