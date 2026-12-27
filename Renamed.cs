using System.Diagnostics;
using System.IO;
using System.Runtime.InteropServices;
using System.Security.Cryptography;
using System.Text;

namespace Vitrio;

/// <summary>
/// The program was called GameHUD until 3.0. An update takes the place of the file it replaces, so on a PC that had it back then
/// the file is still GameHUD.exe. Here it gets its new name: first a copy next to it, which goes on as the program; the old file
/// goes only when nothing needs it any more. So whatever happens in between, even a power cut, one of the two always starts.
/// Since 3.4 the folders have the new name, too (see the end). This is the only place that still knows the old one.
/// </summary>
static class Renamed
{
    public const string Was = "GameHUD", Old = Was + ".exe", New = "Vitrio.exe";
    /// <summary>What copies up to 3.3 call these things: so that two versions never run at once and nothing of theirs is left behind.</summary>
    public const string SingleBefore = @"Global\GameHUD_SingleInstance", ShowBefore = @"Global\GameHUD_Show", FansBefore = @"Global\GameHUD_FanGiveBack",
        SessionBefore = "GameHUD-Session", RuleBefore = "GameHUD phone screen", BackupBefore = ".gamehud";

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
                    try { Lead(lnk, f => f.Equals(Full(old), StringComparison.OrdinalIgnoreCase), exe, name); }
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

    // ---------- folders ----------

    static readonly System.Collections.Concurrent.ConcurrentDictionary<string, string> Known = new();
    static string Of(Environment.SpecialFolder f) => Environment.GetFolderPath(f);

    /// <summary>The settings and everything else the program remembers.</summary>
    public static string Data => Place(Of(Environment.SpecialFolder.ApplicationData), "", "settings.json");
    /// <summary>Copies of games' saves.</summary>
    public static string Saves => Place(Of(Environment.SpecialFolder.MyDocuments), " Save Backups");
    /// <summary>Wallpapers made here or downloaded.</summary>
    public static string Videos => Place(Of(Environment.SpecialFolder.MyVideos), "");

    /// <summary>The folder with the new name, or the old one as long as it couldn't be moved. The answer stays the same until MoveFolders.</summary>
    static string Place(string parent, string rest, string? proof = null) => Known.GetOrAdd(Path.Combine(parent, "Vitrio" + rest), now =>
    {
        string old = Path.Combine(parent, Was + rest);
        if (!Directory.Exists(old)) return now;
        if (!Directory.Exists(now)) return old;
        return proof != null && !File.Exists(Path.Combine(now, proof)) && File.Exists(Path.Combine(old, proof)) ? old : now;
    });

    /// <summary>Before anything is read, once it's sure that no other copy runs: folders from before get the new name. One that's in use keeps the old one until the next start.</summary>
    public static void MoveFolders() => MoveFolders(Of(Environment.SpecialFolder.ApplicationData), Of(Environment.SpecialFolder.MyDocuments), Of(Environment.SpecialFolder.MyVideos));

    internal static void MoveFolders(string data, string docs, string videos, int tries = 8)
    {
        foreach (var (parent, rest, proof) in new[] { (data, "", "settings.json"), (docs, " Save Backups", null), (videos, "", (string?)null) })
            try { if (parent != "") Bring(Path.Combine(parent, Was + rest), Path.Combine(parent, "Vitrio" + rest), proof, tries); }
            catch (Exception ex) when (ex is IOException or UnauthorizedAccessException) { App.Note(ex); }
        try
        {
            // A backup that waits to be put back, and the one from before the last time.
            string now = Path.Combine(data, "Vitrio");
            if (Directory.Exists(now)) foreach (var f in Directory.GetFiles(now, "*" + BackupBefore)) File.Move(f, Path.ChangeExtension(f, Backup.Extension), true);
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException) { App.Note(ex); }
        Known.Clear();
    }

    /// <param name="proof">A file that only a folder in use has. Such folders are never mixed: the one with the new name counts.</param>
    static void Bring(string old, string now, string? proof, int tries)
    {
        if (!Directory.Exists(old)) return;
        if (Directory.Exists(now))
        {
            if (proof == null) { Merge(old, now); return; }
            if (File.Exists(Path.Combine(now, proof)) || !File.Exists(Path.Combine(old, proof))) return;
            string aside = now + " (2)";
            for (int k = 3; Directory.Exists(aside); k++) aside = $"{now} ({k})";
            Directory.Move(now, aside);
        }
        for (int i = 1; ; i++)
            try { Directory.Move(old, now); return; } // in one go, or not at all
            catch (Exception ex) when (i < tries && ex is IOException or UnauthorizedAccessException)
            {
                // A helper of the last run may still be closing; a link left by a crash wouldn't by itself.
                if (i == 1) RemoteTunnel.KillStale(Path.Combine(old, "cloudflared.exe"));
                Thread.Sleep(400);
            }
    }

