using System.Windows;
using System.Windows.Media;

namespace Vitrio;

/// <summary>Hue 0–360, saturation and value 0–1, and back.</summary>
public static class Hsv
{
    public static (double H, double S, double V) From(Color c)
    {
        double r = c.R / 255.0, g = c.G / 255.0, b = c.B / 255.0;
        double max = Math.Max(r, Math.Max(g, b)), d = max - Math.Min(r, Math.Min(g, b));
        double h = d == 0 ? 0 : max == r ? 60 * ((g - b) / d) : max == g ? 60 * ((b - r) / d + 2) : 60 * ((r - g) / d + 4);
        return ((h + 360) % 360, max == 0 ? 0 : d / max, max);
    }

    public static Color To(double h, double s, double v)
    {
        h = (h % 360 + 360) % 360; s = Math.Clamp(s, 0, 1); v = Math.Clamp(v, 0, 1);
        double F(double n) { double k = (n + h / 60) % 6; return v - v * s * Math.Max(0, Math.Min(k, Math.Min(4 - k, 1))); }
        return Color.FromRgb((byte)Math.Round(F(5) * 255), (byte)Math.Round(F(3) * 255), (byte)Math.Round(F(1) * 255));
    }
}

/// <summary>
/// The app's colours: a dark and a light set, each of which the user can change colour by colour. A few more
/// (switch edges, the text on coloured buttons…) are worked out from those, so nothing is left behind.
/// </summary>
public partial class App
{
    public static bool IsDark { get; private set; } = true;

    /// <summary>The app's own colours: nearly none, so that the game's picture is what has colour.</summary>
    static readonly Dictionary<string, (string Dark, string Light)> Palette = new()
    {
        ["Bg"] = ("#0C0E13", "#F4F5F6"), ["Side"] = ("#171A21", "#FFFFFF"), ["Card"] = ("#14171E", "#FFFFFF"),
        ["Card2"] = ("#1F232B", "#E7E9EC"), ["Hover"] = ("#2A2E37", "#DADDE1"), ["Stroke"] = ("#2C2F36", "#D3D6DA"),
        ["Text"] = ("#F1EFE9", "#14181E"), ["Dim"] = ("#A9ACB3", "#55606D"), ["Accent"] = ("#F1EFE9", "#14181E"),
        ["Accent2"] = ("#8E97A8", "#7B8694"), ["Danger"] = ("#FF6B7F", "#CC1F42"), ["Warn"] = ("#FFB35C", "#9A5200"),
    };

    /// <summary>The colours from 3.0 to 3.7, taken from the icon: a ready theme now.</summary>
    public static readonly Dictionary<string, (string Dark, string Light)> Mint = new()
    {
        ["Bg"] = ("#070F12", "#E9F3F1"), ["Side"] = ("#0A1418", "#DEECEA"), ["Card"] = ("#0F1B1F", "#FFFFFF"),
        ["Card2"] = ("#18272B", "#E6F1EF"), ["Hover"] = ("#213439", "#D5E7E4"), ["Stroke"] = ("#1E2F33", "#C9DEDA"),
        ["Text"] = ("#EEF8F5", "#0B2322"), ["Dim"] = ("#A3B6B5", "#45605D"), ["Accent"] = ("#4FDDBB", "#0E7C69"),
        ["Accent2"] = ("#7CF5D6", "#14A88C"), ["Danger"] = ("#FF5C7A", "#D61F45"), ["Warn"] = ("#FFC65C", "#9A5B00"),
    };

    /// <summary>The colours up to 2.3. Themes saved or shared then left out what they didn't change, so they're filled up from these.</summary>
    public static readonly Dictionary<string, (string Dark, string Light)> Classic = new()
    {
        ["Bg"] = ("#0F1115", "#F3F4F7"), ["Side"] = ("#13161B", "#E9EBF0"), ["Card"] = ("#171B21", "#FFFFFF"),
        ["Card2"] = ("#1F242C", "#EEF0F4"), ["Hover"] = ("#272D37", "#E2E5EB"), ["Stroke"] = ("#262C35", "#D9DDE4"),
        ["Text"] = ("#ECEEF2", "#14161B"), ["Dim"] = ("#8E97A6", "#5B6473"), ["Accent"] = ("#8B5CF6", "#7C3AED"),
        ["Accent2"] = ("#22D3EE", "#0891B2"), ["Danger"] = ("#F43F5E", "#E11D48"), ["Warn"] = ("#FBBF24", "#B45309"),
    };

    /// <summary>The colours of the moment, also for what isn't WPF (tray menu, phone page).</summary>
    static volatile Dictionary<string, Color> _colors = new();

    /// <summary>The dark one of the two colours that writing on a picture's button has.</summary>
    public static readonly Color Ink = Color.FromRgb(0x0C, 0x0E, 0x13);
    /// <summary>All of them, to work on.</summary>
    public static Dictionary<string, Color> Colours() => new(_colors);
    public static Color Shade(string key) => _colors.TryGetValue(key, out var c) ? c : Parse(Palette[key].Dark);
    public static string Hex(string key) => Hex(Shade(key));
    public static string Hex(Color c) => $"#{c.R:X2}{c.G:X2}{c.B:X2}";
    static Color Parse(string hex) => (Color)ColorConverter.ConvertFromString(hex);

