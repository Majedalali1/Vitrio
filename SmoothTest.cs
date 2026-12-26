using System.Diagnostics;
using System.IO;
using System.Runtime.InteropServices;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Interop;
using System.Windows.Media;

namespace GameHUD;

public partial class App
{
    [DllImport("user32.dll")] static extern nint SendMessageW(nint h, uint m, nint w, nint l);

    /// <summary>
    /// --smoothtest folder: how soon a page has its glass, how soon a menu is there, and how evenly the panel is drawn while it's
    /// dragged and scrolled. GAMEHUD_PRIO=below: as a program that Windows' own start task runs. Only windows made here are looked at.
    /// </summary>
    async Task SmoothTest(string dir)
    {
        Directory.CreateDirectory(dir);
        var log = new List<string>();
        int bad = 0;
        void Is(string what, bool ok, object? more = null) { if (!ok) bad++; log.Add($"{(ok ? "ok  " : "FAIL")} {what}  {more}"); }
        Window? page = null;
        try
        {
            Pace.AsStartTask();
            var was = Pace.Now();
            if (Environment.GetEnvironmentVariable("GAMEHUD_PRIO") != "below")
            {
                Pace.Set(false);
                Is("as important as any other program, also for the disk and the memory", Pace.Now() == (ProcessPriorityClass.Normal, 2, 5), $"{was} -> {Pace.Now()}");
            }
            string part = Environment.GetEnvironmentVariable("GAMEHUD_PART") ?? "";
            if (Environment.GetEnvironmentVariable("GAMEHUD_PRIO") == "above") Process.GetCurrentProcess().PriorityClass = ProcessPriorityClass.AboveNormal;
            if (Environment.GetEnvironmentVariable("GAMEHUD_PRIO") == "ui") Thread.CurrentThread.Priority = ThreadPriority.AboveNormal;
            var now = DateTime.Now;
            _play = new PlayLog(Enumerable.Range(0, 7).Select(i => new PlayLog.Entry { G = "Game A", S = now.Date.AddDays(-i).AddHours(-5), E = now.Date.AddDays(-i).AddHours(-5).AddMinutes(40 + 30 * i) }).ToList());
            if (Environment.GetEnvironmentVariable("GAMEHUD_GLASS") is { Length: > 0 } wall) ControlPanel.TestPicture = wall;
            ControlPanel.Sample = (new() { new LibraryGame { Source = "Steam", Id = "1", Name = "Your game", LastPlayed = now.AddMinutes(-40), Minutes = 3720, Hero = ControlPanel.TestPicture } }, new());
            foreach (bool glass in new[] { true, false })
            {
                string look = glass ? "glass" : "flat";
                if (Environment.GetEnvironmentVariable("GAMEHUD_LOOK") is { Length: > 0 } only && only != look) continue;
                (_settings.Theme, _settings.Glass, _settings.GlassWindows) = ("dark", glass, true);
                ApplyTheme();
                GlassBehind.Only = new();
                var p = _panel = new ControlPanel(this) { Left = 140, Top = 70, Width = 1100, Height = 620, ShowActivated = false, ShowInTaskbar = false, WindowStartupLocation = WindowStartupLocation.Manual };
                void Low(Window w) => Native.SetWindowPos(new WindowInteropHelper(w).Handle, 1, 0, 0, 0, 0, Native.SWP_NOMOVE | Native.SWP_NOSIZE | Native.SWP_NOACTIVATE);
                p.SourceInitialized += (_, _) => Low(p);
                p.Show();
                await Task.Delay(2500);
                if (await Until(() => Hw.GpuName != "GPU", 3)) Is($"{look}: the names of the card and the processor", await Until(() => p.HwText.Text == $"{Hw.GpuName}\n{Hw.CpuName}", 2), p.HwText.Text.Replace('\n', '/'));
                page = new Window { Left = 60, Top = 20, Width = 900, Height = 800, WindowStyle = WindowStyle.None, ResizeMode = ResizeMode.NoResize, ShowActivated = false, ShowInTaskbar = false, Background = Brushes.White };
                var spot = new System.Windows.Shapes.Rectangle { Width = 300, Height = 300, Fill = Brushes.MediumSeaGreen };
                page.Content = spot;
                page.SourceInitialized += (_, _) => { GlassBehind.Only!.Add(new WindowInteropHelper(page).Handle); Low(page); };
                page.Show(); Low(page);
                await Task.Delay(1500);

                if (part is "drag" or "both") goto drag;

                // Between the cards, too, there's what lies behind that very place, and writing reads over anything.
                if (glass)
                {
                    using var gpu = new VideoGpu(Dx.Cards().First().Luid);
                    static Color At(System.Windows.Media.Imaging.BitmapSource b, double x, double y)
                    {
                        var c = new byte[4];
                        b.CopyPixels(new Int32Rect((int)(x * b.PixelWidth), (int)(y * b.PixelHeight), 1, 1), c, 4, 0);
                        return Color.FromRgb(c[2], c[1], c[0]);
                    }
                    var bar = new Border { Height = 330 };
                    var halves = new DockPanel { Background = Brushes.OrangeRed };
                    DockPanel.SetDock(bar, Dock.Top);
                    halves.Children.Add(bar);
                    halves.Children.Add(new Border { Background = Brushes.RoyalBlue });
                    page.Content = halves;
                    await Task.Delay(1500);
                    if (await WindowShot(gpu, p) is { } a)
                    {
                        SaveShot(a, Path.Combine(dir, "halves.png"));
                        foreach (var (x, y, blue) in new[] { (.02, .08, false), (.02, .3, false), (.25, .16, false), (.02, .8, true), (.02, .93, true) })
                            Is($"{look}: the right colour at {x:0%}, {y:0%}", At(a, x, y) is var c && (blue ? c.B > c.R + 25 : c.R > c.B + 25), c);
                    }
                    else Is($"{look}: a picture of the panel", false);
                    // Something small and glaring in a dark window, under the sidebar
                    (page.Left, page.Width) = (60, 1300);
                    foreach (var (name, wide) in new[] { ("small", 90.0), ("wide", 330.0) })
                    foreach (var glare in new[] { "#2DE2B5", "#FFFFFF", "#FFE14A" })
                    {
                        page.Content = new Border { Background = new SolidColorBrush(Color.FromRgb(20, 20, 22)), Child = new Border { Width = wide, Height = 380, Background = new SolidColorBrush((Color)ColorConverter.ConvertFromString(glare)), HorizontalAlignment = HorizontalAlignment.Left, VerticalAlignment = VerticalAlignment.Top, Margin = new(Lang.Rtl ? 1040 : wide < 200 ? 170 : 0, 150, 0, 0) } };
                        await Task.Delay(1300);
                        if (await WindowShot(gpu, p) is not { } s) continue;
                        SaveShot(s, Path.Combine(dir, $"glare {name} {glare[1..]}.png"));
                        double worst = 99; Color where = default;
                        for (double x = .80; x < .98; x += .004) foreach (double y in new[] { .245, .32, .383, .445, .507, .57, .65, .69 })
                            if (At(s, Lang.Rtl ? x : 1 - x, y) is var c && Contrast(ControlPanel.GlassDim, c) is var r && r < worst && GlassPicture.Lum(c.R, c.G, c.B) < GlassPicture.Lum(ControlPanel.GlassDim.R, ControlPanel.GlassDim.G, ControlPanel.GlassDim.B)) (worst, where) = (r, c);
                        Is($"{look}: the sidebar reads over something {name} and glaring, {glare}", worst >= 4, $"{worst:0.0} on {where}");
                    }
                    (page.Left, page.Width) = (60, 900);
                    page.Content = spot;
                    await Task.Delay(800);
                }
                if (part == "true") { page.Close(); page = null; p.Close(); _panel = null; continue; }

                // Pages: the first picture with the page on it must have its glass too.
                foreach (var name in new[] { "look", "home", "gpu", "alerts", "home", "general", "home" })
                {
                    var sw = Stopwatch.StartNew();
                    p.ShowPage(name);
                    double built = sw.Elapsed.TotalMilliseconds;
                    await Frame(); await Frame();
                    double seen = sw.Elapsed.TotalMilliseconds;
                    int missing = p.GlassMissing;
                    while (p.GlassMissing > 0 && sw.ElapsedMilliseconds < 3000) await Task.Delay(5);
                    Is($"{look}: {name} comes with its glass", missing == 0, $"{built:0} ms to build, seen after {seen:0} ms, {missing} without glass{(missing > 0 ? $" until {sw.ElapsedMilliseconds} ms" : "")}");
                    await Task.Delay(300);
                }

                // Menus
                for (int i = 0; i < 3; i++)
                {
                    var sw = Stopwatch.StartNew();
                    var menu = p.LangMenu();
                    menu.StaysOpen = true;
                    menu.IsOpen = true;
                    double opened = sw.Elapsed.TotalMilliseconds;
                    await Frame(); await Frame();
                    double t = sw.Elapsed.TotalMilliseconds;
                    Is($"{look}: a menu", t < 120, $"{opened:0} ms to open, seen after {t:0} ms");
                    await Task.Delay(400);
                    menu.IsOpen = false;
                    await Task.Delay(250);
                }
                {
                    var sw = Stopwatch.StartNew();
                    p.SearchPopup.StaysOpen = true;
                    p.SearchBox.Text = Lang.Rtl ? "لون" : "colour";
                    double opened = sw.Elapsed.TotalMilliseconds;
                    await Frame(); await Frame();
                    Is($"{look}: search results", sw.ElapsedMilliseconds < 150, $"{opened:0} ms to open, seen after {sw.ElapsedMilliseconds} ms");
                    await Task.Delay(300);
                    p.SearchBox.Text = "";
                }

                drag:
                // Dragged as with a fast mouse: Windows moves the window as often as we're ready for the next move.
                var h = new WindowInteropHelper(p).Handle;
                const int Move = 0x8000 + 77;
                bool waiting = false;
                int moves = 0; double inMoves = 0, longest = 0;
                Native.GetWindowRect(h, out var at);
                var run = Stopwatch.StartNew();
                nint Hook(nint w, int m, nint wp, nint lp, ref bool done)
                {
                    if (m != Move) return 0;
                    double a = run.Elapsed.TotalSeconds * 2.2;
                    double t0 = run.Elapsed.TotalMilliseconds;
                    Native.SetWindowPos(h, 0, at.Left + (int)(230 * (1 - Math.Cos(a))), at.Top + (int)(120 * Math.Sin(a * 1.7)) + 60, 0, 0, Native.SWP_NOSIZE | Native.SWP_NOACTIVATE | 4);
                    double ms = run.Elapsed.TotalMilliseconds - t0;
                    moves++; inMoves += ms; longest = Math.Max(longest, ms);
                    Volatile.Write(ref waiting, false);
                    done = true;
                    return 0;
                }
                var src = HwndSource.FromHwnd(h)!;
                src.AddHook(Hook);
                bool stop = false;
                var phases = part == "both" ? Enumerable.Range(0, 12).Select(i => (Film: i > 7, Before: i % 2 == 0)).ToArray() : new[] { (Film: false, Before: false), (Film: true, Before: false) };
                double long_ = part == "both" ? 2 : 4;
                foreach (var (film, before) in phases)
                {
                    FreeMove.Off = before;
                    string at4 = before ? " (as it was before)" : "";
                    (moves, inMoves, longest) = (0, 0, 0);
                    if (film) CompositionTarget.Rendering += Turn;
                    stop = false;
                    var hand = new Thread(() => { while (!Volatile.Read(ref stop)) { if (!Volatile.Read(ref waiting)) { Volatile.Write(ref waiting, true); PostMessageW(h, Move, 0, 0); } Thread.Sleep(1); } }) { IsBackground = true, Priority = ThreadPriority.AboveNormal };
                    using var gpu = new VideoGpu(Dx.Cards().First().Luid);
                    using var tap = new WindowTap(gpu, h);
                    while (tap.Next(0, out _)) { }
                    int real = 0;
                    void Count(object? o, EventArgs e) { while (tap.Next(0, out _)) real++; }
                    SendMessageW(h, FreeMove.Enter, 0, 0); // as when the title bar is grabbed
                    hand.Start();
                    CompositionTarget.Rendering += Count;
                    var (ps, worst, late) = await Watch(long_);
                    CompositionTarget.Rendering -= Count;
                    Volatile.Write(ref stop, true);
                    hand.Join(500);
                    SendMessageW(h, FreeMove.Exit, 0, 0);
                    if (film) CompositionTarget.Rendering -= Turn;
                    Is($"{look}: dragged{(film ? " over a film" : "")}{at4}", before || (glass ? real / long_ > 45 : worst < 60), $"{real / long_:0} pictures a second reach the screen, {ps:0} drawn, longest gap {worst:0} ms, {late} over 34 ms; {moves / long_:0} moves a second, {inMoves / Math.Max(1, moves):0.00} ms each, longest {longest:0.0} ms");
                    await Task.Delay(300);
                }
                FreeMove.Off = false;
                Native.GetWindowRect(h, out var end);
                double dpi = src.CompositionTarget!.TransformToDevice.M11;
                Is($"{look}: afterwards the panel knows where it is", Math.Abs(p.Left * dpi - end.Left) < 1.5 && Math.Abs(p.Top * dpi - end.Top) < 1.5, $"{p.Left * dpi:0},{p.Top * dpi:0} and {end.Left},{end.Top}");
                src.RemoveHook(Hook);
                Native.SetWindowPos(h, 0, at.Left, at.Top, 0, 0, Native.SWP_NOSIZE | Native.SWP_NOACTIVATE | 4);

                // Scrolled on the home page
                var scroll = p.PageScroll;
                double far = scroll.ScrollableHeight;
                var s0 = Stopwatch.StartNew();
                void Roll(object? o, EventArgs e) => scroll.ScrollToVerticalOffset(far * (1 - Math.Cos(s0.Elapsed.TotalSeconds * 3)) / 2);
                CompositionTarget.Rendering += Roll;
                var (ps2, worst2, late2) = await Watch(3);
                CompositionTarget.Rendering -= Roll;
                Is($"{look}: scrolled", late2 < 4 && worst2 < 60 && far > 20, $"{ps2:0} pictures a second, longest gap {worst2:0} ms, {late2} over 34 ms ({far:0} to scroll)");
                page.Close(); page = null;
                p.Close();
                _panel = null;

                void Turn(object? o, EventArgs e) => spot.RenderTransform = new RotateTransform(run.Elapsed.TotalSeconds * 90, 150, 150);
            }
        }
        catch (Exception ex) { bad++; log.Add("FAIL " + ex); }
        try { page?.Close(); } catch (Exception) { }
        log.Add($"{log.Count(l => l.StartsWith("ok"))} ok, {bad} FAIL");
        File.WriteAllLines(Path.Combine(dir, "smooth.txt"), log);
        ExitApp();

        static async Task<bool> Until(Func<bool> what, double seconds)
        {
            for (int i = 0; i < seconds * 20 && !what(); i++) await Task.Delay(50);
            return what();
        }

        static Task Frame()
        {
            var t = new TaskCompletionSource();
            void Next(object? o, EventArgs e) { CompositionTarget.Rendering -= Next; t.TrySetResult(); }
            CompositionTarget.Rendering += Next;
            return t.Task;
        }

        // How evenly pictures come: a second's worth, the longest wait for one, and how many were late.
        static async Task<(double PerSecond, double Worst, int Late)> Watch(double seconds)
        {
            var sw = Stopwatch.StartNew();
            double last = 0, worst = 0; int n = 0, late = 0;
            void Tick(object? o, EventArgs e)
            {
                double t = sw.Elapsed.TotalMilliseconds;
                if (n++ > 0) { worst = Math.Max(worst, t - last); if (t - last > 34) late++; }
                last = t;
            }
            CompositionTarget.Rendering += Tick;
            await Task.Delay(TimeSpan.FromSeconds(seconds));
            CompositionTarget.Rendering -= Tick;
            return (n / sw.Elapsed.TotalSeconds, worst, late);
        }
    }
}