    /// <summary>Both are there: what the new one doesn't have comes over, and nothing is overwritten.</summary>
    static void Merge(string old, string now)
    {
        Directory.CreateDirectory(now);
        foreach (var f in Directory.GetFiles(old)) if (Path.Combine(now, Path.GetFileName(f)) is var to && !File.Exists(to)) File.Move(f, to);
        foreach (var d in Directory.GetDirectories(old)) Merge(d, Path.Combine(now, Path.GetFileName(d)));
        if (!Directory.EnumerateFileSystemEntries(old).Any()) Directory.Delete(old);
    }

    /// <summary>Paths in the settings lead to where the files are now, also after a backup from before was put back. True if something changed.</summary>
    public static bool Follow(Settings s, int tries = 8)
    {
        bool changed = false;
        var w = s.Wall;
        if (IsOld(w.Place) && Directory.Exists(Path.GetPathRoot(w.Place)))
        {
            try { Bring(w.Place, Beside(w.Place), null, tries); } catch (Exception ex) when (ex is IOException or UnauthorizedAccessException) { App.Note(ex); }
            if (!Directory.Exists(w.Place)) { w.Place = Beside(w.Place); changed = true; }
        }
        foreach (var i in w.Items) { i.File = There(i.File); foreach (var t in i.Tracks) t.File = There(t.File); }
        for (int i = 0; i < w.Removed.Count; i++) w.Removed[i] = There(w.Removed[i]);
        for (int i = 0; i < w.Folders.Count; i++)
            if (IsOld(w.Folders[i]) && !Directory.Exists(w.Folders[i]) && Directory.Exists(Beside(w.Folders[i]))) { w.Folders[i] = Beside(w.Folders[i]); changed = true; }
        foreach (var (game, f) in s.GamePictures.ToList()) s.GamePictures[game] = There(f);
        return changed;

        static bool IsOld(string dir) => dir != "" && Path.GetFileName(Path.TrimEndingDirectorySeparator(dir)).Equals(Was, StringComparison.OrdinalIgnoreCase);
        static string Beside(string dir) => Path.Combine(Path.GetDirectoryName(Path.TrimEndingDirectorySeparator(dir)) ?? "", "Vitrio");
        string There(string file)
        {
            // Straight in such a folder, or in one inside it (sounds are kept in "walls" among the settings).
            string? dir = string.IsNullOrEmpty(file) ? null : Path.GetDirectoryName(file);
            while (dir != null && !IsOld(dir)) dir = Path.GetDirectoryName(dir);
            if (dir == null || File.Exists(file)) return file;
            string to = Path.Combine(Beside(dir), Path.GetRelativePath(dir, file));
            if (!Directory.Exists(Path.GetDirectoryName(to))) return file;
            changed = true;
            return to;
        }
    }

    // ---------- shortcuts ----------

    /// <summary>One of our own files, whatever folder it's in: not another program that happens to be called the same.</summary>
    internal static bool Ours(string file)
    {
        if (!File.Exists(file) || !(Path.GetFileName(file) is { } n && (n.Equals(New, StringComparison.OrdinalIgnoreCase) || n.Equals(Old, StringComparison.OrdinalIgnoreCase)))) return false;
        var v = FileVersionInfo.GetVersionInfo(file);
        return v.OriginalFilename is "Vitrio.dll" or Was + ".dll" && v.ProductName is "Vitrio" or Was;
    }

    /// <summary>Just installed: shortcuts to a copy that was in use before lead to this one from now on.</summary>
    public static void Adopt(string exe, IEnumerable<string> folders, IEnumerable<string> pinned) => Shortcuts(folders.Select(f => (f, true)).Concat(pinned.Select(f => (f, false))),
        (lnk, name) => Lead(lnk, f => !f.Equals(Full(exe), StringComparison.OrdinalIgnoreCase) && Ours(f), exe, name));

    /// <summary>About to be taken away: shortcuts to it go, too.</summary>
    public static void Forget(string exe, IEnumerable<string> folders) => Shortcuts(folders.Select(f => (f, false)), (lnk, _) =>
    {
        string to;
        try { to = Read(lnk).Exe; } catch (Exception) { return; }
        if (to.Equals(Full(exe), StringComparison.OrdinalIgnoreCase)) File.Delete(lnk);
    });