    /// <summary>A colour the user may set: a known name and #RRGGBB.</summary>
    public static bool IsThemeColor(string key, string? hex) =>
        Palette.ContainsKey(key) && hex != null && System.Text.RegularExpressions.Regex.IsMatch(hex, "^#[0-9A-Fa-f]{6}$");

    public static Color Mix(Color a, Color b, double t) =>
        Color.FromRgb((byte)Math.Round(a.R + (b.R - a.R) * t), (byte)Math.Round(a.G + (b.G - a.G) * t), (byte)Math.Round(a.B + (b.B - a.B) * t));

    static double Luminance(Color c)
    {
        static double L(byte x) { double v = x / 255.0; return v <= 0.03928 ? v / 12.92 : Math.Pow((v + 0.055) / 1.055, 2.4); }
        return 0.2126 * L(c.R) + 0.7152 * L(c.G) + 0.0722 * L(c.B);
    }

    /// <summary>How well one colour reads on another: 1 = not at all, 21 = black on white.</summary>
    public static double Contrast(Color a, Color b)
    {
        double x = Luminance(a), y = Luminance(b);
        return (Math.Max(x, y) + 0.05) / (Math.Min(x, y) + 0.05);
    }

    /// <summary>White where it reads (as the app always had it), dark on light colours.</summary>
    public static Color Readable(Color on) => Contrast(Colors.White, on) >= 2.6 ? Colors.White : Color.FromRgb(0x14, 0x16, 0x1B);

    /// <summary>One colour of a set: the user's, or the app's own.</summary>
    public static Color ColorIn(Dictionary<string, string> mine, string key, bool dark) =>
        Parse(mine.TryGetValue(key, out var hex) && IsThemeColor(key, hex) ? hex : dark ? Palette[key].Dark : Palette[key].Light);

    static Dictionary<string, Color> Build(Settings s, bool dark)
    {
        var mine = dark ? s.ThemeDark : s.ThemeLight;
        var c = Palette.ToDictionary(p => p.Key, p => ColorIn(mine, p.Key, dark));
        c["DangerSoft"] = Color.FromArgb(dark ? (byte)0x33 : (byte)0x1F, c["Danger"].R, c["Danger"].G, c["Danger"].B);
        c["DangerText"] = Mix(c["Danger"], c["Text"], dark ? 0.35 : 0);
        c["OnAccent"] = Readable(c["Accent"]);
        c["OnDanger"] = Readable(c["Danger"]);
        c["Edge"] = Mix(c["Hover"], c["Dim"], 0.3);  // outlines of switches and ticks, the scroll bar
        c["Good"] = Parse(dark ? "#6FCF97" : "#1B7A4B");
        c["Info"] = Parse(dark ? "#7DB0F0" : "#1D62C4");
        c["Knob"] = Mix(c["Dim"], c["Text"], dark ? 0.45 : 0);
        return c;
    }

    /// <summary>Puts the theme's colours into the app's resources (the panel's styles pick them up live).</summary>
    void ApplyTheme()
    {
        IsDark = _settings.Theme switch { "light" => false, "auto" => WindowsUsesDark(), _ => true };
        var old = _colors;
        var now = Build(_settings, IsDark);
        _colors = now;
        PhoneServer.Colors = Build(_settings, true); // the phone page only has a dark look
        // Into Theme.xaml's own dictionary, where the styles live, so their DynamicResource follows.
        var theme = Resources.MergedDictionaries.FirstOrDefault(d => d.Contains("Bg")) ?? Resources;
        foreach (var (key, color) in now)
        {
            if (old.TryGetValue(key, out var had) && had == color) continue; // each change repaints everything that uses it
            var b = new SolidColorBrush(color);
            b.Freeze();
            theme[key] = b;
        }
        // What the panel has its own of (ControlPanel.Paint): here for the other windows and for what opens by itself.
        theme["Solid"] = theme["Side"]; theme["MenuFill"] = theme["Side"]; theme["MenuRim"] = theme["Stroke"];
        theme["BtnFill"] = Brushes.Transparent; theme["BtnRim"] = theme["Edge"]; theme["SegBack"] = Brushes.Transparent;
        theme["Bar"] = theme["Edge"]; theme["MainFill"] = theme["Accent"]; theme["PickFill"] = theme["Hover"];
        _panel?.Paint();
    }

    static bool WindowsUsesDark()
    {
        try { return Microsoft.Win32.Registry.CurrentUser.OpenSubKey(@"Software\Microsoft\Windows\CurrentVersion\Themes\Personalize")?.GetValue("AppsUseLightTheme") is not int v || v == 0; }
        catch { return true; }
    }

