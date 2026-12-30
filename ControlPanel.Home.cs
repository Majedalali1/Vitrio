using System.Windows;
using System.Windows.Controls;
using System.Windows.Controls.Primitives;
using System.Windows.Media;

namespace Vitrio;

/// <summary>The home page: the game you'd go on with, over its own picture, and the PC in one line under it. What needs you comes below.</summary>
public partial class ControlPanel
{
    /// <summary>One number of the page: its line over the last ten minutes (in the tooltip), and from where on it's warm or hot.</summary>
    sealed record HomeTile(TextBlock Now, TextBlock Unit, TextBlock Top, Spark Line, Func<double?> Value, string UnitText, double Warm, double Hot);

    readonly List<HomeTile> _homeTiles = new();
    TextBlock? _homeGpuLine, _homeGpuResult, _heroName;
    Button? _homeNotice, _heroPlay;
    StackPanel? _homeAlerts, _hero, _heroWords;
    Border? _homeAlertCard, _homeGame;
    Grid? _homeFirst;
    int _homeJunk = Sample == null ? -1 : 0, _homeTrend = -1;

    const string Digits = "\u200E"; // numbers keep their order in Arabic

    void BuildHome()
    {
        HomePage.Children.Clear();
        _homeTiles.Clear();
        _homeTrend = -1;
        bool was = _loading;
        _loading = true;
        var dim = (Style)FindResource("DimText");

        // The first thing to see fills the window: the game, and the PC under it
        _homeFirst = new Grid();
        _homeFirst.RowDefinitions.Add(new RowDefinition());
        _homeFirst.RowDefinitions.Add(new RowDefinition { Height = GridLength.Auto });
        _homeGame = new Border { HorizontalAlignment = HorizontalAlignment.Left, VerticalAlignment = VerticalAlignment.Center, Margin = new Thickness(0, 16, 0, 24) };
        if (_glass) (_homeGame.Style, _homeGame.Padding, _homeGame.Margin) = ((Style)FindResource("CardBox"), new Thickness(32, 26, 32, 28), new Thickness(0, 16, 0, 24));
        _homeFirst.Children.Add(_homeGame);
        FillHomeGame();
        if (Sample == null && (_games == null || (DateTime.UtcNow - _scannedAt).TotalSeconds > 60)) ScanGames(); // one may have been installed since

        var strip = new Border { BorderThickness = new Thickness(0, 1, 0, 0), BorderBrush = Ink("Stroke"), Padding = new Thickness(0, 16, 0, 20) };
        if (_glass) (strip.Style, strip.BorderThickness, strip.Padding, strip.Margin) = ((Style)FindResource("CardBox"), new Thickness(0), new Thickness(24, 16, 24, 16), new Thickness(0, 0, 0, 24));
        var cols = new Grid();
        foreach (double part in new[] { 1, 1, 1, 1.05, 1.75 }) cols.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(part, GridUnitType.Star) });
        cols.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto }); // the card's modes stay on one line
        void Put(FrameworkElement e, int at, double room = 24) { e.Margin = new Thickness(0, 0, room, 0); Grid.SetColumn(e, at); cols.Children.Add(e); }
        void Tile(string label, string what, Func<double?> value, string unit, double least, double warm, double hot)
        {
            var now = new TextBlock { FontSize = 30, LineHeight = 40, TextWrapping = TextWrapping.NoWrap };
            var of = new TextBlock { Text = unit, FontSize = 15, FontWeight = FontWeights.Light, Foreground = Ink("Dim"), VerticalAlignment = VerticalAlignment.Bottom, Margin = new Thickness(unit == "°" ? 1 : 4, 0, 0, unit == "°" ? 14 : 7) };
            var row = new StackPanel { Orientation = Orientation.Horizontal, FlowDirection = FlowDirection.LeftToRight, HorizontalAlignment = HorizontalAlignment.Left, Children = { now, of } };
            var line = new Spark { Least = least, Width = 220, Height = 48 };
            line.SetResourceReference(Spark.LineProperty, "Text");
            line.SetResourceReference(Spark.DotProperty, "Accent");
            var top = new TextBlock();
            var tip = new StackPanel { Children = { new TextBlock { Text = what }, top, line } };
            line.Margin = new Thickness(0, 8, 0, 2);
            var box = new StackPanel { Background = Brushes.Transparent, ToolTip = tip };
            box.Children.Add(new TextBlock { Text = label, FontSize = 14, Foreground = Ink("Dim") });
            box.Children.Add(row);
            Put(box, _homeTiles.Count, 16);
            _homeTiles.Add(new(now, of, top, line, value, unit, warm, hot));
        }
        Tile(Tr("الكرت"), Tr("حرارة الكرت"), () => _host.Hw.GpuTemp, "°", 14, 75, 84);
        Tile(Tr("المعالج"), Tr("حرارة المعالج"), () => _host.Hw.CpuTemp, "°", 14, 80, 90);
        Tile(Tr("الرام"), Tr("المستعمل من الرام"), () => _host.Hw.RamTotalGB > 0 ? _host.Hw.RamLoad : null, "%", 20, 85, 93);
        Tile(Tr("البنق"), Tr("البنق للسيرفر"), () => _host.Net.PingMs, "ms", 24, 80, 150);
        Put(HomeWeek(), 4, 32);
        Put(HomeGpu(), 5, 0);
        strip.Child = cols;
        Grid.SetRow(strip, 1);
        _homeFirst.Children.Add(strip);
        HomePage.Children.Add(_homeFirst);

        _homeDays = Card(new StackPanel());
        HomePage.Children.Add(_homeDays);
        FillHomeDays();

        // Things that need you: only there when something does
        var alerts = new StackPanel();
        alerts.Children.Add(H2(Tr("بدها انتباهك")));
        _homeAlerts = new StackPanel();
        alerts.Children.Add(_homeAlerts);
        _homeAlertCard = Card(alerts);
        HomePage.Children.Add(_homeAlertCard);
        FillHomeAlerts();
        if (_homeJunk < 0)
            Task.Run(() => StartupApps.List().Count(i => i.Broken)).ContinueWith(t => Dispatcher.Invoke(() =>
            {
                _homeJunk = t.IsCompletedSuccessfully ? t.Result : 0;
                FillHomeAlerts();
            }));
        FitHome();
        _loading = was;
        UpdateHome();
    }

    /// <summary>The first part is as tall as what can be seen, and its large name as large as there's room for.</summary>
    void FitHome()
    {
        if (_homeFirst == null || PageScroll.ViewportHeight < 1) return;
        _homeFirst.Height = Math.Max(460, PageScroll.ViewportHeight - 8); // 8: the room every page has at its end
        if (_heroName is not { } name) return;
        bool low = PageScroll.ViewportHeight < 600;
        int long_ = name.Text.Length;
        name.FontSize = (long_ <= 20 ? 60 : long_ <= 34 ? 44 : 32) * (low || _glass ? .8 : 1);
        name.LineHeight = Math.Round(name.FontSize * 1.3);
        name.MaxHeight = name.LineHeight * 2 + 1;
    }

    /// <summary>The running game, or the one played or installed last. A new game brings its own picture along.</summary>
    void FillHomeGame()
    {
        var g = _games == null ? null : GameLibrary.Current(_games, _runningGames, S.HomeGame);
        string? file = HomePicture(g);
        if (_games != null) UseArt(file);
        if (_homeGame == null) return;
        _hero = new StackPanel { MaxWidth = _glass ? 400 : 480, HorizontalAlignment = HorizontalAlignment.Left };
        _heroWords = new StackPanel { HorizontalAlignment = HorizontalAlignment.Left };
        (_heroName, _heroPlay) = (null, null);
        _homeGame.ContextMenu = null;
        _homeGame.Child = _hero;
        _hero.Children.Add(_heroWords);
        TextBlock Line(string text) { var t = new TextBlock { Text = text, FontSize = 16, LineHeight = 28, Opacity = .9, TextWrapping = TextWrapping.Wrap }; _heroWords.Children.Add(t); return t; }
        Button Link(string text, Action go) { var b = new Button { Style = (Style)FindResource("Link"), Content = text, FontSize = 15 }; b.Click += (_, _) => go(); return b; }
        var under = new WrapPanel { Margin = new Thickness(0, 14, 0, 0) };
        _homeNotice = Link("", () => _homeAlertCard?.BringIntoView());
        _homeNotice.SetResourceReference(ForegroundProperty, "Warn");

        if (g == null)
        {
            Line(_games == null ? Tr("عم دوّر على الألعاب…") : Tr("ما في ألعاب لسا. ضيف وحدة من المكتبة وبتطلع هون بصورتها."));
            if (_games != null) under.Children.Add(Link(Tr("المكتبة"), () => ShowPage("library")).WithMargin(0, 0, 24, 0));
        }
        else
        {
            if (file == null && GameLibrary.Picture(g, null) is { } icon)
                _hero.Children.Insert(0, new Image { Source = icon, Width = 72, Height = 72, FlowDirection = FlowDirection.LeftToRight, HorizontalAlignment = HorizontalAlignment.Left, Margin = new Thickness(0, 0, 0, 12) });
            bool running = _runningGames.Contains(g.Key);
            _heroName = new TextBlock { Text = g.Name, FontWeight = FontWeights.Medium, FlowDirection = UiExt.DirectionOf(g.Name), HorizontalAlignment = HorizontalAlignment.Left, TextWrapping = TextWrapping.Wrap, TextTrimming = TextTrimming.CharacterEllipsis, ToolTip = g.Name, LineStackingStrategy = LineStackingStrategy.BlockLineHeight };
            TextOptions.SetTextFormattingMode(_heroName, TextFormattingMode.Ideal);
            if (_heroName.FlowDirection != Dir) _heroName.TextAlignment = TextAlignment.Right; // on the side the rest of it is
            _heroWords.Children.Add(_heroName);
            double today = _host.Play.Day(DateTime.Now.Date).Where(d => Lang.Plain(d.Game) == Lang.Plain(g.Name)).Sum(d => d.Minutes);
            string all = g.Minutes >= 1 ? Insights.Hours(g.Minutes) : "";
            Line(running ? Tr("عم تلعبها هلق") + (today >= 1 ? Tr("، ") + Tf($"وصرت لاعب {Insights.Hours(today)} اليوم") : "") : g.New ? Tr("لعبة جديدة، لسا ما لعبتها")
                : all == "" ? Tr("كمّل من وين ما وقفت") : today >= 1 ? Tf($"لعبتها {all}، منهن {Insights.Hours(today)} اليوم") : Tf($"لعبتها {all}"));
            var last = _host.Sessions.History.Where(x => x.AvgFps > 0 && Lang.Plain(x.Game) == Lang.Plain(g.Name)).OrderByDescending(x => x.Start).FirstOrDefault();
            if (last != null) Line(Tf($"آخر مرة كانت {last.AvgFps:0} فريم بالمتوسط"));
            if (!running)
            {
                _heroPlay = new Button { Style = (Style)FindResource("Play"), Content = Tr("العب"), HorizontalAlignment = HorizontalAlignment.Left, Margin = new Thickness(0, 20, 0, 0) };
                var play = _heroPlay;
                play.Click += async (_, _) =>
                {
                    try { GameLibrary.Launch(g); } catch (Exception ex) { App.Note(ex); return; }
                    play.Content = Tr("عم تفتح…");
                    await Task.Delay(20000);
                    play.Content = Tr("العب"); // it didn't open after all: once it runs, there's no button
                };
                _hero.Children.Add(_heroPlay);
            }
            under.Children.Add(Link(Tr("كل الألعاب"), () => ShowPage("library")).WithMargin(0, 0, 24, 0));
            under.Children.Add(Link(S.HomeGame == g.Key ? Tr("شيل التثبيت") : Tr("ثبّتها هون"), () => KeepHome(g)).WithMargin(0, 0, 24, 0));
            if (file == null) under.Children.Add(Link(Tr("حط صورة"), () => PickPicture(g)).WithMargin(0, 0, 24, 0));
            var menu = NewMenu();
            PictureItems(menu, g);
            _homeGame.ContextMenu = menu;
        }
        under.Children.Add(_homeNotice);
        _hero.Children.Add(under);
        FitHome();
        FillHomeAlerts();
        Dispatcher.BeginInvoke(System.Windows.Threading.DispatcherPriority.Loaded, KeepReadable);
    }

    DateTime? _homeDay;   // the day whose bar was pressed
    bool _homeDaysOpen;
    Border? _homeDays;
    TextBlock? _homeDaysArrow;
    readonly List<Border> _homeBars = new();

    static string DayName(DateTime day)
    {
        if (day == DateTime.Now.Date) return Tr("اليوم");
        return System.Globalization.CultureInfo.GetCultureInfo(Lang.Rtl ? "ar" : "en").DateTimeFormat.GetDayName(day.DayOfWeek);
    }

    /// <summary>Short enough to stand over a bar.</summary>
    static string Short(double minutes) => minutes < 1 ? "" : minutes < 60 ? Tf($"{Math.Floor(minutes):0} د") : Tf($"{minutes / 60:0.#} س");

    /// <summary>The last seven days, a bar for each. Pressed, it tells what was played that day.</summary>
    FrameworkElement HomeWeek()
    {
        var today = DateTime.Now.Date;
        var mins = Enumerable.Range(0, 7).Select(i => _host.Play.On(today.AddDays(i - 6))).ToArray();
        bool any = mins.Any(m => m >= 1);
        var box = new StackPanel();
        var head = new DockPanel { Margin = new Thickness(0, 0, 0, 12) };
        _homeDaysArrow = null;
        _homeBars.Clear();
        if (any)
        {
            double sum = mins.Sum();
            var total = new TextBlock { Text = Insights.Hours(sum), FontSize = 14, Margin = new Thickness(12, 0, 0, 0) };
            head.SizeChanged += (_, e) => { if (e.WidthChanged) total.Text = e.NewSize.Width < 220 ? Short(sum) : Insights.Hours(sum); };
            DockPanel.SetDock(total, Dock.Right);
            head.Children.Add(total);
        }
        head.Children.Add(new TextBlock { Text = Tr("آخر 7 أيام"), FontSize = 14, Foreground = Ink("Dim") });
        box.Children.Add(head);
        if (!any) { box.Children.Add(Dim(Tr("بس تلعب بيطلع هون كم ساعة لعبت كل يوم."))); return box; }
        var bars = new UniformGrid { Columns = 7, FlowDirection = FlowDirection.LeftToRight, Margin = new Thickness(-3, 0, -3, 0), Height = 44 };
        double max = Math.Max(60, mins.Max());
        for (int i = 0; i < 7; i++)
        {
            var day = today.AddDays(i - 6);
            var bar = new Border { Height = Math.Max(3, 44 * mins[i] / max), CornerRadius = new CornerRadius(2), VerticalAlignment = VerticalAlignment.Bottom };
            var spot = new Border { Child = bar, Padding = new Thickness(3, 0, 3, 0), Background = Brushes.Transparent, Tag = day, Cursor = System.Windows.Input.Cursors.Hand };
            spot.ToolTip = DayName(day) + Tr("، ") + (mins[i] < 1 ? Tr("ما لعبت") : Insights.Hours(mins[i]));
            spot.MouseEnter += (_, _) => bar.SetResourceReference(Border.BackgroundProperty, "Text");
            spot.MouseLeave += (_, _) => MarkHomeDay(spot);
            spot.MouseLeftButtonUp += (_, _) =>
            {
                bool again = _homeDaysOpen && _homeDay == day;
                (_homeDaysOpen, _homeDay) = (!again, again ? null : day);
                FillHomeDays(true);
            };
            _homeBars.Add(spot);
            MarkHomeDay(spot);
            bars.Children.Add(spot);
        }
        box.Children.Add(bars);
        _homeDaysArrow = new TextBlock { FontFamily = (FontFamily)FindResource("IconFont"), LineHeight = double.NaN, FontSize = 10, Margin = new Thickness(6, 3, 0, 0), VerticalAlignment = VerticalAlignment.Center };
        var more = new Button { Style = (Style)FindResource("Link"), FontSize = 13, Margin = new Thickness(0, 4, 0, -4), Content = new StackPanel { Orientation = Orientation.Horizontal, Children = { new TextBlock { Text = Tr("يوم بيوم") }, _homeDaysArrow } } };
        more.Click += (_, _) => { _homeDaysOpen = !_homeDaysOpen; _homeDay = null; FillHomeDays(true); };
        box.Children.Add(more);
        return box;
    }

    /// <summary>For tests: as if the bar of a day was pressed.</summary>
    internal void OpenHomeDay(DateTime? day) { (_homeDaysOpen, _homeDay) = (true, day); FillHomeDays(true); }

    void MarkHomeDay(Border spot)
    {
        var day = (DateTime)spot.Tag;
        ((Border)spot.Child).SetResourceReference(Border.BackgroundProperty, _homeDaysOpen && _homeDay == day ? "Text" : day == DateTime.Now.Date ? "Accent" : "Bar");
    }

    /// <summary>Every one of the seven days by itself: its hours, its games, and from when to when.</summary>
    void FillHomeDays(bool show = false)
    {
        foreach (var b in _homeBars) MarkHomeDay(b);
        if (_homeDaysArrow != null) _homeDaysArrow.Text = _homeDaysOpen ? "\uE70E" : "\uE70D";
        if (_homeDays == null) return;
        _homeDays.Visibility = _homeDaysOpen ? Visibility.Visible : Visibility.Collapsed;
        _homeDays.Child = null;
        if (!_homeDaysOpen) return;
        var dim = (Style)FindResource("DimText");
        var list = new StackPanel();
        FrameworkElement? picked = null;
        for (int i = 0; i < 7; i++)
        {
            var day = DateTime.Now.Date.AddDays(-i);
            var games = _host.Play.Day(day);
            double all = _host.Play.On(day);
            var row = new Grid();
            row.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(118) });
            row.ColumnDefinitions.Add(new ColumnDefinition());
            var name = new StackPanel();
            name.Children.Add(new TextBlock { Text = DayName(day), FontWeight = FontWeights.Medium });
            name.Children.Add(new TextBlock { Text = $"{day:d/M}", Style = dim, FontSize = 13, FlowDirection = FlowDirection.LeftToRight, HorizontalAlignment = HorizontalAlignment.Left });
            row.Children.Add(name);
            var what = new StackPanel();
            Grid.SetColumn(what, 1);
            row.Children.Add(what);
            if (games.Count == 0) what.Children.Add(new TextBlock { Text = Tr("ما لعبت"), Style = dim });
            else if (games.Count > 1) what.Children.Add(new TextBlock { Text = Tf($"المجموع {Insights.Hours(all)}"), Style = dim, Margin = new Thickness(0, 0, 0, 4) });
            foreach (var g in games)
            {
                var one = new DockPanel { Margin = new Thickness(0, 0, 0, 6) };
                var long_ = new TextBlock { Text = Insights.Hours(g.Minutes), FontWeight = FontWeights.Medium, Margin = new Thickness(16, 0, 0, 0) };
                DockPanel.SetDock(long_, Dock.Right);
                one.Children.Add(long_);
                string title = g.Game == "" ? Tr("لعبة") : g.Game;
                var left = new StackPanel();
                left.Children.Add(new TextBlock { Text = title, FlowDirection = UiExt.DirectionOf(title), HorizontalAlignment = HorizontalAlignment.Left, TextTrimming = TextTrimming.CharacterEllipsis, ToolTip = title });
                var times = new WrapPanel();
                foreach (var (from, to) in g.Times.Where(t => (t.To - t.From).TotalMinutes >= 1))
                    times.Children.Add(new TextBlock { Text = $"{Clock(from)} – {Clock(to)}", Style = dim, FontSize = 13, FlowDirection = FlowDirection.LeftToRight, Margin = new Thickness(0, 1, 14, 0) });
                left.Children.Add(times);
                one.Children.Add(left);
                what.Children.Add(one);
            }
            var spot = new Border { Child = row, CornerRadius = (CornerRadius)FindResource("RoundBtn"), Padding = new Thickness(12, 9, 12, games.Count == 0 ? 9 : 3), Margin = new Thickness(-12, 0, -12, 2) };
            if (day == _homeDay) { spot.SetResourceReference(Border.BackgroundProperty, "PickFill"); picked = spot; }
            list.Children.Add(spot);
        }
        _homeDays.Child = list;
        if (show) Dispatcher.BeginInvoke(System.Windows.Threading.DispatcherPriority.Loaded, () => (picked ?? _homeDays).BringIntoView());
    }

    static string Clock(DateTime t) => t.ToString("HH:mm", System.Globalization.CultureInfo.InvariantCulture);

    FrameworkElement HomeGpu()
    {
        var box = new StackPanel { MaxWidth = 320 };
        box.Children.Add(new TextBlock { Text = Tr("وضع الكرت"), FontSize = 14, Foreground = Ink("Dim"), Margin = new Thickness(0, 0, 0, 6) });
        (_homeGpuLine, _homeGpuResult) = (null, null);
        if (!_host.Gpu.CanAny)
        {
            var why = new Button { Style = (Style)FindResource("Link"), Content = Tr("مو متاح لهالكرت. ليش؟"), FontSize = 13 };
            why.Click += (_, _) => ShowPage("gpu");
            box.Children.Add(why);
            return box;
        }
        var segs = new WrapPanel();
        for (int i = 0; i < S.GpuProfiles.Count; i++)
        {
            int idx = i;
            segs.Children.Add(SegButton(Tr(S.GpuProfiles[i].Name), "homegpu", S.GpuActive == i, () =>
            {
                string r = _host.ApplyGpu(idx);
                if (_homeGpuResult != null)
                {
                    bool bad = r.Split('\n').Any(l => l.StartsWith("✗"));
                    _homeGpuResult.Text = bad ? r.Replace("✗ ", "").Replace("✓ ", "") : "";
                    _homeGpuResult.Visibility = bad ? Visibility.Visible : Visibility.Collapsed;
                }
                UpdateHome();
            }));
        }
        box.Children.Add(segs);
        _homeGpuLine = Dim("").WithMargin(0, 4, 0, 0);
        box.Children.Add(_homeGpuLine);
        _homeGpuResult = new TextBlock { TextWrapping = TextWrapping.Wrap, FontSize = 13, Foreground = Ink("Warn"), Visibility = Visibility.Collapsed };
        box.Children.Add(_homeGpuResult);
        var more = new Button { Style = (Style)FindResource("Link"), Content = Tr("كل إعدادات الكرت"), FontSize = 13, Margin = new Thickness(0, 0, 0, -4) };
        more.Click += (_, _) => ShowPage("gpu");
        box.Children.Add(more);
        return box;
    }

    void FillHomeAlerts()
    {
        if (_homeAlerts == null) return;
        _homeAlerts.Children.Clear();
        void Row(string text, string? button, string? page, bool warn = true, Action? act = null)
        {
            var d = new DockPanel { Margin = new Thickness(0, 3, 0, 3) };
            if (button != null && (page != null || act != null))
            {
                var b = new Button { Style = (Style)FindResource("Btn"), Content = button, Padding = new Thickness(12, 4, 12, 4) };
                b.Click += (_, _) => { if (act != null) act(); else ShowPage(page!); };
                DockPanel.SetDock(b, Dock.Right);
                d.Children.Add(b);
            }
            d.Children.Add(new TextBlock { Text = text, TextWrapping = TextWrapping.Wrap, VerticalAlignment = VerticalAlignment.Center, Foreground = warn ? (Brush)FindResource("Warn") : (Brush)FindResource("Text") });
            _homeAlerts.Children.Add(d);
        }
        int n = 0;
        if (_host.AvailableUpdate is { } upd && upd.Tag != S.SkipVersion) { Row(Tf($"في نسخة جديدة من Vitrio ({upd.Tag})"), Tr("شو الجديد"), "general"); n++; }
        foreach (var need in Drivers.Missing.Take(5)) { Row(need.Text, Tr("إصلاح"), null, act: () => OpenSite(need.Site)); n++; }
        if (Drivers.Missing.Count > 5) { Row(Tf($"و{Drivers.Missing.Count - 5} تعريفات غيرهن"), Tr("شوفهن كلهن"), "check"); n++; }
        if (!_host.PawnIoInstalled) { Row(Drivers.Laptop ? Tr("تعريف PawnIO مو مثبّت: حرارة المعالج ما بتنقرا. مجاني واختياري.") : Tr("تعريف PawnIO مو مثبّت: حرارة المعالج ومراوح البورد ما بينقروا. مجاني واختياري."), Tr("إصلاح"), null, act: GetDriver); n++; }
        if (GpuTuner.AfterburnerRunning()) { Row(Tr("MSI Afterburner شغّال وعم يتحكم بالكرت"), Tr("شوف"), "gpu"); n++; }
        if (_homeJunk > 0) { Row(Tf($"{_homeJunk} زبالة بتشتغل مع ويندوز وبرنامجها انمسح"), Tr("نظّف"), "tools"); n++; }
        if (!S.SaveAuto) { Row(Tr("النسخ التلقائي لملفات الحفظ مطفي"), Tr("شغّله"), "saves"); n++; }
        if (_host.Stress.Running) { Row(Tr("اختبار الثبات شغّال"), Tr("شوف"), "gpu", false); n++; }
        if (_homeAlertCard != null) _homeAlertCard.Visibility = n > 0 ? Visibility.Visible : Visibility.Collapsed;
        if (_homeNotice == null) return;
        _homeNotice.Content = n == 1 ? Tr("في شغلة بدها انتباهك") : Tf($"في {n} شغلات بدها انتباهك");
        _homeNotice.Visibility = n > 0 ? Visibility.Visible : Visibility.Collapsed;
    }

    void UpdateHome()
    {
        if (_homeTiles.Count < 4) return;
        var hw = _host.Hw;
        bool more = _homeTrend != _host.Trend.Count; // the lines only change every ten seconds
        _homeTrend = _host.Trend.Count;
        for (int i = 0; i < _homeTiles.Count; i++)
        {
            var t = _homeTiles[i];
            var v = t.Value();
            string text = v is { } x ? $"{x:0}" : "—", colour = v >= t.Hot ? "Danger" : v >= t.Warm ? "Warn" : "Text";
            if (t.Now.Text != text)
            {
                t.Now.Text = text;
                t.Now.SetResourceReference(TextBlock.ForegroundProperty, colour);
                t.Unit.Visibility = v == null ? Visibility.Collapsed : Visibility.Visible;
            }
            var line = _host.Trend[i];
            t.Line.Visibility = t.Top.Visibility = line.Count > 1 ? Visibility.Visible : Visibility.Collapsed;
            if (line.Count > 1) t.Top.Text = Tr("أعلى رقم بآخر 10 دقايق") + ": " + Digits + $"{Math.Max(line.Max(), v ?? 0):0}{(t.UnitText == "ms" ? " ms" : t.UnitText)}" + Digits;
            if (more) t.Line.Show(line);
        }
        if (_homeGpuLine != null)
            _homeGpuLine.Text = (S.GpuActive >= 0 ? "" : Tr("على إعداداته الأصلية") + Tr("، ")) + (hw.GpuFanPct is { } f ? Tf($"المراوح {f:0}%") + Tr("، ") : "") + (hw.GpuPower is { } w ? Digits + $"{w:0} W" + Digits : "");
    }
}
