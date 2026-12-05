using System.Diagnostics;
using System.Runtime.InteropServices;
using Microsoft.Win32;

namespace TrackpadSwitch;

/// <summary>Per-user install: no admin rights, no installer framework. The exe copies itself into place.</summary>
internal static class Installer
{
    public const string RepoUrl = "https://github.com/shaheershoaib/trackpad-switch";
    public const string MacScriptUrl = "https://raw.githubusercontent.com/shaheershoaib/trackpad-switch/main/mac/install.sh";
    public const string DriverUrl = "https://github.com/vitoplantamura/MagicTrackpad2ForWindows/releases";
    public const string ExitEvent = @"Local\TrackpadSwitch.Exit", ShowSetupEvent = @"Local\TrackpadSwitch.ShowSetup", MutexName = @"Local\TrackpadSwitch";

    const string UninstallKey = @"Software\Microsoft\Windows\CurrentVersion\Uninstall\TrackpadSwitch";
    const string RunKey = @"Software\Microsoft\Windows\CurrentVersion\Run", RunName = "TrackpadSwitch";

    public static string InstallDir => Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData), "Programs", "TrackpadSwitch");
    public static string InstalledExe => Path.Combine(InstallDir, "TrackpadSwitch.exe");
    static string Shortcut => Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.Programs), "Trackpad Switch.lnk");

    public static bool IsRunningInstalled =>
        string.Equals(Path.GetFullPath(Environment.ProcessPath!), Path.GetFullPath(InstalledExe), StringComparison.OrdinalIgnoreCase);

    public static string Version => Application.ProductVersion.Split('+')[0];

    public static bool StartsAtSignIn
    {
        get { using var k = Registry.CurrentUser.OpenSubKey(RunKey); return k?.GetValue(RunName) != null; }
        set
        {
            using var k = Registry.CurrentUser.CreateSubKey(RunKey);
            if (value) k.SetValue(RunName, $"\"{InstalledExe}\"");
            else k.DeleteValue(RunName, throwOnMissingValue: false);
            KeepAlive = value;
        }
    }

    /// <summary>
    /// Written when the user quits from the tray, so the keep-alive task leaves the app closed until it's started again.
    /// </summary>
    public static string QuitByUserFile => Path.Combine(Log.Dir, "quit-by-user");

    const string KeepAliveTask = "Trackpad Switch keep-alive";

    /// <summary>
    /// A per-user scheduled task that starts the app again within a minute if it ever stops on its own (no admin rights
    /// needed). It runs the app with --background, which does nothing if it's already running or the user quit it.
    /// </summary>
    static bool KeepAlive
    {
        set
        {
            try
            {
                string args = value
                    ? $"/Create /F /TN \"{KeepAliveTask}\" /SC MINUTE /MO 1 /TR \"\\\"{InstalledExe}\\\" --background\""
                    : $"/Delete /F /TN \"{KeepAliveTask}\"";
                using var p = Process.Start(new ProcessStartInfo("schtasks.exe", args)
                {
                    CreateNoWindow = true, UseShellExecute = false, RedirectStandardOutput = true, RedirectStandardError = true,
                });
                p?.WaitForExit(10000);
                if (value && p?.ExitCode != 0) Log.Write("keep-alive task: " + p?.StandardError.ReadToEnd().Trim());
            }
            catch (Exception ex) { Log.Write("keep-alive task: " + ex.Message); }
        }
    }

    public static void Install()
    {
        Directory.CreateDirectory(InstallDir);
        foreach (var f in Directory.GetFiles(InstallDir))
            try { File.Delete(f); } catch { /* in use: overwritten below or harmless */ }
        for (int attempt = 1; ; attempt++) // the old copy may still be shutting down
        {
            try { File.Copy(Environment.ProcessPath!, InstalledExe, overwrite: true); break; }
            catch (Exception ex) when (attempt < 40 && ex is IOException or UnauthorizedAccessException) { Thread.Sleep(250); }
        }
        CreateShortcut();

        using var k = Registry.CurrentUser.CreateSubKey(UninstallKey);
        k.SetValue("DisplayName", "Trackpad Switch");
        k.SetValue("DisplayVersion", Version);
        k.SetValue("Publisher", "Trackpad Switch");
        k.SetValue("DisplayIcon", InstalledExe);
        k.SetValue("InstallLocation", InstallDir);
        k.SetValue("UninstallString", $"\"{InstalledExe}\" --uninstall");
        k.SetValue("URLInfoAbout", RepoUrl);
        k.SetValue("NoModify", 1, RegistryValueKind.DWord);
        k.SetValue("NoRepair", 1, RegistryValueKind.DWord);
        k.SetValue("EstimatedSize", (int)(new FileInfo(InstalledExe).Length / 1024), RegistryValueKind.DWord);
        Log.Write($"installed {Version}");
    }

    /// <summary>Remove everything the app added. The trackpad stays paired. The folder goes once this process has exited.</summary>
    public static void Uninstall()
    {
        StopRunning();
        StartsAtSignIn = false;
        try { File.Delete(Shortcut); } catch { }
        try { Registry.CurrentUser.DeleteSubKeyTree(UninstallKey, false); } catch { }
        try { Directory.Delete(Log.Dir, true); } catch { }
        Process.Start(new ProcessStartInfo("cmd.exe", $"/c timeout /t 2 /nobreak >nul & rmdir /s /q \"{InstallDir}\"")
        {
            CreateNoWindow = true, UseShellExecute = false, WindowStyle = ProcessWindowStyle.Hidden,
        });
    }

    /// <summary>Ask the installed copy to exit, and end it if it doesn't within a few seconds.</summary>
    public static void StopRunning()
    {
        try { using var e = new EventWaitHandle(false, EventResetMode.AutoReset, ExitEvent); e.Set(); } catch { }
        foreach (var p in Process.GetProcessesByName("TrackpadSwitch").Where(p => p.Id != Environment.ProcessId))
            using (p)
                try
                {
                    if (!string.Equals(p.MainModule?.FileName, InstalledExe, StringComparison.OrdinalIgnoreCase)) continue;
                    if (!p.WaitForExit(6000)) { p.Kill(); p.WaitForExit(3000); }
                }
                catch { /* already gone */ }
    }

    static void CreateShortcut()
    {
        try
        {
            var type = Type.GetTypeFromProgID("WScript.Shell");
            if (type == null) return;
            dynamic shell = Activator.CreateInstance(type)!;
            dynamic sc = shell.CreateShortcut(Shortcut);
            sc.TargetPath = InstalledExe;
            sc.WorkingDirectory = InstallDir;
            sc.Description = "Your trackpad follows your KVM";
            sc.IconLocation = InstalledExe + ",0";
            sc.Save();
            Marshal.FinalReleaseComObject(sc);
            Marshal.FinalReleaseComObject(shell);
        }
        catch (Exception ex) { Log.Write("shortcut failed: " + ex.Message); }
    }
}