    public void SetTheme(string theme)
    {
        _settings.Theme = theme;
        _settings.Save();
        if (IsDark != theme switch { "light" => false, "auto" => WindowsUsesDark(), _ => true }) _panel?.BeforeThemeTurns();
        ApplyTheme();
        _panel?.ThemeChanged();
    }

    // ---------- the user's own colours ----------

    Dictionary<string, string> MyColors => IsDark ? _settings.ThemeDark : _settings.ThemeLight;

    /// <summary>Changes one colour of the set in use (null = back to the app's own). While dragging: save = false.</summary>
    public void SetThemeColor(string key, string? hex, bool save)
    {
        if (hex == null) MyColors.Remove(key);
        else if (IsThemeColor(key, hex)) MyColors[key] = hex.ToUpperInvariant();
        ApplyTheme();
        if (save) _settings.Save();
    }

    public void ResetThemeColors()
    {
        MyColors.Clear();
        ApplyTheme();
        _settings.Save();
    }

    /// <summary>
    /// Everything else in the family of the main colour: the same light and dark steps as the app's own set, tinted
    /// with its hue. Danger and warning stay red and yellow.
    /// </summary>
    public void TintFromAccent()
    {
        foreach (var (key, hex) in Tint(Hex("Accent"), IsDark)) MyColors[key] = hex;
        ApplyTheme();
        _settings.Save();
    }

    /// <summary>How strong (times the main colour's own strength) and how bright each part of a family is.</summary>
    static readonly Dictionary<string, (double S, double V, double LightS, double LightV)> Family = new()
    {
        ["Bg"] = (.68, .090, .035, .965), ["Side"] = (.60, .150, .012, 1), ["Card"] = (.60, .135, 0, 1), ["Card2"] = (.52, .20, .075, .93),
        ["Hover"] = (.46, .26, .11, .885), ["Stroke"] = (.42, .27, .11, .85), ["Text"] = (.03, .95, .40, .13), ["Dim"] = (.17, .76, .34, .40),
    };

    /// <summary>A main colour and the whole app in its family: one hue, from the background to the faint text.</summary>
    public static Dictionary<string, string> Tint(string accent, bool dark)
    {
        var a = Parse(accent);
        var (h, s, _) = Hsv.From(a);
        double k = Math.Min(1, s * 1.25);
        var set = new Dictionary<string, string> { ["Accent"] = accent };
        foreach (var (key, f) in Family) set[key] = Hex(Hsv.To(h, k * (dark ? f.S : f.LightS), dark ? f.V : f.LightV));
        set["Accent2"] = Hex(Mix(a, dark ? Colors.White : Color.FromRgb(0x80, 0x88, 0x92), .5));
        return set;
    }

    /// <summary>As themes were worked out up to 3.7: only to know such a theme when it's met.</summary>
    public static Dictionary<string, string> TintBefore(string accent, bool dark)
    {
        var set = new Dictionary<string, string> { ["Accent"] = accent };
        Color Own(string key) => Parse(dark ? Mint[key].Dark : Mint[key].Light);
        var (h, s, _) = Hsv.From(Parse(accent));
        foreach (var key in new[] { "Bg", "Side", "Card", "Card2", "Hover", "Stroke", "Text", "Dim" })
        {
            var (_, s0, v0) = Hsv.From(Own(key));
            set[key] = Hex(Hsv.To(h, Math.Min(0.6, s0 * 2 * s), v0));
        }
        var (_, s2, v2) = Hsv.From(Own("Accent2"));
        set["Accent2"] = Hex(Hsv.To(h - 50, s2 * Math.Min(1, s * 1.4), v2));
        return set;
    }

    /// <summary>Both looks' colours from a theme. Colours of the user's own that aren't saved anywhere can be had back.</summary>
    public void UseTheme(UserTheme theme)
    {
        var now = new UserTheme { Dark = new(_settings.ThemeDark), Light = new(_settings.ThemeLight) };
        bool saved = Themes.Ready.Concat(_settings.MyThemes).Any(t => t.SameColors(now));
        if (!saved && !theme.SameColors(now)) _settings.ThemeUndo = now;
        else if (_settings.ThemeUndo?.SameColors(theme) == true) _settings.ThemeUndo = null;
        var t = theme.Clean();
        _settings.ThemeDark = t.Dark;
        _settings.ThemeLight = t.Light;
        ApplyTheme();
        _settings.Save();
    }

    /// <summary>Opens the panel anew where it was: another language, or glass instead of none.</summary>
    public void ReopenPanel(string? page = null)
    {
        if (_panel == null || !_panel.IsLoaded) return;
        page ??= _panel.CurrentPage;
        var bounds = new Rect(_panel.Left, _panel.Top, _panel.Width, _panel.Height);
        var state = _panel.WindowState;
        _panel.Close();
        _panel = new ControlPanel(this) { WindowStartupLocation = WindowStartupLocation.Manual, Left = bounds.Left, Top = bounds.Top, Width = bounds.Width, Height = bounds.Height };
        _panel.Closed += (_, _) => { _panel = null; Tick(); };
        _panel.Show();
        _panel.WindowState = state;
        _panel.ShowPage(page);
    }

