using System.Diagnostics;
using System.IO;
using Microsoft.Win32;

namespace Vitrio;

/// <summary>
/// The copy that VitrioSetup.exe put in place. The setup (tools/setup.iss) copies the file and makes the shortcuts; what only the
/// program knows about is done here, by the program itself: --setup-done after installing, --setup-remove before it's taken away.
/// </summary>
static class Installed
{
    const string Key = @"SOFTWARE\Microsoft\Windows\CurrentVersion\Uninstall\{7C1B4E52-93A6-4D0E-8F27-5A1D6E0B9C34}_is1";
    /// <summary>Set by the setup: close, there's a new file to put in place.</summary>
    public const string QuitEvent = @"Global\Vitrio_Quit";

    static RegistryKey? Entry(bool write = false)
    {
        using var root = RegistryKey.OpenBaseKey(RegistryHive.LocalMachine, RegistryView.Registry64);
        return root.OpenSubKey(Key, write);
    }

    /// <summary>The installed file, or null.</summary>
    static string? Place()
    {
        try
        {
            using var k = Entry();
            string? file = k?.GetValue("InstallLocation") is string dir && dir != "" ? Path.Combine(dir, Renamed.New) : null;
            return File.Exists(file) ? file : null;
        }
        catch (Exception) { return null; }
    }

    /// <summary>A copy that was once downloaded and is started again, although the program is installed: the installed one goes on, unless it's older.</summary>
    public static bool HandOver(string exe, string[] args, string? installed = null)
    {
        try
        {
            installed ??= Place();
            if (installed == null || Renamed.Full(installed).Equals(Renamed.Full(exe), StringComparison.OrdinalIgnoreCase) || !Renamed.Ours(installed) || VersionOf(installed) < VersionOf(exe)) return false;
            var go = new ProcessStartInfo(installed) { UseShellExecute = false, WorkingDirectory = Path.GetDirectoryName(installed)! };
            foreach (var a in args) go.ArgumentList.Add(a);
            using var p = Process.Start(go);
            return p != null;
        }
        catch (Exception ex) { App.Note(ex); return false; }
    }

    static Version VersionOf(string file) => Version.TryParse(FileVersionInfo.GetVersionInfo(file).FileVersion, out var v) ? v : new();

    /// <summary>The program updates itself, so it also keeps the number right that Windows shows in its list of apps.</summary>
    public static void TellWindows()
    {
        string exe = Environment.ProcessPath ?? "";
        if (Place() is not { } file || !Renamed.Full(file).Equals(Renamed.Full(exe), StringComparison.OrdinalIgnoreCase)) return;
        using var k = Entry(true);
        string now = VersionOf(exe).ToString(3);
        if (k != null && k.GetValue("DisplayVersion") as string != now) k.SetValue("DisplayVersion", now);
    }

    /// <summary>--setup-done [folder] / --setup-remove [folder]. With a folder only the shortcuts in it are looked at and nothing else: for the test.</summary>
    public static int Run(string[] args)
    {
        string exe = Environment.ProcessPath ?? "";
        string? only = args.ElementAtOrDefault(1);
        string[] folders = only != null ? new[] { only } : Renamed.Folders, pinned = only != null ? Array.Empty<string>() : Renamed.Pinned;
        try
        {
            if (args[0] == "--setup-done") Renamed.Adopt(exe, folders, pinned);
            else
            {
                Renamed.Forget(exe, folders.Concat(pinned));
                if (only == null) { App.ForgetStartupTask(exe); PhoneServer.ForgetFirewall(); }
            }
            return 0;
        }
        catch (Exception ex) { App.Note(ex); return 1; }
    }
}