    static void Shortcuts(IEnumerable<(string Folder, bool Name)> all, Action<string, bool> todo)
    {
        var t = new Thread(() =>
        {
            foreach (var (folder, name) in all)
                foreach (var lnk in Links(folder))
                    try { todo(lnk, name); } catch (Exception ex) { App.Note(ex); }
        });
        t.SetApartmentState(ApartmentState.STA);
        t.Start();
        t.Join();
    }

    /// <summary>If the shortcut leads to a file it shouldn't any more, it leads to the new one from now on, with everything else in it kept.</summary>
    static void Lead(string lnk, Func<string, bool> from, string exe, bool rename)
    {
        var link = (IShellLink)new ShellLink();
        try
        {
            var file = (System.Runtime.InteropServices.ComTypes.IPersistFile)link;
            try { file.Load(lnk, 0); } catch (Exception) { return; } // a broken shortcut, not our business
            var text = new StringBuilder(1024);
            if (link.GetPath(text, text.Capacity, 0, 4 /* as written */) < 0 || !from(Full(text.ToString()))) return;
            Marshal.ThrowExceptionForHR(link.SetPath(exe));
            Marshal.ThrowExceptionForHR(link.SetWorkingDirectory(Path.GetDirectoryName(exe)!));
            text.Clear();
            if (link.GetIconLocation(text, text.Capacity, out int icon) >= 0 && from(Full(text.ToString()))) Marshal.ThrowExceptionForHR(link.SetIconLocation(exe, icon));
            file.Save(lnk, true);
        }
        finally { Marshal.FinalReleaseComObject(link); }
        string better = Path.Combine(Path.GetDirectoryName(lnk)!, "Vitrio.lnk");
        if (rename && Path.GetFileName(lnk).Equals(Was + ".lnk", StringComparison.OrdinalIgnoreCase) && !File.Exists(better)) File.Move(lnk, better);
    }