    /// <summary>Pictures of every kind behind the home page: the play button stands out on each, and the words read.</summary>
    async Task PlayTest(Action<string, bool, string> check, string dir)
    {
        var p = _panel!;
        var game = new LibraryGame { Source = "Steam", Id = "t", Name = "A Test Game", LastPlayed = DateTime.Now };
        ControlPanel.Sample = (new() { game }, new());
        p.ShowSample();
        p.ShowPage("home");
        await Task.Delay(300);
        var sorts = new (string Name, Func<int, int, int> Grey)[] { ("white", (_, _) => 255), ("black", (_, _) => 0), ("grey", (_, _) => 128), ("light grey", (_, _) => 190), ("squares", (x, y) => (x / 30 + y / 30) % 2 * 255), ("one half", (x, _) => x < 480 ? 255 : 0) };
        foreach (bool dark in new[] { true, false })
        {
            _settings.Theme = dark ? "dark" : "light";
            _settings.ThemeDark.Clear(); _settings.ThemeLight.Clear();
            ApplyTheme();
            foreach (var (name, grey) in sorts)
            {
                var px = new byte[960 * 310];
                for (int y = 0; y < 310; y++) for (int x = 0; x < 960; x++) px[y * 960 + x] = (byte)grey(x, y);
                var png = new System.Windows.Media.Imaging.PngBitmapEncoder();
                png.Frames.Add(System.Windows.Media.Imaging.BitmapFrame.Create(System.Windows.Media.Imaging.BitmapSource.Create(960, 310, 96, 96, PixelFormats.Gray8, null, px, 960)));
                string art = System.IO.Path.Combine(dir, $"art-{(dark ? "d" : "l")}-{name.Replace(' ', '-')}.png");
                using (var f = System.IO.File.Create(art)) png.Save(f);
                game.Hero = art;
                bool there = await p.TestArt(art);
                Color fill = p.Painted("PlayFill"), on = p.Painted("PlayOn"), behind = p.PlayBehind;
                double out_ = Contrast(fill, behind), words = p.WordsRead();
                bool light = Contrast(behind, Ink) > Contrast(behind, Colors.White) * 2;
                check($"play button on {name}, {(dark ? "dark" : "light")}", there && out_ >= 3 && Contrast(fill, on) > 12 && (!light || fill == Ink), $"{Hex(fill)} on {Hex(behind)} {out_:0.0}, words {words:0.0}");
                check($"the game's name reads on {name}, {(dark ? "dark" : "light")}", words >= 4.5, $"{words:0.0}");
            }
        }
        p.ShowPage("gpu");
        await Task.Delay(150);
        var strip = p.BackNow;
        p.ShowPage("home");
        await Task.Delay(150);
        check("the picture fills the home page again after another page", strip == GameBack.How.Strip && p.BackNow == GameBack.How.Home, $"{strip}, {p.BackNow}");
        _settings.Theme = "dark";
        ApplyTheme();
        ControlPanel.Sample = null;
        await p.TestArt(null);
    }

    static readonly string[] AllPages = { "home", "library", "sessions", "assist", "saves", "boost", "lab", "gpu", "board", "health", "check", "apps", "tools", "clean", "net", "theme", "look", "wall", "widgets", "alerts", "general", "phone" };

    /// <summary>
    /// Every page is opened in one set of colours, then the colours change under it: nothing on any page may still have one of
    /// those before. (Up to 3.7 the buttons did, and only their edges changed.)
    /// </summary>
    [System.Runtime.InteropServices.DllImport("user32.dll", EntryPoint = "SendMessageW")] static extern nint AskWindow(nint h, int m, nint w, nint l);
    [System.Runtime.InteropServices.DllImport("user32.dll")] static extern bool GetWindowRect(nint h, out Native.RECT r);

