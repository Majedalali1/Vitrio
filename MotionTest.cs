using System.Diagnostics;
using System.IO;
using System.Text;
using System.Windows;
using System.Windows.Media;
using System.Windows.Media.Imaging;

namespace Vitrio;

public partial class App
{
    /// <summary>--motiontest folder: a Steam download that was already going, pages coming in, day and night, and the game's pictures taking turns.</summary>
    async Task MotionTest(string dir)
    {
        Directory.CreateDirectory(dir);
        var log = new List<string>();
        int bad = 0;
        void Is(string what, bool ok, object? more = null) { if (!ok) bad++; log.Add($"{(ok ? "ok  " : "FAIL")} {what}  {more}"); }
        try
        {
            // ---------- the download ----------
            const long GB = 1L << 30;
            string steam = Path.Combine(dir, "content_log.txt");
            DownloadInfo? After(string text)
            {
                File.WriteAllText(steam, text);
                DownloadWatcher.SteamLogOverride = steam;
                var w = new DownloadWatcher(_settings);
                w.UpdateStores(new() { ["Steam"] = 1 << 20 });
                return w.Current.FirstOrDefault();
            }
            string Going(double hoursAgo, int minutes, long from = 0, string end = "")
            {
                var t = DateTime.Now.AddHours(-hoursAgo);
                var b = new StringBuilder();
                void L(string x) => b.Append($"[{t:yyyy-MM-dd HH:mm:ss}] {x}\r\n");
                L($"AppID 999999901 update started : download {from}/{80 * GB}, store 0/0, reuse 0/0, delta 0/0, stage 0/{90 * GB}");
                L("AppID 999999901 App update changed : Running Update,Downloading,Staging,");
                for (int i = 0; i < minutes; i++) { t = t.AddMinutes(1); L("Current download rate: 80.000 Mbps"); }
                if (end != "") L(end);
                return b.ToString();
            }
            double Gb(DownloadInfo? d) => d == null ? -1 : d.Done / (double)GB;
            double want = 60 * 60 * 1e7 / GB; // an hour at 80 Mbps
            var d1 = After(Going(1, 60));
            Is("an hour's download from before Vitrio started counts", Math.Abs(Gb(d1) - want) < .5, $"{Gb(d1):0.0} of {want:0.0} GB, {d1?.Pct:0}%");
            var d2 = After(Going(1, 60, 20 * GB));
            Is("and what Steam had before that", Math.Abs(Gb(d2) - want - 20) < .5, $"{Gb(d2):0.0}");
            var d3 = After(Going(20, 20 * 60, 0));
            Is("begun yesterday and still going: shown, and not called done", d3 is { Pct: < 100 and > 99 }, $"{d3?.Pct:0.0}%");
            Is("a Steam that was closed hours ago: nothing", After(Going(5, 60)) == null);
            Is("paused: nothing", After(Going(1, 60, 0, "AppID 999999901 App update changed : None")) == null);
            var d6 = After(Going(1, 30, 0, "AppID 999999901 App update changed : Running Update,Committing,") + Going(.5, 30));
            Is("begun anew: only from there", Math.Abs(Gb(d6) - want / 2) < .5, $"{Gb(d6):0.0}");
            if (Environment.GetEnvironmentVariable("VITRIO_STEAMLOG") is { Length: > 0 } real) { var r = After(File.ReadAllText(real)); log.Add($"     the real log: {r?.Title} {Gb(r):0.0} GB {r?.Pct:0.0}%"); }

            // ---------- the panel ----------
            string? id = Environment.GetEnvironmentVariable("VITRIO_FETCH"); // that by itself: it takes as long as the line does
            var g = new LibraryGame { Source = "Steam", Id = "1245620", Name = "A Test Game", LastPlayed = DateTime.Now, Minutes = 3000 };
            ControlPanel.TurnEvery = TimeSpan.FromSeconds(3);
            Directory.CreateDirectory(dir);
            foreach (bool glass in id != null ? Array.Empty<bool>() : new[] { false, true })
            {
                string look = glass ? "glass" : "flat";
                ControlPanel.Sample = (new() { g }, new());
                (_settings.Theme, _settings.Glass, _settings.GameBack, _settings.GameBackTurn) = ("dark", glass, true, true);
                ApplyTheme();
                var p = _panel = new ControlPanel(this) { Left = 120, Top = 40, Width = 1240, Height = 760, ShowActivated = false, ShowInTaskbar = false, WindowStartupLocation = WindowStartupLocation.Manual };
                p.SourceInitialized += (_, _) => Native.SetWindowPos(new System.Windows.Interop.WindowInteropHelper(p).Handle, 1, 0, 0, 0, 0, Native.SWP_NOMOVE | Native.SWP_NOSIZE | Native.SWP_NOACTIVATE);
                p.Show();
                p.ShowSample();
                p.ShowPage("home");
                await Task.Delay(1500);
                var pics = GamePictures.Of(g, false);
                Is($"{look}: the game has large pictures", pics.Count >= 2 && p.Art.Art is { Picture.PixelWidth: > 2000 }, $"{pics.Count}, {p.Art.Art?.Picture.PixelWidth} x {p.Art.Art?.Picture.PixelHeight}");
                void Shot(string name) { if (p.TestPictureNow() is { } b) SaveShot(b, Path.Combine(dir, $"{look}-{name}.png")); }

                string? one = p.PictureNow;
                var c = Stopwatch.StartNew();
                while (p.PictureNow == one && c.Elapsed.TotalSeconds < 6) await Task.Delay(30);
                await Task.Delay(500);
                Shot("turn-half");
                await Task.Delay(1300);
                Shot("turn-done");
                double stands = Contrast(p.Painted("PlayFill"), p.PlayBehind);
                Is($"{look}: another picture by itself, button and name still read", p.PictureNow != one && stands >= 3 && (glass || p.WordsRead() >= 4.5), $"{stands:0.0}, {p.WordsRead():0.0}");
                if (!glass)
                {
                    // Many turns: the pictures before are let go again. What only waits to be cleared away is cleared away first.
                    using var me = Process.GetCurrentProcess();
                    long Now() { me.Refresh(); return me.PrivateMemorySize64 >> 20; }
                    var mb = new List<long>();
                    int turns = int.TryParse(Environment.GetEnvironmentVariable("VITRIO_TURNS"), out int many) ? many : 100;
                    for (int i = 0; i <= turns; i++)
                    {
                        if (i % 20 == 0) { await Task.Delay(1300); for (int k = 0; k < 2; k++) { GC.Collect(); GC.WaitForPendingFinalizers(); await Task.Delay(100); } mb.Add(Now()); }
                        await p.TestTurn(); await Task.Delay(150);
                    }
                    Is($"{look}: many turns don't pile up", mb[^1] - mb[1] < 40, string.Join(", ", mb) + " MB");
                    await p.TestTurn(0);
                }
                _settings.GameBackTurn = false;
                one = p.PictureNow;
                await Task.Delay(3600);
                Is($"{look}: switched off, it stays", p.PictureNow == one);

                async Task<string> Frames(int ms)
                {
                    var at = new List<double>();
                    var w = Stopwatch.StartNew();
                    TimeSpan last = default;
                    EventHandler h = (_, e) => { var t = ((RenderingEventArgs)e).RenderingTime; if (t != last) { last = t; at.Add(w.Elapsed.TotalMilliseconds); } };
                    CompositionTarget.Rendering += h;
                    await Task.Delay(ms);
                    CompositionTarget.Rendering -= h;
                    var gaps = at.Zip(at.Skip(1), (a, b) => b - a).DefaultIfEmpty(0).ToList();
                    return $"{at.Count * 1000 / ms} pictures/s, longest gap {gaps.Max():0} ms";
                }

                foreach (var page in new[] { "gpu", "health", "library", "home" })
                {
                    bool half = false;
                    var f = Frames(600);
                    p.ShowPage(page);
                    for (int i = 0; i < 30 && !half; i++) { await Task.Delay(10); half = p.PageBody.Opacity is > .02 and < .98; }
                    if (page == "gpu") Shot("page-half");
                    string how = await f;
                    Is($"{look}: {page} comes in and then stands still", half && p.PageBody.Opacity == 1 && p.PageGlass.Opacity == 1 && ((p.PageBody.RenderTransform as TranslateTransform)?.X ?? 0) == 0, how);
                }
                foreach (var theme in new[] { "light", "dark" })
                {
                    var w = Stopwatch.StartNew();
                    SetTheme(theme);
                    double took = w.Elapsed.TotalMilliseconds;
                    bool laid = p.WipeNow == 0;
                    while (p.WipeNow is < 850 && w.Elapsed.TotalSeconds < 4) await Task.Delay(5);
                    double r = p.WipeNow ?? 0;
                    bool circle = false; string saw = "";
                    if (r > 0 && p.TestPictureNow() is { } b)
                    {
                        SaveShot(b, Path.Combine(dir, $"{look}-to-{theme}-half.png"));
                        double Lum(double x, double y) { var c = new byte[4]; b.CopyPixels(new Int32Rect((int)(x * (b.PixelWidth - 1)), (int)(y * (b.PixelHeight - 1)), 1, 1), c, 4, 0); return c[0] + c[1] + c[2]; }
                        double near = Lum(.012, .985), away = Lum(.988, .985); // in the panel's own colour, both; the circle starts at the button on one side
                        circle = glass || Math.Abs(near - away) > 300;
                        saw = $"{near:0} / {away:0} at {r:0}";
                    }
                    string how = await Frames(400);
                    for (int i = 0; i < 60 && p.WipeNow != null; i++) await Task.Delay(30);
                    Is($"{look}: to {theme}, as a circle, and it's gone at the end", laid && circle && p.WipeNow == null && IsDark == (theme == "dark"), $"{saw}, {took:0} ms before it starts, {w.Elapsed.TotalMilliseconds:0} in all, {how}");
                    Shot(theme);
                }
                SetTheme("light"); SetTheme("dark"); SetTheme("light"); SetTheme("dark");
                await Task.Delay(2200);
                Is($"{look}: pressed again and again, nothing is left over", p.WipeNow == null && p.Root.Children.Count == p.RootParts);
                // Kept on the home page: it stays, though another was played later; let go, the other comes back.
                var other = new LibraryGame { Source = "Steam", Id = "2", Name = "Played later", LastPlayed = DateTime.Now.AddMinutes(5) };
                ControlPanel.Sample = (new() { g, other }, new());
                _settings.HomeGame = null;
                p.ShowSample(); p.ShowPage("home");
                string a = p.HomeName;
                p.KeepHome(g); string b1 = p.HomeName;
                p.ShowPage("gpu"); p.ShowPage("home"); string b2 = p.HomeName;
                await Task.Delay(900);
                Shot("kept");
                g.Missing = true; p.ShowPage("gpu"); p.ShowPage("home"); string c1 = p.HomeName; g.Missing = false;
                p.KeepHome(g); if (_settings.HomeGame == g.Key) p.KeepHome(g);
                string d = p.HomeName;
                Is($"{look}: a kept game stays, and is let go again", (a, b1, b2, c1, d) == (other.Name, g.Name, g.Name, other.Name, other.Name), string.Join(" / ", a, b1, b2, c1, d));
                p.Close();
                _panel = null;
                await Task.Delay(300);
            }

            if (id != null)
            {
                Environment.SetEnvironmentVariable("VITRIO_ART", Path.Combine(dir, "fetched"));
                var fresh = new LibraryGame { Source = "Steam", Id = id };
                bool none = await GamePictures.Fetch(fresh, () => true);
                Is("a game runs: nothing is fetched", !none);
                bool got = await Task.Run(() => GamePictures.Fetch(fresh, () => false));
                var files = GamePictures.Of(fresh, false);
                Is("fetched from the store", got && files.Count >= 4, string.Join(", ", files.Select(f => { var i = BitmapFrame.Create(new Uri(f)); return $"{Path.GetFileName(f)} {i.PixelWidth}x{i.PixelHeight} {new FileInfo(f).Length >> 10} KB"; })));
            }
        }
        catch (Exception ex) { bad++; log.Add("FAIL " + ex); }
        log.Add($"{log.Count(l => l.StartsWith("ok"))} ok, {bad} fail");
        File.WriteAllLines(Path.Combine(dir, "motion.txt"), log);
        ExitApp();
    }
}
