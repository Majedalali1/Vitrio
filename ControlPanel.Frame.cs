using System.Runtime.InteropServices;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Interop;
using System.Windows.Media;

namespace Vitrio;

/// <summary>The window's frame: its own bar on top with its buttons, and the name of the page over the picture.</summary>
public partial class ControlPanel
{
    /// <summary>A page's name and one line about it.</summary>
    static readonly Dictionary<string, (string Title, string Sub)> Heads = new()
    {
        ["library"] = (Tr("مكتبة الألعاب"), Tr("ألعابك من كل المتاجر بمكان واحد، مع ساعات لعبك.")),
        ["sessions"] = (Tr("الجلسات"), Tr("كل مرة بتلعب أكتر من دقيقتين بينحفظ ملخص. اضغط على أي جلسة لتشوف تقريرها.")),
        ["assist"] = (Tr("مساعد اللعب"), Tr("اسأله وإنت عم تلعب: بيشوف صورة اللعبة وبيجاوبك على جنب الشاشة. شغّال بجيميناي المجاني.")),
        ["saves"] = (Tr("نسخ ملفات الحفظ"), Tr("نسخة تلقائية كل ما تفتح اللعبة. إذا خرب الحفظ بترجّع أي نسخة بكبسة.")),
        ["boost"] = (Tr("وضع اللعب"), Tr("بيشتغل لحاله أول ما تفتح لعبة، وبيرجّع كلشي متل ما كان لما تسكّرها.")),
        ["lab"] = (Tr("مختبر الإعدادات"), Tr("اعرف بالأرقام قديش كل إعداد باللعبة بيفرق، بدل ما تخمّن.")),
        ["gpu"] = (Tr("الكرت"), ""),
        ["board"] = (Tr("مراوح الكيس والمضخة"), Tr("سرعة ثابتة أو منحنى حسب حرارة المعالج أو الكرت.")),
        ["health"] = (Tr("صحة الجهاز"), Tr("بيقارن حرارة القطع من أسبوع لأسبوع، وبيفحص الهاردات، وبيقلّك شو بيستاهل ترقية.")),
        ["check"] = (Tr("فحص الجهاز"), Tr("بيفحص الإعدادات اللي بتأثر فعلاً على الألعاب، وبيصلّح اللي بينصلّح بأمان بكبسة.")),
        ["apps"] = (Tr("البرامج والذاكرة"), Tr("شوف مين عم ياكل الرام وذاكرة الكرت، وسكّر اللي ما بتحتاجه قبل ما تلعب.")),
        ["tools"] = (Tr("برامج الإقلاع"), Tr("البرامج والمهام اللي بتشتغل لحالها مع ويندوز.")),
        ["clean"] = (Tr("التنظيف"), Tr("ملفات ما إلها لزمة بتاكل من القرص. ما بينمسح شي مستعمل.")),
        ["net"] = (Tr("النت"), Tr("التحميلات، فحص السرعة، ودمج خطّين نت لتنزيل أسرع.")),
        ["theme"] = (Tr("شكل البرنامج"), Tr("الثيم بيلوّن البرنامج كله: الخلفية والأزرار والخطوط والأرقام.")),
        ["look"] = (Tr("الـ HUD"), Tr("الأرقام اللي فوق اللعبة. أي تعديل بيبين فوراً على الشاشة.")),
        ["wall"] = (Tr("الخلفيات"), Tr("فيديو أو GIF أو صورة خلفية لسطح المكتب، ورا الأيقونات.")),
        ["widgets"] = (Tr("الويدجت"), Tr("كروت على سطح المكتب، دايماً ورا النوافذ. اسحبها بالماوس لمكان ما بدك.")),
        ["alerts"] = (Tr("التنبيهات والصلاة"), Tr("مربع صغير جوّا اللعبة بيشرحلك السبب وشو تعمل.")),
        ["light"] = (Tr("الإضاءة"), Tr("الإضاءة الترحيبية على البورد والرامات والتبريد.")),
        ["general"] = (Tr("عام"), Tr("اللغة، التحديثات، متى يظهر الـHUD، والاختصارات.")),
        ["phone"] = (Tr("شاشة الموبايل"), Tr("الحرارة والفريمات والبينغ على موبايلك، وشاشة اللعب بتضل نظيفة.")),
    };

    void InitFrame()
    {
        StateChanged += (_, _) => FitFrame();
        PageHead.SizeChanged += (_, _) => PaintBack();
        SizeChanged += (_, _) => Dispatcher.BeginInvoke(System.Windows.Threading.DispatcherPriority.Loaded, PaintBack);
        PageScroll.ScrollChanged += (_, e) =>
        {
            Art.Scrolled(e.VerticalOffset);
            if (e.ViewportHeightChange != 0) FitHome();
        };
        Loaded += (_, _) => PaintBack();
        FitFrame();
    }

    void ShowHead()
    {
        string page = CurrentPage;
        PageHead.Visibility = page == "home" ? Visibility.Collapsed : Visibility.Visible;
        PageColumn.MaxWidth = page == "home" ? 1840 : 1240; // text wants short lines, the strip of numbers the window's width
        Dispatcher.BeginInvoke(System.Windows.Threading.DispatcherPriority.Loaded, PaintBack); // the home page too, though it has no head
        if (!Heads.TryGetValue(page, out var h)) return;
        PageTitle.Text = h.Title;
        PageSub.Text = page == "gpu" ? HwText.Text.Replace("\n", Tr("، ")) : h.Sub;
    }