    /// <summary>What Windows is told about the panel's own frame: its edges, its bar and its buttons, also when it fills the screen.</summary>
    async Task FrameTest(Action<string, bool, string> check)
    {
        var p = _panel!;
        nint Of(Window w) => new System.Windows.Interop.WindowInteropHelper(w).Handle;
        int Hit(Window w, double x, double y) => (int)AskWindow(Of(w), 0x84, 0, (nint)(((int)y & 0xFFFF) << 16 | (int)x & 0xFFFF));
        int[] Edges(Window w, int inside)
        {
            GetWindowRect(Of(w), out var r);
            int l = r.Left + inside, t = r.Top + 2, e = r.Right - 1 - inside, b = r.Bottom - 1 - inside, mx = (r.Left + r.Right) / 2, my = (r.Top + r.Bottom) / 2;
            return new[] { Hit(w, l, t), Hit(w, mx, t), Hit(w, e, t), Hit(w, l, my), Hit(w, e, my), Hit(w, l, b), Hit(w, mx, b), Hit(w, e, b) };
        }
        int On(FrameworkElement e) { var c = e.PointToScreen(new Point(e.ActualWidth / 2, e.ActualHeight / 2)); return Hit(p, c.X, c.Y); }
        var plain = new Window { Width = 600, Height = 400, Left = 200, Top = 200, FlowDirection = p.FlowDirection, ShowActivated = false, ShowInTaskbar = false };
        plain.Show();
        await Task.Delay(100);
        int[] want = Edges(plain, 3), have = Edges(p, 2);
        plain.Close();
        check("the window's edges can be taken like any other window's", want.SequenceEqual(have), $"{string.Join(' ', have)} instead of {string.Join(' ', want)}");
        void Bar(string how)
        {
            var a = p.SearchButton.PointToScreen(new Point(p.SearchButton.ActualWidth / 2, p.SearchButton.ActualHeight / 2));
            var b = p.SecSettings.PointToScreen(new Point(p.SecSettings.ActualWidth / 2, p.SecSettings.ActualHeight / 2));
            int empty = Hit(p, a.X + (b.X - a.X) * .4, a.Y);
            var got = new[] { On(p.MinButton), On(p.MaxButton), On(p.CloseButton), On(p.SearchButton), On(p.SecHome), On(p.SecSettings), empty, On(p.PageScroll) };
            check($"{how}: buttons take clicks, the empty bar moves the window", got.SequenceEqual(new[] { 1, 9, 1, 1, 1, 1, 2, 1 }), string.Join(' ', got));
        }
        Bar("as a window");
        p.WindowState = WindowState.Maximized;
        await Task.Delay(400);
        Bar("filling the screen");
        var screen = Native.MonitorRect(Native.MonitorFromWindow(Of(p), Native.MONITOR_DEFAULTTONEAREST));
        Point one = p.Root.PointToScreen(new Point(0, 0)), two = p.Root.PointToScreen(new Point(p.Root.ActualWidth, p.Root.ActualHeight));
        double left = Math.Min(one.X, two.X), right = Math.Max(one.X, two.X);
        check("filling the screen: nothing of it is outside", left >= screen.Left - 1 && right <= screen.Right + 1 && one.Y >= screen.Top - 1 && two.Y <= screen.Bottom + 1 && left <= screen.Left + 2 && one.Y <= screen.Top + 2,
            $"{left:0},{one.Y:0} to {right:0},{two.Y:0} on {screen.Left},{screen.Top} to {screen.Right},{screen.Bottom}");
        p.WindowState = WindowState.Normal;
        await Task.Delay(300);
        Bar("and back again");
    }

    async Task PaintTest(Action<string, bool, string> check)
    {
        var p = _panel!;
        // Two sets without a colour in common, nor one that's written in the code.
        Dictionary<string, string> Set(int from) => Palette.Keys.Select((k, i) => (k, c: $"#{from + i * 3:X2}{(k is "Text" or "Dim" or "SideText" ? 0xD0 : 0x18) + i:X2}{(from * 3 + i * 5) % 200 + 20:X2}")).ToDictionary(x => x.k, x => x.c);
        Dictionary<string, string> one = Set(0x21), two = Set(0x83);
        UseTheme(new UserTheme { Dark = one });
        foreach (var page in AllPages) { p.ShowPage(page); await Task.Delay(page is "wall" or "library" or "check" ? 700 : 160); }
        UseTheme(new UserTheme { Dark = two });
        var gone = one.Values.ToDictionary(v => Parse(v), v => one.First(x => x.Value == v).Key);
        var left = new List<string>();
        int seen = 0, live = 0;
        foreach (var page in AllPages)
        {
            p.ShowPage(page);
            await Task.Delay(120);
            Look(p, page);
        }
        check("no page keeps a colour of the theme before", left.Count == 0, $"{seen} coloured things looked at, {live} in the new colours{(left.Count == 0 ? "" : ": " + string.Join("; ", left.Distinct().Take(12)))}");
        // Up to 3.7 the drives' health took the processor's readings away for good, and crashed one exit in three.
        p.ShowPage("health");
        for (int i = 0; i < 100 && p.DisksLoading; i++) await Task.Delay(50);
        await Task.Delay(100);
        var parts = typeof(LibreHardwareMonitor.Hardware.Computer).Assembly.GetType("LibreHardwareMonitor.Hardware.OpCode")?.GetField("Rdtsc", (System.Reflection.BindingFlags)56);
        check("looking at the drives leaves the processor readable", parts != null && parts.GetValue(null) != null, "");
        check("and most of it is in the new ones", live > 400, live.ToString());
        check("the window itself", (p.Background as SolidColorBrush)?.Color == Shade("Bg"), $"{(p.Background as SolidColorBrush)?.Color}");

        void Look(DependencyObject o, string page)
        {
            if (o is UIElement { Visibility: Visibility.Collapsed }) return;
            foreach (var (what, b) in o switch
            {
                System.Windows.Controls.Border x => new[] { ("background", x.Background), ("edge", x.BorderBrush) },
                System.Windows.Controls.TextBlock x => new[] { ("text", x.Foreground) },
                System.Windows.Controls.Panel x => new[] { ("background", x.Background) },
                System.Windows.Shapes.Shape x => new[] { ("fill", x.Fill), ("line", x.Stroke) },
                System.Windows.Controls.Control x => new[] { ("background", x.Background), ("text", x.Foreground), ("edge", x.BorderBrush) },
                _ => Array.Empty<(string, Brush)>(),
            })
            {
                if (b is not SolidColorBrush s || s.Color.A == 0) continue;
                seen++;
                var c = Color.FromRgb(s.Color.R, s.Color.G, s.Color.B);
                if (gone.TryGetValue(c, out var key))
                {
                    string name = (o as System.Windows.Controls.TextBlock)?.Text ?? (o as FrameworkElement)?.Name ?? "";
                    left.Add($"{page}: {what} of {o.GetType().Name} '{name[..Math.Min(24, name.Length)]}' still {key}");
                }
                else if (two.ContainsValue(Hex(c))) live++;
            }
            for (int i = 0, n = VisualTreeHelper.GetChildrenCount(o); i < n; i++) Look(VisualTreeHelper.GetChild(o, i), page);
        }
    }

