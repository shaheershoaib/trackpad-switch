using System.Diagnostics;

namespace TrackpadSwitch;

/// <summary>Finds the trackpad and something the KVM moves, then shows the command that sets up the Mac.</summary>
internal sealed class SetupForm : Form
{
    sealed record Option(string Value, string Text) { public override string ToString() => Text; }

    static readonly Color Quiet = Color.FromArgb(88, 88, 96);

    readonly Config config;
    readonly FlowLayoutPanel body = new() { FlowDirection = FlowDirection.TopDown, WrapContents = false, AutoSize = true, AutoSizeMode = AutoSizeMode.GrowAndShrink, Dock = DockStyle.Fill };
    readonly ComboBox trackpads = Combo(), devices = Combo();
    readonly Button find = new() { Text = "Find", AutoSize = true }, detect = new() { Text = "Detect my KVM", AutoSize = true };
    readonly Label trackpadNote = Note(""), kvmNote = Note("");
    readonly TextBox command = new() { ReadOnly = true, Multiline = true, Width = 560, Height = 62, Font = new Font("Consolas", 9.5f), BackColor = Color.White };
    readonly Button copy = new() { Text = "Copy", AutoSize = true, Margin = new Padding(0, 6, 0, 0) };
    readonly CheckBox startup = new() { Text = "Start Trackpad Switch when I sign in", AutoSize = true, Checked = true, Margin = new Padding(0, 18, 0, 0) };
    readonly Button finish = new() { AutoSize = true, Padding = new Padding(10, 2, 10, 2), DialogResult = DialogResult.OK };
    readonly System.Windows.Forms.Timer timer = new() { Interval = 500 };
    readonly Stopwatch clock = Stopwatch.StartNew();
    KvmDetector? detector;

    public bool StartAtSignIn => startup.Checked;