    // ---------- the window's own buttons ----------

    void Min_Click(object sender, RoutedEventArgs e) => WindowState = WindowState.Minimized;
    void Max_Click(object sender, RoutedEventArgs e) => WindowState = WindowState == WindowState.Maximized ? WindowState.Normal : WindowState.Maximized;
    void Close_Click(object sender, RoutedEventArgs e) => Close();

    [DllImport("user32.dll")] static extern int GetSystemMetricsForDpi(int what, uint dpi);
    [DllImport("user32.dll")] static extern bool GetWindowRect(nint h, out Native.RECT r);

    /// <summary>Windows makes a maximized window larger than the screen by its frame: that much stays free.</summary>
    void FitFrame()
    {
        bool max = WindowState == WindowState.Maximized;
        MaxButton.Content = max ? "\uE923" : "\uE922";
        MaxButton.ToolTip = max ? Tr("رجّعها لحجمها") : Tr("كبّر النافذة");
        double k = VisualTreeHelper.GetDpi(this).DpiScaleX;
        uint dpi = (uint)Math.Round(96 * k);
        Root.Margin = max ? new Thickness((GetSystemMetricsForDpi(32, dpi) + GetSystemMetricsForDpi(92, dpi)) / k) : new Thickness(0);
    }

    protected override void OnDpiChanged(DpiScale before, DpiScale now) { base.OnDpiChanged(before, now); FitFrame(); }

    void PaintFrame()
    {
        var h = new WindowInteropHelper(this).Handle;
        if (h == IntPtr.Zero) return;
        var rim = App.Shade("Stroke");
        int dark = App.IsDark ? 1 : 0, colour = rim.R | rim.G << 8 | rim.B << 16; // BGR
        DwmSetWindowAttribute(h, 20, ref dark, 4);   // immersive dark mode
        DwmSetWindowAttribute(h, 34, ref colour, 4); // the thin line around the window
    }

    /// <summary>Windows 11 shows its places for windows over the middle button, if it knows which that is.</summary>
    nint FrameHook(nint h, int m, nint w, nint l, ref bool done)
    {
        const int hitTest = 0x84, down = 0xA1, up = 0xA2, twice = 0xA3, left = 0x2A2, maxButton = 9;
        switch (m)
        {
            case hitTest:
                int px = (short)(l & 0xFFFF), py = (short)(l >> 16 & 0xFFFF);
                if (WindowState == WindowState.Normal && GetWindowRect(h, out var all))
                {
                    // The uppermost edge is there to pull at, also where a button lies: WindowChrome would leave it to the button.
                    double k = VisualTreeHelper.GetDpi(this).DpiScaleX;
                    if (py >= all.Top && py < all.Top + 5 * k)
                    {
                        LightMax(false);
                        done = true;
                        return px < all.Left + 12 * k ? 13 : px >= all.Right - 12 * k ? 14 : 12;
                    }
                }
                bool on = false;
                if (MaxButton.IsVisible)
                    try
                    {
                        var p = MaxButton.PointFromScreen(new Point(px, py));
                        on = p.X >= 0 && p.Y >= 0 && p.X < MaxButton.ActualWidth && p.Y < MaxButton.ActualHeight;
                    }
                    catch (InvalidOperationException) { }
                LightMax(on);
                if (!on) return 0;
                done = true;
                return maxButton;
            case left: LightMax(false); return 0;
            case down or twice when w == maxButton: done = true; return 0;
            case up when w == maxButton: done = true; Max_Click(this, new()); return 0;
        }
        return 0;
    }

    void LightMax(bool on)
    {
        if (on) MaxButton.SetResourceReference(BackgroundProperty, "Hover"); else MaxButton.ClearValue(BackgroundProperty);
    }

    // ---------- search and the small menu ----------

    void Find_Click(object sender, RoutedEventArgs e) => OpenSearch();

    void OpenSearch()
    {
        SearchPopup.IsOpen = true;
        Dispatcher.BeginInvoke(System.Windows.Threading.DispatcherPriority.Input, () => { SearchBox.Focus(); SearchBox.SelectAll(); });
    }

    void More_Click(object sender, RoutedEventArgs e) => LangMenu().IsOpen = true;

    /// <summary>The languages, each written so that someone who can't read the program's own finds it, and stopping the program.</summary>
    internal ContextMenu LangMenu()
    {
        var menu = NewMenu();
        (menu.PlacementTarget, menu.Placement, menu.MinWidth, menu.VerticalOffset) = (MoreButton, System.Windows.Controls.Primitives.PlacementMode.Bottom, 240, -14);
        foreach (var (id, name) in Lang.All)
        {
            var l = id;
            var mi = new MenuItem { Header = new TextBlock { Text = name, FlowDirection = UiExt.DirectionOf(name), HorizontalAlignment = HorizontalAlignment.Left }, IsChecked = Code == l };
            mi.Click += (_, _) => _host.SetLanguage(l);
            menu.Items.Add(mi);
        }
        var stop = new MenuItem { Header = Tr("إيقاف البرنامج") };
        stop.Click += (_, _) => _host.ExitApp();
        menu.Items.Add(stop);
        return menu;
    }
}