    /// <summary>--themetest: drives the colour wheel off screen and checks what comes out. Nothing is saved.</summary>
    async Task ThemeTest(string file)
    {
        Settings.NoSave = true;
        var log = new List<string>();
        void Check(string what, bool ok, string more = "") => log.Add($"{(ok ? "ok  " : "FAIL")} {what} {more}");
        try
        {
            _settings.Theme = "dark"; _settings.ThemeDark.Clear(); _settings.ThemeLight.Clear();
            ApplyTheme();
            for (int i = 0; i < 4000; i++)
            {
                var c = Color.FromRgb((byte)(i * 37), (byte)(i * 91), (byte)(i * 13 / 3));
                var (h, s, v) = Hsv.From(c);
                if (Hsv.To(h, s, v) != c) { Check("hsv there and back", false, Hex(c)); break; }
                if (i == 3999) Check("hsv there and back", true);
            }
            _settings.Glass = false; // whatever this PC has it on
            _panel = new ControlPanel(this) { Left = -4000, Top = 40, ShowActivated = false, WindowStartupLocation = WindowStartupLocation.Manual };
            _panel.Show();
            _panel.ShowPage("theme");
            await Task.Delay(600);
            var first = _panel;
            var w = _panel.ThemeWheel!;
            string Res(string key) => Hex(((SolidColorBrush)FindResource(key)).Color);

            Check("wheel starts on the main colour", Hex(w.Color) == Palette["Accent"].Dark, Hex(w.Color));
            // right = red, top = 90° (yellow-green), left = cyan, middle = white
            foreach (var (p, want) in new[] { (new Point(210, 105), "#FF0000"), (new Point(105, 0), "#80FF00"), (new Point(0, 105), "#00FFFF"), (new Point(105, 210), "#8000FF"), (new Point(105, 105), "#FFFFFF") })
            {
                w.Drive(p, 201, false);
                await Task.Delay(120);
                Check($"disc {p.X:0},{p.Y:0}", Res("Accent") == want, $"{Res("Accent")} want {want}");
            }
            Check("dark writing on a white button", Res("OnAccent") == "#14161B", Res("OnAccent"));
            w.Drive(new Point(900, 105), 105, true);
            await Task.Delay(120);
            Check("outside the disc = its edge, half bright", Res("Accent") == "#800000" && _settings.ThemeDark["Accent"] == "#800000", Res("Accent"));
            Check("the panel's buttons follow", _panel.Painted("MainFill") == Shade("Accent") && _panel.Painted("Accent") == Shade("Accent"), Hex(_panel.Painted("MainFill")));
            Check("light look untouched", _settings.ThemeLight.Count == 0);

            w.Drive(null, 9, true); // black…
            await Task.Delay(60);
            w.Drive(new Point(0, 105), null, true); // …and the disc brings colour back
            await Task.Delay(60);
            Check("a colour after black", Res("Accent") == "#00FFFF", Res("Accent"));

            w.Box.Text = "22c55e";
            await Task.Delay(120);
            Check("typed code", Res("Accent") == "#22C55E", Res("Accent"));
            w.Box.Text = "zz";
            await Task.Delay(120);
            Check("nonsense ignored", Res("Accent") == "#22C55E", Res("Accent"));

            for (int i = 0; i < 300; i++) w.Drive(new Point(105 + 90 * Math.Cos(i / 20.0), 105 + 90 * Math.Sin(i / 20.0)), null, false);
            var sw = System.Diagnostics.Stopwatch.StartNew();
            SetThemeColor("Card", "#203040", false);
            await Dispatcher.InvokeAsync(() => { }, System.Windows.Threading.DispatcherPriority.ContextIdle);
            log.Add($"     one repaint: {sw.ElapsedMilliseconds} ms");

            TintFromAccent();
            Check("tint fills the family", _settings.ThemeDark.ContainsKey("Bg") && _settings.ThemeDark.ContainsKey("Text") && !_settings.ThemeDark.ContainsKey("Danger"));
            var copy = System.Text.Json.JsonSerializer.Deserialize<Settings>(System.Text.Json.JsonSerializer.Serialize(_settings))!;
            Check("survives saving", copy.ThemeDark.Count == _settings.ThemeDark.Count && copy.ThemeDark["Accent"] == _settings.ThemeDark["Accent"]);

            string phone = PhoneServer.Painted();
            Check("phone page in the same colours", !phone.Contains("{{") && phone.Contains("--acc:" + Res("Accent")) && phone.Contains("--bg:" + Res("Bg")));
            System.IO.File.WriteAllText(System.IO.Path.ChangeExtension(file, ".html"), phone);

            // Ready-made themes: everything on them can be read.
            foreach (var t in Themes.Ready)
                foreach (bool dark in new[] { true, false })
                {
                    var set = dark ? t.Dark : t.Light;
                    double C(string a, string b) => Contrast(ColorIn(set, a, dark), ColorIn(set, b, dark));
                    var low = new[] { ("Text", "Card", 7), ("Text", "Bg", 7), ("Text", "Side", 7), ("Text", "Card2", 7), ("Text", "Hover", 7), ("Dim", "Card", 4), ("Dim", "Bg", 4), ("Dim", "Side", 4), ("Accent", "Card", 3), ("Warn", "Card", 3), ("Danger", "Card", 3) }
                        .Where(x => C(x.Item1, x.Item2) < x.Item3).Select(x => $"{x.Item1}/{x.Item2} {C(x.Item1, x.Item2):0.0}").ToList();
                    double on = Contrast(Readable(ColorIn(set, "Accent", dark)), ColorIn(set, "Accent", dark));
                    if (on < 2.6) low.Add($"button {on:0.0}");
                    Check($"theme {Array.IndexOf(Themes.Ready, t)} {(dark ? "dark" : "light")} reads", low.Count == 0, string.Join(", ", low));
                }

            // Themes through the page's own buttons.
            var before = new UserTheme { Dark = new(_settings.ThemeDark), Light = new(_settings.ThemeLight) };
            int had = _settings.MyThemes.Count;
            _panel._themeTools.Use(Themes.Ready[3]);
            Check("ready theme on", Res("Accent") == Themes.Ready[3].Dark["Accent"] && _settings.ThemeLight["Accent"] == Themes.Ready[3].Light["Accent"]);
            Check("unsaved colours kept", _settings.ThemeUndo?.SameColors(before) == true);
            _panel._themeTools.Use(_settings.ThemeUndo!);
            Check("…and back", Res("Accent") == before.Dark["Accent"] && _settings.ThemeUndo == null);
            _panel._themeTools.Save("  ثيم\u202E  أبو مجد 🎮 ");
            var made = _settings.MyThemes[^1];
            Check("saved under a clean name", made.Name == "ثيم أبو مجد 🎮" && made.SameColors(before), made.Name);
            _panel._themeTools.Save("ثيم أبو مجد 🎮");
            Check("same name gets a number", _settings.MyThemes.Count == had + 2 && _settings.MyThemes[^1].Name.EndsWith("(2)"));
            string code = Themes.ToCode(made);
            log.Add($"     code: {code.Length} letters  {code}");
            var got = Themes.FromCode("شوف هالثيم: " + code + "\nحلو؟");
            Check("code there and back", got != null && got.Name == made.Name && got.SameColors(made) && got.Dark.Count == made.Dark.Count);
            Check("a cut code is refused", Themes.FromCode(code[..^3]) == null && Themes.FromCode(code[..20]) == null);
            Check("a changed code is refused", Themes.FromCode(code[..30] + (code[30] == 'A' ? 'B' : 'A') + code[31..]) == null);
            Check("other text is refused", Themes.FromCode("") == null && Themes.FromCode("GH1-hello") == null && Themes.FromCode("GH1-" + new string('_', 300)) == null);
            Check("every ready theme as a code", Themes.Ready.All(t => Themes.FromCode(Themes.ToCode(t)) is { } r && r.SameColors(t) && r.Name == t.Name));
            var all12 = new UserTheme { Name = new string('ض', 30), Dark = Themes.Keys.ToDictionary(k => k, _ => "#ABCDEF"), Light = Themes.Keys.ToDictionary(k => k, _ => "#123456") };
            Check("the longest code", Themes.FromCode(Themes.ToCode(all12)) is { } big && big.SameColors(all12) && big.Name == all12.Name, $"{Themes.ToCode(all12).Length} letters");
            // Themes and settings from 2.3: nothing of theirs may change its look.
            var few = new UserTheme { Name = "قديم", Dark = new() { ["Accent"] = "#E5E7EB", ["Bg"] = "#151515" } };
            var old = Themes.FromCode("GH1-" + Themes.ToCode(few)[4..]);
            Check("a code from 2.3 keeps the colours of 2.3", old != null && old.Dark["Accent"] == "#E5E7EB" && old.Dark["Card"] == Classic["Card"].Dark && old.Light["Accent"] == Classic["Accent"].Light);
            Check("a new code stays as it is", Themes.FromCode(Themes.ToCode(few)) is { } now && now.Dark.Count == 2 && now.Light.Count == 0);
            var from23 = Settings.Migrate(new Settings { ThemeDark = new() { ["Accent"] = "#E5E7EB", ["Bg"] = "#151515" }, MyThemes = new() { new() { Name = "لي", Dark = new() { ["Accent"] = "#22C55E" } } } });
            Check("2.3's own colours: new look on, theirs one click away", from23.Look == 2 && from23.ThemeDark.Count == 0 && from23.ThemeLight.Count == 0
                && from23.ThemeUndo is { } u && u.Dark["Bg"] == "#151515" && u.Dark["Text"] == Classic["Text"].Dark && u.Light["Bg"] == Classic["Bg"].Light);
            Check("saved themes are filled up with the old colours", from23.MyThemes[0].Dark["Accent"] == "#22C55E" && from23.MyThemes[0].Dark["Bg"] == Classic["Bg"].Dark);
            from23.ThemeDark["Accent"] = "#FF8800";
            Check("only once", Settings.Migrate(from23).ThemeDark["Accent"] == "#FF8800");
            var from37 = Settings.Migrate(new Settings { Look = 1, Glass = true, ThemeDark = new() { ["Accent"] = "#123456" } });
            Check("3.7's own colours stay on, the glass waits for its switch", from37.Look == 2 && !from37.Glass && from37.GameBack && from37.ThemeDark["Accent"] == "#123456");
            string wrong = "";
            for (int n = 0; n <= 14; n++)
                foreach (double wide in new[] { 300.0, 500, 759, 760, 860, 1040, 1800 })
                {
                    var at = GameWall.Spots(wide, n);
                    if (at.Length != n || at.Any(r => r.X < -.01 || r.Right > wide + .01 || r.Width < 40 || r.Height < 40)) wrong += $" {n} in {wide}: out of it;";
                    for (int a = 0; a < n; a++) for (int b = a + 1; b < n; b++) { var both = Rect.Intersect(at[a], at[b]); if (!both.IsEmpty && both.Width > .01 && both.Height > .01) wrong += $" {n} in {wide}: {a} on {b};"; }
                }
            Check("the wall of games: every picture has its own place", wrong == "", wrong);
            Check("someone new: nothing to go back to", Settings.Migrate(new Settings()) is { ThemeUndo: null, Look: 2, Glass: false, GameBack: true });
            _panel._themeTools.AddCode(code);
            Check("a theme you have isn't added twice", _settings.MyThemes.Count == had + 2);
            _panel._themeTools.AddCode(Themes.ToCode(all12));
            Check("a new one is added and put on", _settings.MyThemes.Count == had + 3 && Res("Bg") == "#ABCDEF");
            _panel._themeTools.AddCode("كلام فاضي");
            Check("nonsense adds nothing", _settings.MyThemes.Count == had + 3 && Res("Bg") == "#ABCDEF");
            UseTheme(before);
            _settings.ThemeLight.Clear();
            ApplyTheme();

            await PaintTest(Check);
            Check("the panel is never opened anew for a colour", ReferenceEquals(first, _panel));
            await PlayTest(Check, System.IO.Path.GetDirectoryName(System.IO.Path.GetFullPath(file))!);
            await FrameTest(Check);
            if (Glass.Can)
            {
                _settings.Glass = true;
                ReopenPanel("theme");
                _panel!.Left = -4000;
                await Task.Delay(900);
                await PaintTest((what, ok, more) => Check("with glass: " + what, ok, more));
                _settings.Glass = false;
                ReopenPanel("theme");
                _panel!.Left = -4000;
                await Task.Delay(500);
            }
            UseTheme(before);
            _settings.ThemeLight.Clear();
            ApplyTheme();
            var mine = Res("Bg");
            SetTheme("light");
            await Task.Delay(400);
            Check("light has its own", Res("Bg") == Palette["Bg"].Light && Res("Accent") == Palette["Accent"].Light, Res("Bg"));
            SetThemeColor("Accent", "#0EA5E9", true);
            SetTheme("dark");
            await Task.Delay(400);
            Check("dark came back as it was", Res("Bg") == mine && _settings.ThemeLight.Count == 1, Res("Bg"));
            ResetThemeColors();
            Check("reset", Palette.All(p => Res(p.Key) == p.Value.Dark) && _settings.ThemeDark.Count == 0 && _settings.ThemeLight.Count == 1);
            Check("bad colours refused", !IsThemeColor("Accent", "red") && !IsThemeColor("Nope", "#112233") && !IsThemeColor("Accent", null) && IsThemeColor("Accent", "#112233"));
        }
        catch (Exception ex) { log.Add("FAIL " + ex); }
        System.IO.File.WriteAllLines(file, log);
        _panel?.Close();
        ExitApp();
    }
}
