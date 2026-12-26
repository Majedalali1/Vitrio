using System.IO;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Media;

namespace GameHUD;

public partial class App
{
    /// <summary>--drivertest folder: a PC without the PawnIO driver, which then gets it while the program is open. Nothing is installed or opened.</summary>
    async Task DriverTest(string dir)
    {
        Directory.CreateDirectory(dir);
        var log = new List<string>();
        void Is(string what, bool ok, object? more = null) => log.Add($"{(ok ? "ok  " : "FAIL")} {what}  {more}");
        try
        {
            string? site = null;
            ControlPanel.OpenSite = u => site = u;
            var p = _panel = new ControlPanel(this) { Left = -4000, Top = 40, Width = 1100, Height = 900, ShowActivated = false, ShowInTaskbar = false };
            p.Show();
            Is("the missing driver is noticed", await Until(() => !PawnIoInstalled, 20));
            await Until(() => Hw.GpuName != "GPU", 20);
            var (gpu, cpu) = (Hw.GpuName, Hw.CpuName);
            await Task.Delay(1500);
            Button? Fix() => All<Button>(p).FirstOrDefault(b => b.IsVisible && b.Content as string == Lang.Tr("إصلاح"));
            var home = Fix();
            Is("the home page offers the fix", home != null);
            home?.RaiseEvent(new RoutedEventArgs(System.Windows.Controls.Primitives.ButtonBase.ClickEvent));
            Is("one click goes straight to the driver's site", site == "https://pawnio.eu", site);
            home?.BringIntoView();
            await Task.Delay(700);
            Shot(p, Path.Combine(dir, "home.png"));
            p.ShowPage("board"); await Task.Delay(700);
            site = null; Fix()?.RaiseEvent(new RoutedEventArgs(System.Windows.Controls.Primitives.ButtonBase.ClickEvent));
            Is("the same on the motherboard page", site == "https://pawnio.eu", site);
            Shot(p, Path.Combine(dir, "board.png"));
            p.ShowPage("home"); await Task.Delay(500);
            Is("and nothing was opened again for no reason", _hw!.Reopened == 0);

            HardwareService.DriverThere = () => true;
            var t = System.Diagnostics.Stopwatch.StartNew();
            Is("installed meanwhile: noticed without a restart", await Until(() => PawnIoInstalled && _hw.Reopened > 0, 15), $"{t.Elapsed.TotalSeconds:0.0} s");
            Is("the button goes away by itself", await Until(() => Fix() == null, 4));
            await Task.Delay(2500);
            Is("the card and the processor still answer", Hw.GpuName == gpu && Hw.CpuName == cpu && Hw.GpuTemp is > 0 && Hw.CpuLoad != null, $"{Hw.GpuName} {Hw.GpuTemp}°, {Hw.CpuName} {Hw.CpuLoad:0}%, processor {Hw.CpuTemp?.ToString() ?? "no temperature (not admin)"}");
            await Task.Delay(14500);
            Is("tried at most twice", _hw.Reopened is 1 or 2, _hw.Reopened);
            Is("and still fine", Hw.GpuTemp is > 0 && Hw.CpuLoad != null);

            // Three other PCs, made up. What Windows says about them is all that's different.
            var tests = new (string Pc, bool Laptop, bool Nvidia, (bool, List<string>) Lights, DeviceState[] Devices)[]
            {
                ("fresh", false, false, (false, new()), new DeviceState[] { new("Microsoft Basic Display Adapter", "Display", @"PCI\VEN_10DE&DEV_2489\1", 28, true), new("Ethernet Controller", "", @"PCI\VEN_10EC&DEV_8125\2", 28),
                    new("SM Bus Controller", "", @"PCI\VEN_8086&DEV_43A3\3", 28), new("", "", @"USB\VID_1&PID_2\4", 28), new("USB Audio", "MEDIA", @"USB\VID_3&PID_4\5", 10), new("Switched off", "MEDIA", @"USB\VID_9\6", 22),
                    new("Software thing", "System", @"ROOT\X\7", 28), new("Headset that's away", "Bluetooth", @"BTHENUM\8", 28), new("Camera", "Camera", @"USB\VID_5\9", 43) }),
                ("laptop", true, false, (false, new()), Array.Empty<DeviceState>()),
                ("plain", false, true, (true, new()), Array.Empty<DeviceState>()),
            };
            var press = new RoutedEventArgs(System.Windows.Controls.Primitives.ButtonBase.ClickEvent);
            List<Button> Fixes() => All<Button>(p).Where(b => b.IsVisible && b.Content as string == Lang.Tr("إصلاح")).ToList();
            string Words() => string.Join("\n", All<TextBlock>(p).Where(x => x.IsVisible).Select(x => x.Text));
            foreach (var pc in tests)
            {
                ControlPanel.TestLights = () => pc.Lights;
                typeof(GpuTuner).GetProperty("Available")!.SetValue(Gpu, pc.Nvidia);
                Drivers.Ask = () => (pc.Devices.ToList(), pc.Laptop);
                p.ShowPage("net"); Drivers.Look(true); await Task.Delay(1300);
                p.ShowPage("home"); await Task.Delay(1100);
                int need = Drivers.Missing.Count;
                Is($"{pc.Pc}: the drivers it lacks", need == (pc.Pc == "fresh" ? 6 : 0), string.Join(" / ", Drivers.Missing.Select(x => x.Text + " -> " + x.Site)));
                Shot(p, Path.Combine(dir, pc.Pc + "-home.png"));
                if (pc.Pc == "fresh")
                {
                    var sites = new List<string>();
                    ControlPanel.OpenSite = sites.Add;
                    foreach (var b in Fixes()) b.RaiseEvent(press);
                    // the card's own box, then five of the six in the list; the sixth is behind "show all"
                    Is("fresh: each button opens its own page", sites.Count == 6 && sites.Count(x => x.Contains("nvidia")) == 2 && sites.Count(x => x.Contains("intel")) == 1 && sites.Count(x => x == Drivers.Windows) == 3, string.Join(" ", sites));
                }
                foreach (var page in new[] { "gpu", "board", "light", "check" })
                {
                    p.ShowPage(page); await Task.Delay(700);
                    if (page == "check") { if (p.RunCheckButton.IsEnabled) p.RunCheckButton.RaiseEvent(press); await Until(() => p.RunCheckButton.IsEnabled, 25); await Task.Delay(300); }
                    Shot(p, Path.Combine(dir, $"{pc.Pc}-{page}.png"));
                    string w = Words();
                    int fixes = Fixes().Count;
                    if (page == "gpu") Is($"{pc.Pc}: the card's page", pc.Nvidia == w.Contains(Lang.Tr("البروفايلات")) && (pc.Pc != "fresh" || fixes == 1), fixes);
                    if (page == "board") Is($"{pc.Pc}: the board's page says why there's nothing", fixes == 0 && (w.Contains(Abilities.NoBoardFans(true, pc.Laptop, 0)!) || BoardFans.Any(x => x.Controllable)));
                    if (page == "light") Is($"{pc.Pc}: the lights' page", fixes == (pc.Pc == "fresh" ? 1 : 0) && !p.WelcomeTestButton.IsVisible, fixes);
                    if (page == "check") Is($"{pc.Pc}: the check lists it", w.Contains(Lang.Tr("التحكم بالكرت")) && w.Contains(Lang.Tr("التعريفات كلها مثبّتة")) == (need == 0) && w.Contains(Abilities.NoBoardFans(true, true, 0)!) == pc.Laptop, fixes);
                }
            }
            Drivers.Ask = () => (new(), false);
            Drivers.Look(true);
            Is("installed: the messages go away", await Until(() => Drivers.Missing.Count == 0, 5));
            var me = new GpuTuner();
            Is("this PC's own card still has all its settings", me.CanPower && me.CanCore && me.CanMem && me.Fans > 0, $"{me.PowerMinW}-{me.PowerMaxW} W, {me.Fans} fans");
        }
        catch (Exception ex) { log.Add("FAIL " + ex); }
        log.Add("done");
        File.WriteAllLines(Path.Combine(dir, "driver.txt"), log);
        ExitApp();

        static async Task<bool> Until(Func<bool> what, double seconds)
        {
            for (int i = 0; i < seconds * 20 && !what(); i++) await Task.Delay(50);
            return what();
        }
        static IEnumerable<T> All<T>(DependencyObject o) where T : DependencyObject
        {
            for (int i = 0; i < VisualTreeHelper.GetChildrenCount(o); i++)
            {
                var c = VisualTreeHelper.GetChild(o, i);
                if (c is T x) yield return x;
                foreach (var y in All<T>(c)) yield return y;
            }
        }
        static void Shot(Window w, string file)
        {
            var el = (FrameworkElement)w.Content;
            var b = new System.Windows.Media.Imaging.RenderTargetBitmap((int)el.ActualWidth, (int)el.ActualHeight, 96, 96, PixelFormats.Pbgra32);
            b.Render(el);
            var e = new System.Windows.Media.Imaging.PngBitmapEncoder(); e.Frames.Add(System.Windows.Media.Imaging.BitmapFrame.Create(b));
            using var f = File.Create(file); e.Save(f);
        }
    }
}