    /// <summary>The whole path: Windows writes C:\Users\SOMEBO~1 for some, and it's the same folder.</summary>
    internal static string Full(string path)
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
                    Make(L(links, Was + ".lnk"), old, "--tray"); Make(L(links, "deeper\\برنامجي.lnk"), old, ""); Make(L(pins, Was + ".lnk"), old, "");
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
                Is("shortcut leads to the new file, renamed, the rest kept", !File.Exists(L(links, Was + ".lnk")) && Read(L(links, "Vitrio.lnk")) == (Full(now), "--tray", Full(now)), File.Exists(L(links, "Vitrio.lnk")) ? Read(L(links, "Vitrio.lnk")) : "none");
                Is("a shortcut with a name of its own keeps it", Read(L(links, "deeper\\برنامجي.lnk")).Exe == Full(now));
                Is("a pinned one keeps its name", Read(L(pins, Was + ".lnk")).Exe == Full(now));
                Is("other programs' and broken ones aren't touched", Read(L(links, "other.lnk")).Exe.EndsWith("notepad.exe", StringComparison.OrdinalIgnoreCase) && File.ReadAllText(L(links, "broken.lnk")) == "not a shortcut");
            });
            Is("no longer needed: the old file goes", Finish(exe, new[] { links }, new[] { pins }, _ => false) && !File.Exists(old));
            File.WriteAllText(old, "a different one");
            Is("a different GameHUD.exe is left alone", Finish(exe, new[] { links }, new[] { pins }, _ => false) && File.Exists(old));
            Is("nothing asked twice", !MoveOver(exe, args));

            // The installed one goes on when a copy from before is started, unless there's a reason not to.
            string placed = Path.Combine(outTo, "placed", New), word = Path.Combine(outTo, "handed");
            Directory.CreateDirectory(Path.GetDirectoryName(placed)!); Directory.CreateDirectory(word);
            var quiet = new[] { "--setup-done", word };
            Is("not installed: this copy goes on", !Installed.HandOver(exe, quiet, placed));
            File.WriteAllText(placed, "somebody else's");
            Is("another program there: this copy goes on", !Installed.HandOver(exe, quiet, placed));
            Is("this is the installed one: it goes on", !Installed.HandOver(exe, quiet, exe));
            foreach (var f in Directory.GetFiles(dir).Where(f => !f.Equals(old, StringComparison.OrdinalIgnoreCase))) File.Copy(f, Path.Combine(Path.GetDirectoryName(placed)!, Path.GetFileName(f)), true);
            Is("installed and not older: that one goes on", Installed.HandOver(exe, quiet, placed));

            Folders_();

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

        // Folders of the test's own, made like a PC that had 3.3.
        void Folders_()
        {
            string pc = Path.Combine(outTo, "pc");
            if (Directory.Exists(pc)) Directory.Delete(pc, true);
            string P(params string[] p) => Path.Combine(p.Prepend(pc).ToArray());
            string data = P("data"), docs = P("docs"), videos = P("videos"), disk = P("disk");
            void Put(string text, params string[] p) { string f = P(p); Directory.CreateDirectory(Path.GetDirectoryName(f)!); File.WriteAllText(f, text); }
            string Get(params string[] p) => File.Exists(P(p)) ? File.ReadAllText(P(p)) : "-";
            void Go() => MoveFolders(data, docs, videos, 2);

            Go();
            Is("folders: nothing there, nothing made", !Directory.Exists(data));

            Put("mine", "data", Was, "settings.json"); Put("sound", "data", Was, "walls", "a-1.mp3"); Put("zip", "data", Was, "restore-pending" + BackupBefore);
            Put("save", "docs", Was + " Save Backups", "Some Game", "1.zip"); Put("film", "videos", Was, "a.mp4"); Put("film b", "disk", Was, "b.mp4");
            using (File.Open(P("data", Was, "settings.json"), FileMode.Open, FileAccess.Read, FileShare.Read)) Go();
            Is("folders: one in use stays whole under the old name, the others go on", Get("data", Was, "settings.json") == "mine" && !Directory.Exists(P("data", "Vitrio")) && Get("docs", "Vitrio Save Backups", "Some Game", "1.zip") == "save" && Get("videos", "Vitrio", "a.mp4") == "film");
            Go();
            Is("folders: free again, it's moved with everything in it", !Directory.Exists(P("data", Was)) && Get("data", "Vitrio", "settings.json") == "mine" && Get("data", "Vitrio", "walls", "a-1.mp3") == "sound");
            Is("folders: a backup waiting to be put back still is", Get("data", "Vitrio", "restore-pending" + Backup.Extension) == "zip");
            Is("folders: nothing with the old name is left", !Directory.GetFileSystemEntries(data).Concat(Directory.GetFileSystemEntries(docs)).Concat(Directory.GetFileSystemEntries(videos)).Any(f => Path.GetFileName(f).Contains(Was)));

            var s = new Settings();
            s.Wall.Place = P("disk", Was); s.Wall.Folders.Add(P("videos", Was)); s.Wall.Removed.Add(P("videos", Was, "a.mp4"));
            s.Wall.Items.Add(new() { File = P("videos", Was, "a.mp4") }); s.Wall.Items.Add(new() { File = P("disk", Was, "b.mp4") }); s.Wall.Items.Add(new() { File = P("other", "c.mp4") });
            s.Wall.Items[0].Tracks.Add(new() { File = P("data", Was, "walls", "a-1.mp3") });
            s.GamePictures["x"] = P("videos", Was, "a.mp4");
            bool first = Follow(s, 2);
            Is("folders: the settings lead to the new places", first && s.Wall.Place == P("disk", "Vitrio") && s.Wall.Folders[0] == P("videos", "Vitrio") && s.Wall.Removed[0] == P("videos", "Vitrio", "a.mp4") && s.GamePictures["x"] == P("videos", "Vitrio", "a.mp4"), s.Wall.Place);
            Is("folders: every wallpaper and its sound is found", s.Wall.Items[0].File == P("videos", "Vitrio", "a.mp4") && File.Exists(s.Wall.Items[0].File) && File.Exists(s.Wall.Items[1].File) && File.Exists(s.Wall.Items[0].Tracks[0].File) && s.Wall.Items[2].File == P("other", "c.mp4"));
            Is("folders: nothing left to do the next time", !Follow(s, 2));
            var away = new Settings(); away.Wall.Place = "Q:\\there\\" + Was; away.Wall.Items.Add(new() { File = "Q:\\there\\" + Was + "\\d.mp4" });
            Is("folders: a drive that isn't there is left as it is", !Follow(away, 2) && away.Wall.Place.EndsWith(Was));

            Put("newer", "data", Was, "settings.json"); Put("save 2", "docs", Was + " Save Backups", "Some Game", "2.zip"); Put("other", "docs", Was + " Save Backups", "Some Game", "1.zip"); 
            Go();
            Is("folders: two sets of settings are never mixed", Get("data", "Vitrio", "settings.json") == "mine" && Get("data", Was, "settings.json") == "newer");
            Is("folders: saves come together, nothing is overwritten", Get("docs", "Vitrio Save Backups", "Some Game", "2.zip") == "save 2" && Get("docs", "Vitrio Save Backups", "Some Game", "1.zip") == "save" && Get("docs", Was + " Save Backups", "Some Game", "1.zip") == "other");
            File.Delete(P("data", "Vitrio", "settings.json")); Go();
            Is("folders: one without settings makes room", Get("data", "Vitrio", "settings.json") == "newer" && Get("data", "Vitrio (2)", "walls", "a-1.mp3") == "sound");
        }
    }
}
