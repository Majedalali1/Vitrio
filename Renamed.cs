using System.Diagnostics;
using System.IO;
using System.Runtime.InteropServices;
using System.Security.Cryptography;
using System.Text;

namespace GameHUD;

/// <summary>
/// The program was called GameHUD until 3.0. An update takes the place of the file it replaces, so on a PC that had it back then
/// the file is still GameHUD.exe. Here it gets its new name: first a copy next to it, which goes on as the program; the old file
/// goes only when nothing needs it any more. So whatever happens in between, even a power cut, one of the two always starts.
/// The folder with the settings keeps its old name: nobody sees it, and nothing in it can get lost that way.
/// </summary>
static class Renamed
{
    public const string Old = "GameHUD.exe", New = "Vitrio.exe";

    /// <summary>True if the program goes on under its new name, and this process has nothing left to do.</summary>
    public static bool MoveOver(string exe, string[] args)
    {
        if (!Path.GetFileName(exe).Equals(Old, StringComparison.OrdinalIgnoreCase)) return false;
        string to = Path.Combine(Path.GetDirectoryName(exe)!, New), half = to + ".new";
        bool made = false;
        try
        {
            if (File.Exists(to)) { if (!Same(exe, to)) return false; } // another copy of the program, not ours to replace
            else
            {
                File.Copy(exe, half, true);
                if (!Same(exe, half)) throw new IOException("the copy isn't whole");
                File.Move(half, to);
                made = true;
            }
            var go = new ProcessStartInfo(to) { UseShellExecute = false, WorkingDirectory = Path.GetDirectoryName(to)! };
            foreach (var a in args) go.ArgumentList.Add(a);
            using var p = Process.Start(go);
            return p != null;
        }
        catch (Exception ex)
        {
            App.Note(ex);
            foreach (var f in made ? new[] { half, to } : new[] { half }) try { File.Delete(f); } catch (Exception) { }
            return false; // then it stays with the old name, and tries again the next time
        }
    }

    /// <summary>Started like by a person, by Windows, or by an update: not one of the tests or helpers.</summary>
    public static bool Usual(string[] args) => args.All(a => a is "--tray" or "--updated" or "--general" or "--wait-pid" || int.TryParse(a, out _));

    /// <summary>
    /// Under the new name: shortcuts to the old file lead to the new one, then the old file goes. Returns whether nothing is left to do.
    /// </summary>
    /// <param name="needed">Whether something else, like the task that starts us with Windows, still leads to the old file.</param>
    /// <param name="pinned">Folders whose shortcuts keep their file name, because Windows finds them by it.</param>
    public static bool Finish(string exe, IEnumerable<string> folders, IEnumerable<string> pinned, Func<string, bool> needed, int tries = 10)
    {
        if (!Path.GetFileName(exe).Equals(New, StringComparison.OrdinalIgnoreCase)) return true;
        string old = Path.Combine(Path.GetDirectoryName(exe)!, Old);
        if (!File.Exists(old) || !Same(exe, old)) return true;
        bool ok = true;
        var t = new Thread(() =>
        {
            foreach (var (folder, name) in folders.Select(f => (f, true)).Concat(pinned.Select(f => (f, false))))
                foreach (var lnk in Links(folder))
                    try { Lead(lnk, old, exe, name); }
                    catch (Exception ex) { ok = false; App.Note(ex); }
        });
        t.SetApartmentState(ApartmentState.STA); // Windows' shortcuts want it so
        t.Start();
        t.Join();
        if (!ok || needed(old)) return false;
        for (int i = 0; i < tries; i++)
        {
            try { File.Delete(old); return true; }
            catch (Exception ex) when (ex is IOException or UnauthorizedAccessException) { Thread.Sleep(2000); } // a helper of the last run may still be closing
        }
        return false;
    }

    /// <summary>Where Windows and people keep shortcuts.</summary>
    public static string[] Folders => new[]
    {
        Environment.SpecialFolder.DesktopDirectory, Environment.SpecialFolder.CommonDesktopDirectory, Environment.SpecialFolder.StartMenu, Environment.SpecialFolder.CommonStartMenu,
    }.Select(Environment.GetFolderPath).Where(f => f != "").ToArray();