    public SetupForm(Config config, bool installing)
    {
        this.config = config;
        Text = "Trackpad Switch setup";
        Icon = TrayApp.AppIcon;
        FormBorderStyle = FormBorderStyle.FixedDialog;
        MaximizeBox = MinimizeBox = false;
        StartPosition = FormStartPosition.CenterScreen;
        AutoScaleMode = AutoScaleMode.Dpi;
        Font = new Font("Segoe UI", 10f);
        AutoSize = true;
        AutoSizeMode = AutoSizeMode.GrowAndShrink;
        Padding = new Padding(22);
        if (!installing) startup.Checked = Installer.StartsAtSignIn;

        body.Controls.Add(new Label { Text = "Your trackpad follows your KVM", Font = new Font("Segoe UI Semibold", 15f), AutoSize = true, Margin = new Padding(0, 0, 0, 4) });

        Heading("1.  Choose your trackpad");
        body.Controls.Add(Row(trackpads, find));
        body.Controls.Add(trackpadNote);

        Heading("2.  Find your KVM");
        body.Controls.Add(Note("Click Detect, switch your KVM to the other computer, wait 5 seconds, then switch back here."));
        body.Controls.Add(Row(devices, detect));
        body.Controls.Add(kvmNote);

        Heading("3.  Set up the other computer");
        body.Controls.Add(Note("On a Mac, open Terminal and paste this. It needs Homebrew (brew.sh). On another Windows PC, run this app there too."));
        body.Controls.Add(command);
        body.Controls.Add(copy);
        body.Controls.Add(startup);

        finish.Text = installing ? "Install and start" : "Save";
        var cancel = new Button { Text = "Cancel", AutoSize = true, DialogResult = DialogResult.Cancel };
        var buttons = new FlowLayoutPanel { FlowDirection = FlowDirection.RightToLeft, AutoSize = true, Anchor = AnchorStyles.Right, Margin = new Padding(0, 16, 0, 0) };
        buttons.Controls.Add(finish);
        buttons.Controls.Add(cancel);
        body.Controls.Add(buttons);
        Controls.Add(body);
        AcceptButton = finish;
        CancelButton = cancel;

        trackpads.SelectedIndexChanged += (_, _) => UpdateReady();
        devices.SelectedIndexChanged += (_, _) => UpdateReady();
        find.Click += async (_, _) => await FindTrackpads();
        detect.Click += (_, _) => StartDetecting();
        copy.Click += (_, _) => { Clipboard.SetText(command.Text); copy.Text = "Copied"; };
        finish.Click += (_, _) => Save();
        timer.Tick += (_, _) => Detecting();
        FormClosed += (_, _) => timer.Dispose();

        ShowTrackpads(Bluetooth.Find(inquiry: false));
        if (config.KvmDevice.StartsWith(@"USB\")) SetDevices(new() { config.KvmDevice[4..] });
        UpdateReady();
        Shown += async (_, _) => { if (trackpads.Items.Count == 0) await FindTrackpads(); };
    }

    // ---------------- trackpad ----------------

    async Task FindTrackpads()
    {
        find.Enabled = false;
        trackpadNote.Text = "Looking for about 5 seconds…";
        var found = await Task.Run(() => Bluetooth.Find(inquiry: true));
        if (IsDisposed) return;
        find.Enabled = true;
        ShowTrackpads(found);
        UpdateReady();
    }

    void ShowTrackpads(List<BtDevice> found)
    {
        var options = found.Where(d => d.IsTrackpad).Select(d => new Option(d.AddressText, d.Name.Length > 0 ? d.Name : d.AddressText)).ToList();
        if (config.Trackpad.Length > 0 && options.All(o => o.Value != config.Trackpad)) options.Insert(0, new Option(config.Trackpad, "Trackpad " + config.Trackpad));
        Fill(trackpads, options, config.Trackpad);
        trackpadNote.Text =
            Usb.TrackpadOnCable ? "Unplug the trackpad's cable first, then click Find." :
            options.Count == 0 ? "None found. If it's paired with your Mac, remove it there (System Settings → Bluetooth → Forget), turn the trackpad off and on, and click Find." :
            "Windows needs the free Magic Trackpad driver for gestures (github.com/vitoplantamura/MagicTrackpad2ForWindows).";
    }

    // ---------------- KVM ----------------

    void StartDetecting()
    {
        detector = new KvmDetector(Usb.Connected());
        detect.Enabled = false;
        timer.Start();
        Detecting();
    }

    void Detecting()
    {
        if (detector == null) return;
        detector.Update(Usb.Connected(), clock.Elapsed.TotalSeconds, Usb.Name);
        kvmNote.Text = detector.State switch
        {
            KvmDetector.Step.SwitchAway => "Now switch your KVM to the other computer…",
            KvmDetector.Step.SwitchBack => "It left. Wait 5 seconds, then switch back here…",
            KvmDetector.Step.Settling => "Welcome back. Checking what moved…",
            _ => detector.Moved.Count == 0 ? "Nothing came back with the KVM. Plug a USB device into it and try again." : "Found it. Pick another device only if this one is sometimes unplugged.",
        };
        if (detector.State != KvmDetector.Step.Done) return;
        timer.Stop();
        detect.Enabled = true;
        if (detector.Moved.Count > 0) SetDevices(detector.Moved);
        detector = null;
        UpdateReady();
        Activate();
    }

    void SetDevices(List<string> ids)
    {
        Fill(devices, ids.Select(id => new Option(id, Usb.Name(id))).ToList(), ids[0]);
    }

    // ---------------- result ----------------

    void UpdateReady()
    {
        var t = trackpads.SelectedItem as Option;
        var d = devices.SelectedItem as Option;
        bool ready = t != null && d != null;
        finish.Enabled = copy.Enabled = ready;
        copy.Text = "Copy";
        command.Text = ready ? MacCommand(t!.Value, d!.Value) : "Finish steps 1 and 2 first.";
    }

    /// <summary>One line for the Mac's Terminal, carrying the trackpad's address and the KVM's USB device.</summary>
    public static string MacCommand(string address, string usbId) =>
        $"bash -c \"$(curl -fsSL {Installer.MacScriptUrl})\" trackpad-switch {address.Replace(':', '-').ToLowerInvariant()} {usbId[4..8].ToLowerInvariant()}:{usbId[13..17].ToLowerInvariant()}";

    void Save()
    {
        config.Trackpad = ((Option)trackpads.SelectedItem!).Value;
        config.KvmDevice = @"USB\" + ((Option)devices.SelectedItem!).Value;
        config.Save();
    }

    // ---------------- layout ----------------

    void Heading(string text) => body.Controls.Add(new Label { Text = text, Font = new Font("Segoe UI Semibold", 11.5f), AutoSize = true, Margin = new Padding(0, 18, 0, 4) });

    static Label Note(string text) => new() { Text = text, AutoSize = true, MaximumSize = new Size(560, 0), ForeColor = Quiet, Margin = new Padding(0, 2, 0, 4) };

    static ComboBox Combo() => new() { DropDownStyle = ComboBoxStyle.DropDownList, Width = 400, Margin = new Padding(0, 3, 10, 3) };

    static FlowLayoutPanel Row(params Control[] controls)
    {
        var row = new FlowLayoutPanel { AutoSize = true, WrapContents = false, Margin = new Padding(0, 2, 0, 2) };
        row.Controls.AddRange(controls);
        return row;
    }

    static void Fill(ComboBox box, List<Option> options, string selected)
    {
        box.Items.Clear();
        box.Items.AddRange(options.ToArray<object>());
        int i = options.FindIndex(o => o.Value == selected);
        if (options.Count > 0) box.SelectedIndex = Math.Max(0, i);
    }
}
