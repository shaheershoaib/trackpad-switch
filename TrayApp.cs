using System.Diagnostics;
using System.Drawing.Drawing2D;
using Microsoft.Win32;

namespace TrackpadSwitch;

/// <summary>Tray icon with the current state and manual controls.</summary>
internal sealed class TrayApp : ApplicationContext
{
    const string RunKey = @"Software\Microsoft\Windows\CurrentVersion\Run", RunName = "TrackpadSwitch";

    readonly NotifyIcon tray;
    readonly Switcher switcher;
    readonly ToolStripMenuItem status;
    readonly SynchronizationContext ui;

    public TrayApp()
    {
        var menu = new ContextMenuStrip();
        _ = menu.Handle; // installs the UI thread's synchronization context
        ui = SynchronizationContext.Current ?? new WindowsFormsSynchronizationContext();

        switcher = new Switcher(Config.Load());
        status = new ToolStripMenuItem(switcher.Status) { Enabled = false };
        menu.Items.Add(status);
        menu.Items.Add(new ToolStripSeparator());
        menu.Items.Add("Connect trackpad to this PC", null, (_, _) => switcher.ConnectNow());
        menu.Items.Add("Release trackpad", null, (_, _) => switcher.ReleaseNow());
        menu.Items.Add(new ToolStripSeparator());
        menu.Items.Add(Toggle("Follow the KVM automatically", true, v => switcher.Automatic = v));
        menu.Items.Add(Toggle("Start when I sign in", StartsAtSignIn, v => StartsAtSignIn = v));
        menu.Items.Add("Open log", null, (_, _) => { if (File.Exists(Log.FilePath)) Process.Start(new ProcessStartInfo(Log.FilePath) { UseShellExecute = true }); });
        menu.Items.Add(new ToolStripSeparator());
        menu.Items.Add("Exit", null, (_, _) => ExitThread());

        tray = new NotifyIcon { Icon = MakeIcon(), Text = "Trackpad Switch", Visible = true, ContextMenuStrip = menu };
        switcher.StatusChanged += s => ui.Post(_ =>
        {
            status.Text = s;
            tray.Text = ("Trackpad Switch: " + s)[..Math.Min(63, 17 + s.Length)];
        }, null);
        switcher.Start();
    }

    static ToolStripMenuItem Toggle(string text, bool initial, Action<bool> set)
    {
        var item = new ToolStripMenuItem(text) { Checked = initial, CheckOnClick = true };
        item.CheckedChanged += (_, _) => set(item.Checked);
        return item;
    }

    static bool StartsAtSignIn
    {
        get { using var k = Registry.CurrentUser.OpenSubKey(RunKey); return k?.GetValue(RunName) != null; }
        set
        {
            using var k = Registry.CurrentUser.CreateSubKey(RunKey);
            if (value) k.SetValue(RunName, $"\"{Environment.ProcessPath}\"");
            else k.DeleteValue(RunName, throwOnMissingValue: false);
        }
    }

    static Icon MakeIcon()
    {
        using var bmp = new Bitmap(32, 32);
        using (var g = Graphics.FromImage(bmp))
        {
            g.SmoothingMode = SmoothingMode.AntiAlias;
            using var path = new GraphicsPath();
            var r = new Rectangle(3, 6, 26, 20);
            const int d = 8;
            path.AddArc(r.X, r.Y, d, d, 180, 90);
            path.AddArc(r.Right - d, r.Y, d, d, 270, 90);
            path.AddArc(r.Right - d, r.Bottom - d, d, d, 0, 90);
            path.AddArc(r.X, r.Bottom - d, d, d, 90, 90);
            path.CloseFigure();
            g.FillPath(Brushes.WhiteSmoke, path);
            using var pen = new Pen(Color.FromArgb(90, 90, 98), 2f);
            g.DrawPath(pen, path);
        }
        return Icon.FromHandle(bmp.GetHicon());
    }

    protected override void ExitThreadCore()
    {
        switcher.Stop();
        tray.Visible = false;
        tray.Dispose();
        base.ExitThreadCore();
    }
}