    public static string[] Pinned => new[] { Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.ApplicationData), @"Microsoft\Internet Explorer\Quick Launch") };

    static string[] Links(string folder)
    {
        try { return Directory.GetFiles(folder, "*.lnk", new EnumerationOptions { RecurseSubdirectories = true, MaxRecursionDepth = 4, IgnoreInaccessible = true }); }
        catch (Exception) { return Array.Empty<string>(); }
    }

    static bool Same(string a, string b)
    {
        if (new FileInfo(a).Length != new FileInfo(b).Length) return false;
        using FileStream x = Open(a), y = Open(b);
        return SHA256.HashData(x).AsSpan().SequenceEqual(SHA256.HashData(y));
        static FileStream Open(string f) => new(f, FileMode.Open, FileAccess.Read, FileShare.ReadWrite | FileShare.Delete, 1 << 20);
    }

    // ---------- shortcuts ----------

    /// <summary>If the shortcut leads to the old file, it leads to the new one from now on, with everything else in it kept.</summary>
    static void Lead(string lnk, string old, string exe, bool rename)
    {
        var link = (IShellLink)new ShellLink();
        try
        {
            var file = (System.Runtime.InteropServices.ComTypes.IPersistFile)link;
            try { file.Load(lnk, 0); } catch (Exception) { return; } // a broken shortcut, not our business
            var text = new StringBuilder(1024);
            if (link.GetPath(text, text.Capacity, 0, 4 /* as written */) < 0 || !Full(text.ToString()).Equals(Full(old), StringComparison.OrdinalIgnoreCase)) return;
            Marshal.ThrowExceptionForHR(link.SetPath(exe));
            text.Clear();
            if (link.GetIconLocation(text, text.Capacity, out int icon) >= 0 && Full(text.ToString()).Equals(Full(old), StringComparison.OrdinalIgnoreCase)) Marshal.ThrowExceptionForHR(link.SetIconLocation(exe, icon));
            file.Save(lnk, true);
        }
        finally { Marshal.FinalReleaseComObject(link); }
        string better = Path.Combine(Path.GetDirectoryName(lnk)!, "Vitrio.lnk");
        if (rename && Path.GetFileName(lnk).Equals("GameHUD.lnk", StringComparison.OrdinalIgnoreCase) && !File.Exists(better)) File.Move(lnk, better);
    }

    /// <summary>The whole path: Windows writes C:\Users\SOMEBO~1 for some, and it's the same folder.</summary>
    static string Full(string path)
    {
        var text = new StringBuilder(1024);
        path = Environment.ExpandEnvironmentVariables(path);
        return GetLongPathNameW(path, text, text.Capacity) is > 0 and < 1024 ? text.ToString() : path;
    }

    [DllImport("kernel32.dll", CharSet = CharSet.Unicode)] static extern int GetLongPathNameW(string from, StringBuilder to, int size);

    /// <summary>Makes one, or reads where one leads: for the test.</summary>
    internal static void Make(string lnk, string exe, string args)
    {
        var link = (IShellLink)new ShellLink();
        try
        {
            Marshal.ThrowExceptionForHR(link.SetPath(exe));
            Marshal.ThrowExceptionForHR(link.SetArguments(args));
            Marshal.ThrowExceptionForHR(link.SetIconLocation(exe, 0));
            ((System.Runtime.InteropServices.ComTypes.IPersistFile)link).Save(lnk, true);
        }
        finally { Marshal.FinalReleaseComObject(link); }
    }

    internal static (string Exe, string Args, string Icon) Read(string lnk)
    {
        var link = (IShellLink)new ShellLink();
        try
        {
            ((System.Runtime.InteropServices.ComTypes.IPersistFile)link).Load(lnk, 0);
            StringBuilder a = new(1024), b = new(1024), c = new(1024);
            link.GetPath(a, a.Capacity, 0, 4); link.GetArguments(b, b.Capacity); link.GetIconLocation(c, c.Capacity, out _);
            return (Full(a.ToString()), b.ToString(), Full(c.ToString()));
        }
        finally { Marshal.FinalReleaseComObject(link); }
    }

    [ComImport, Guid("00021401-0000-0000-C000-000000000046")] class ShellLink { }

    [ComImport, Guid("000214F9-0000-0000-C000-000000000046"), InterfaceType(ComInterfaceType.InterfaceIsIUnknown)]
    interface IShellLink
    {
        [PreserveSig] int GetPath([Out, MarshalAs(UnmanagedType.LPWStr)] StringBuilder file, int size, nint find, uint flags);
        [PreserveSig] int GetIDList(out nint list);
        [PreserveSig] int SetIDList(nint list);
        [PreserveSig] int GetDescription([Out, MarshalAs(UnmanagedType.LPWStr)] StringBuilder text, int size);
        [PreserveSig] int SetDescription([MarshalAs(UnmanagedType.LPWStr)] string text);
        [PreserveSig] int GetWorkingDirectory([Out, MarshalAs(UnmanagedType.LPWStr)] StringBuilder dir, int size);
        [PreserveSig] int SetWorkingDirectory([MarshalAs(UnmanagedType.LPWStr)] string dir);
        [PreserveSig] int GetArguments([Out, MarshalAs(UnmanagedType.LPWStr)] StringBuilder args, int size);
        [PreserveSig] int SetArguments([MarshalAs(UnmanagedType.LPWStr)] string args);
        [PreserveSig] int GetHotkey(out short key);
        [PreserveSig] int SetHotkey(short key);
        [PreserveSig] int GetShowCmd(out int show);
        [PreserveSig] int SetShowCmd(int show);
        [PreserveSig] int GetIconLocation([Out, MarshalAs(UnmanagedType.LPWStr)] StringBuilder file, int size, out int icon);
        [PreserveSig] int SetIconLocation([MarshalAs(UnmanagedType.LPWStr)] string file, int icon);
        [PreserveSig] int SetRelativePath([MarshalAs(UnmanagedType.LPWStr)] string file, uint zero);
        [PreserveSig] int Resolve(nint window, uint flags);
        [PreserveSig] int SetPath([MarshalAs(UnmanagedType.LPWStr)] string file);
    }

    // ---------- test ----------

    /// <summary>--renametest &lt;folder&gt;: started as GameHUD.exe, in a folder of its own with nothing real in it.</summary>
    public static int Test(string[] args)
    {
        string exe = Environment.ProcessPath!, dir = Path.GetDirectoryName(exe)!, outTo = args[1], old = Path.Combine(dir, Old), now = Path.Combine(dir, New);
        string links = Path.Combine(outTo, "روابط"), pins = Path.Combine(outTo, "pinned"), log = Path.Combine(outTo, "rename.txt");
        void Is(string what, bool ok, object? more = null) => File.AppendAllText(log, $"{(ok ? "ok  " : "FAIL")} {what}  {more}{Environment.NewLine}");
        string L(string where, string name) => Path.Combine(where, name);
        void Sta(Action a) { Exception? x = null; var t = new Thread(() => { try { a(); } catch (Exception e) { x = e; } }); t.SetApartmentState(ApartmentState.STA); t.Start(); t.Join(); if (x != null) throw x; }
        try
        {
            if (Path.GetFileName(exe).Equals(Old, StringComparison.OrdinalIgnoreCase))
            {
                File.Delete(log);
                Directory.CreateDirectory(L(links, "deeper")); Directory.CreateDirectory(pins);
                Sta(() =>
                {
                    Make(L(links, "GameHUD.lnk"), old, "--tray"); Make(L(links, "deeper\\برنامجي.lnk"), old, ""); Make(L(pins, "GameHUD.lnk"), old, "");
                    Make(L(links, "other.lnk"), Path.Combine(Environment.SystemDirectory, "notepad.exe"), "");
                });
                File.WriteAllText(L(links, "broken.lnk"), "not a shortcut");
                Is("usual starts only", Usual(new[] { "--wait-pid", "123", "--updated" }) && Usual(Array.Empty<string>()) && !Usual(args) && !Usual(new[] { "--shots", "x" }));

                File.WriteAllText(now, "somebody else's");
                Is("another Vitrio.exe there: left alone, goes on with the old name", !MoveOver(exe, args) && File.ReadAllText(now) == "somebody else's");
                File.Delete(now);
                File.WriteAllText(now + ".new", "half a copy from a power cut");
                Is("goes on under the new name", MoveOver(exe, args));
                return 0;
            }
            Is("the new one got the same words", args.Length == 2 && args[0] == "--renametest", string.Join(" ", args.Take(1)));
            Is("half a copy is gone", !File.Exists(now + ".new"));
            Is("still needed by the start task: the old file stays", !Finish(exe, new[] { links }, new[] { pins }, _ => true) && File.Exists(old));
            Sta(() =>
            {
                Is("shortcut leads to the new file, renamed, the rest kept", !File.Exists(L(links, "GameHUD.lnk")) && Read(L(links, "Vitrio.lnk")) == (Full(now), "--tray", Full(now)), File.Exists(L(links, "Vitrio.lnk")) ? Read(L(links, "Vitrio.lnk")) : "none");
                Is("a shortcut with a name of its own keeps it", Read(L(links, "deeper\\برنامجي.lnk")).Exe == Full(now));
                Is("a pinned one keeps its name", Read(L(pins, "GameHUD.lnk")).Exe == Full(now));
                Is("other programs' and broken ones aren't touched", Read(L(links, "other.lnk")).Exe.EndsWith("notepad.exe", StringComparison.OrdinalIgnoreCase) && File.ReadAllText(L(links, "broken.lnk")) == "not a shortcut");
            });
            Is("no longer needed: the old file goes", Finish(exe, new[] { links }, new[] { pins }, _ => false) && !File.Exists(old));
            File.WriteAllText(old, "a different one");
            Is("a different GameHUD.exe is left alone", Finish(exe, new[] { links }, new[] { pins }, _ => false) && File.Exists(old));
            Is("nothing asked twice", !MoveOver(exe, args));

            // An update that doesn't work says so in plain words, without file names.
            string busy = Path.Combine(outTo, "busy.exe"), said = "";
            using (File.Create(busy))
                try { using var second = File.Create(busy); } catch (Exception ex) { said = Updater.Say(ex); }
            string line = Updater.Say(new System.Net.Http.HttpRequestException("x")), other = Updater.Say(new InvalidOperationException("x"));
            Is("update messages: busy, no internet, anything else", said != "" && said != line && line != other && !(said + line + other).Contains(".exe"), $"{said} | {line} | {other}");
        }
        catch (Exception ex) { Is("test", false, ex); }
        File.AppendAllText(log, "done" + Environment.NewLine);
        return 0;
    }
}
