using System.IO;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using System.Windows.Media;
using System.Windows.Media.Imaging;

namespace Vitrio;

/// <summary>The game library page: every installed game from every store, as cover cards; click to play.</summary>
public partial class ControlPanel
{
    List<LibraryGame>? _games = Sample?.Games;
    HashSet<string> _runningGames = new();
    bool _scanning;
    TextBox? _libSearch;
    GameWall? _libGrid;
    Button? _libBack;
    TextBlock? _libStatus;
    readonly Dictionary<string, ImageSource?> _libArt = new();

    void BuildLibrary(bool rescan = false)
    {
        LibraryPage.Children.Clear();
        _libArt.Clear();

        var bar = new DockPanel { Margin = new Thickness(0, 0, 0, 14) };
        var add = new Button { Style = (Style)FindResource("Btn"), Content = Tr("ضيف لعبة"), Margin = new Thickness(8, 0, 0, 0) };
        add.Click += (_, _) => AddGameByHand();
        var refresh = new Button { Style = (Style)FindResource("Btn"), Content = Tr("حدّث"), Margin = new Thickness(8, 0, 0, 0) };
        refresh.Click += (_, _) => BuildLibrary(true);
        DockPanel.SetDock(refresh, Dock.Right); DockPanel.SetDock(add, Dock.Right);
        bar.Children.Add(refresh); bar.Children.Add(add);

        var sorts = new StackPanel { Orientation = Orientation.Horizontal, Margin = new Thickness(24, 0, 0, 0) };
        foreach (var (id, name) in new[] { ("recent", Tr("آخر وحدة لعبتها")), ("hours", Tr("الأكتر لعب")), ("name", Tr("الاسم")) })
        {
            var sid = id;
            var rb = SegButton(name, "libsort", S.LibrarySort == sid, () => { S.LibrarySort = sid; S.Save(); FillLibrary(); });
            sorts.Children.Add(rb);
        }
        DockPanel.SetDock(sorts, Dock.Right);
        bar.Children.Add(sorts);
        _libSearch = new TextBox();
        System.Windows.Automation.AutomationProperties.SetName(_libSearch, Tr("دوّر على لعبة"));
        var hint = new TextBlock { Text = Tr("دوّر على لعبة"), Foreground = Ink("Dim"), IsHitTestVisible = false, VerticalAlignment = VerticalAlignment.Center, Margin = new Thickness(13, 0, 13, 0) };
        _libSearch.TextChanged += (_, _) => { hint.Visibility = _libSearch.Text == "" ? Visibility.Visible : Visibility.Collapsed; FillLibrary(); };
        bar.Children.Add(new Grid { Children = { _libSearch, hint } });
        LibraryPage.Children.Add(bar);

        _libStatus = new TextBlock { Style = (Style)FindResource("DimText"), Margin = new Thickness(0, 0, 0, 10), TextWrapping = TextWrapping.Wrap };
        LibraryPage.Children.Add(_libStatus);
        _libGrid = new GameWall { Margin = new Thickness(0, 0, 0, 32) };
        LibraryPage.Children.Add(_libGrid);
        _libBack = new Button { Style = (Style)FindResource("Btn"), Margin = new Thickness(0, 0, 0, 32), HorizontalAlignment = HorizontalAlignment.Left, Visibility = Visibility.Collapsed };
        _libBack.Click += (_, _) => { S.LibraryHidden.Clear(); S.Save(); BuildLibrary(true); };
        LibraryPage.Children.Add(_libBack);

        if (_games != null && !rescan) { FillLibrary(); return; }
        _libStatus.Text = Tr("عم دوّر على الألعاب…");
        ScanGames();
    }

    DateTime _scannedAt;
    bool _scanAgain;

    /// <summary>Looks for the games again, and shows them on whichever page is open.</summary>
    /// <summary>For the tests: the made-up games instead of the real ones.</summary>
    internal void ShowSample() { _games = Sample!.Value.Games; _runningGames = new(); FillHomeGame(); }

    void ScanGames()
    {
        if (Sample != null) return;
        if (_scanning) { _scanAgain = true; return; }
        _scanning = true;
        _scanAgain = false;
        var play = _host.Play;
        Task.Run(() =>
        {
            var g = GameLibrary.Scan(S, play);
            var on = GameLibrary.Running(g);
            return (g, on);
        }).ContinueWith(t => Dispatcher.Invoke(() =>
        {
            _scanning = false;
            _scannedAt = DateTime.UtcNow;
            if (t.IsCompletedSuccessfully) { _games = t.Result.g; _runningGames = t.Result.on; }
            else _games ??= new();
            FillLibrary();
            FillHomeGame();
            if (_scanAgain) ScanGames();
        }));
    }

    void FillLibrary()
    {
        if (_libGrid == null || _games == null || _libStatus == null) return;
        _libGrid.Children.Clear();
        string q = _libSearch?.Text.Trim() ?? "";
        IEnumerable<LibraryGame> list = _games.Where(g => q == "" || g.Name.Contains(q, StringComparison.OrdinalIgnoreCase));
        list = S.LibrarySort switch
        {
            "name" => list.OrderBy(g => g.Name, StringComparer.CurrentCultureIgnoreCase),
            "hours" => list.OrderByDescending(g => g.Minutes).ThenByDescending(g => g.LastPlayed),
            _ => list.OrderByDescending(g => g.LastPlayed ?? DateTime.MinValue).ThenBy(g => g.Name),
        };
        var shown = list.ToList();
        var stores = _games.GroupBy(g => g.Source).OrderByDescending(gr => gr.Count()).Select(gr => Tf($"{gr.Count()} من {Tr(gr.Key)}"));
        _libStatus.Text = _games.Count == 0
            ? Tr("ما لقيت ألعاب. ضيف وحدة بإيدك من «ضيف لعبة».")
            : shown.Count == 0 ? Tr("ما في لعبة بهالاسم.")
            : string.Join(Tr("، "), stores) + Tr(". كبسة بتشغّل اللعبة، وكليك يمين لباقي الخيارات.");
        _libStatus.ToolTip = _games.Count == 0 ? null : Tr("اللانشر بيفتح لحاله وقت اللعبة بتحتاجه، فما في داعي يشتغل مع ويندوز.");
        for (int i = 0; i < shown.Count; i++) _libGrid.Children.Add(GameTile(shown[i], i == 0));
        _libBack!.Content = Tf($"رجّع المخفيات ({S.LibraryHidden.Count})");
        _libBack.Visibility = S.LibraryHidden.Count > 0 ? Visibility.Visible : Visibility.Collapsed;
    }

    /// <summary>A game as its picture, with its name on it. White on black in both looks: it's written on the picture.</summary>
    FrameworkElement GameTile(LibraryGame g, bool big)
    {
        var art = new Grid();
        string? file = new[] { g.Hero, g.Cover }.FirstOrDefault(f => f != null && File.Exists(f));
        if (file != null)
        {
            var img = new Image { Stretch = Stretch.UniformToFill, HorizontalAlignment = HorizontalAlignment.Center, VerticalAlignment = file == g.Cover ? VerticalAlignment.Top : VerticalAlignment.Center, FlowDirection = FlowDirection.LeftToRight };
            RenderOptions.SetBitmapScalingMode(img, BitmapScalingMode.HighQuality);
            ShowArt(img, file, file == g.Cover ? 0 : big ? 620 : 320);
            art.Background = Ink("Card");
            art.Children.Add(img);
        }
        else
        {
            art.Background = new SolidColorBrush(Color.FromRgb(0x24, 0x28, 0x31));
            if (LoadIcon(g.Icon ?? g.Exe) is { } icon) art.Children.Add(new Image { Source = icon, Width = 56, Height = 56, HorizontalAlignment = HorizontalAlignment.Center, VerticalAlignment = VerticalAlignment.Center, Margin = new Thickness(0, 0, 0, 40), FlowDirection = FlowDirection.LeftToRight });
        }
        var shade = new LinearGradientBrush { StartPoint = new Point(0, 1), EndPoint = new Point(0, 0) };
        foreach (var (at, a) in new[] { (0.0, 0xE6), (.28, 0xA6), (.62, 0x00) }) shade.GradientStops.Add(new(Color.FromArgb((byte)a, 0x0C, 0x0E, 0x13), at));
        shade.Freeze();
        var lit = new Border { Background = shade };
        art.Children.Add(lit);
        var glow = new Border { Background = Brushes.White, Opacity = 0 };
        art.Children.Add(glow);

        // In its own direction, so that a long name loses its end and not its beginning.
        var way = UiExt.DirectionOf(g.Name);
        var words = new StackPanel { VerticalAlignment = VerticalAlignment.Bottom, Margin = new Thickness(16, 16, 16, 14) };
        words.Children.Add(new TextBlock { Text = g.Name, Foreground = Brushes.White, FontSize = big ? 24 : 17, FontWeight = FontWeights.Medium, FlowDirection = way, HorizontalAlignment = HorizontalAlignment.Left, TextTrimming = TextTrimming.CharacterEllipsis });
        string meta = Tr(g.Source);
        if (g.Minutes >= 1) meta += Tr("، ") + (g.Minutes >= 60 ? Tf($"{g.Minutes / 60:0.#} ساعة") : Tf($"{g.Minutes:0} دقيقة"));
        else if (g.LastPlayed != null) meta += Tr("، ") + Ago(g.LastPlayed.Value);
        words.Children.Add(new TextBlock { Text = meta, Foreground = Brushes.White, Opacity = .85, FontSize = 13, TextTrimming = TextTrimming.CharacterEllipsis, HorizontalAlignment = HorizontalAlignment.Left });
        art.Children.Add(words);
        bool running = _runningGames.Contains(g.Key);
        if (running || g.Missing)
            art.Children.Add(new Border
            {
                Background = OverlayWindow.B(running ? "#1B7A4B" : "#CC0C0E13"), CornerRadius = new CornerRadius(4), Padding = new Thickness(8, 2, 8, 2),
                HorizontalAlignment = HorizontalAlignment.Left, VerticalAlignment = VerticalAlignment.Top, Margin = new Thickness(12),
                Child = new TextBlock { Text = running ? Tr("شغّالة") : Tr("القرص مو موصول"), FontSize = 13, Foreground = Brushes.White },
            });
        art.SizeChanged += (_, e) => { var r = new RectangleGeometry(new Rect(e.NewSize), 8, 8); r.Freeze(); art.Clip = r; };

        var tile = new Button { Style = (Style)FindResource("Bare"), Content = art, Opacity = g.Missing ? 0.6 : 1, ToolTip = g.Dir };
        System.Windows.Automation.AutomationProperties.SetName(tile, g.Name);
        tile.MouseEnter += (_, _) => glow.Opacity = .1;
        tile.MouseLeave += (_, _) => glow.Opacity = 0;
        tile.Click += (_, _) => PlayGame(g);

        var menu = NewMenu();
        void Item(string text, Action a) { var mi = new MenuItem { Header = text }; mi.Click += (_, _) => a(); menu.Items.Add(mi); }
        Item(Tr("شغّل"), () => PlayGame(g));
        Item(Tr("افتح المجلد"), () => GameLibrary.OpenFolder(g));
        PictureItems(menu, g);
        if (g.Source == "يدوي") Item(Tr("شيلها من المكتبة"), () => { S.LibraryExtra.Remove(g.Id); S.Save(); BuildLibrary(true); });
        else Item(Tr("خبّيها من المكتبة"), () => { S.LibraryHidden.Add(g.Key); S.Save(); BuildLibrary(true); });
        tile.ContextMenu = menu;
        return tile;
    }

    readonly System.Threading.SemaphoreSlim _artTurn = new(2);

    /// <summary>Puts a picture there as soon as it's read, so a large library opens at once. <paramref name="high"/>: how many points of it are needed, 0 = by its width.</summary>
    async void ShowArt(Image to, string file, int high)
    {
        string key = high + "|" + file;
        if (_libArt.TryGetValue(key, out var have)) { to.Source = have; return; }
        await _artTurn.WaitAsync();
        ImageSource? img = null;
        try { img = await Task.Run(() => ReadArt(file, high == 0 ? 600 : 0, high)); }
        finally { _artTurn.Release(); }
        if (img == null) return; // Steam may still be fetching it: another try next time
        _libArt[key] = img;
        to.Source = img;
    }

    static ImageSource? ReadArt(string file, int width, int high)
    {
        try
        {
            var b = new BitmapImage();
            b.BeginInit();
            b.UriSource = new Uri(file);
            if (width > 0) b.DecodePixelWidth = width;
            if (high > 0) b.DecodePixelHeight = high;
            b.CacheOption = BitmapCacheOption.OnLoad; // don't keep Steam's file open
            b.EndInit();
            b.Freeze();
            return b;
        }
        catch { return null; }
    }

    /// <summary>Another picture for a game, and back to the store's.</summary>
    /// <summary>This game stays on the home page, whatever is played or installed later. Pressed again: not any more.</summary>
    internal void KeepHome(LibraryGame g)
    {
        S.HomeGame = S.HomeGame == g.Key ? null : g.Key;
        S.Save();
        FillHomeGame();
    }

    void PictureItems(ContextMenu menu, LibraryGame g)
    {
        var keep = new MenuItem { Header = Tr("ثبّتها بالرئيسية"), IsChecked = S.HomeGame == g.Key };
        keep.Click += (_, _) => { KeepHome(g); keep.IsChecked = S.HomeGame == g.Key; };
        menu.Items.Add(keep);
        var pick = new MenuItem { Header = Tr("غيّر صورتها…") };
        pick.Click += (_, _) => PickPicture(g);
        menu.Items.Add(pick);
        if (!S.GamePictures.ContainsKey(g.Key)) return;
        var back = new MenuItem { Header = Tr("رجّع صورتها الأصلية") };
        back.Click += (_, _) => { S.GamePictures.Remove(g.Key); S.Save(); ScanGames(); };
        menu.Items.Add(back);
    }

    void PickPicture(LibraryGame g)
    {
        var dlg = new Microsoft.Win32.OpenFileDialog { Filter = Tr("صورة") + "|*.jpg;*.jpeg;*.png;*.bmp;*.webp", Title = Tf($"اختار صورة لـ «{g.Name}»") };
        if (dlg.ShowDialog(this) != true) return;
        S.GamePictures[g.Key] = dlg.FileName;
        S.Save();
        ScanGames();
    }

    void PlayGame(LibraryGame g)
    {
        if (g.Missing) { if (_libStatus != null) _libStatus.Text = Tf($"«{g.Name}» على قرص مو موصول هلق."); return; }
        try
        {
            GameLibrary.Launch(g);
            if (_libStatus != null) _libStatus.Text = Tf($"عم تفتح «{g.Name}»…") + (g.Source is "Steam" or "Epic" or "Ubisoft" ? Tf($" (إذا {g.Source} مسكّر رح يفتح أول)") : "");
        }
        catch (Exception ex) { if (_libStatus != null) _libStatus.Text = Tr("ما زبط التشغيل: ") + ex.Message; }
    }

    void AddGameByHand()
    {
        var dlg = new Microsoft.Win32.OpenFileDialog { Filter = Tr("لعبة (*.exe)|*.exe"), Title = Tr("اختار ملف تشغيل اللعبة") };
        if (dlg.ShowDialog(this) != true) return;
        if (!S.LibraryExtra.Contains(dlg.FileName, StringComparer.OrdinalIgnoreCase)) S.LibraryExtra.Add(dlg.FileName);
        S.Save();
        BuildLibrary(true);
    }

    static string Ago(DateTime t)
    {
        var d = DateTime.Now - t;
        return d.TotalDays >= 365 ? Tf($"من {(int)(d.TotalDays / 365)} سنة") : d.TotalDays >= 30 ? Tf($"من {(int)(d.TotalDays / 30)} شهر")
             : d.TotalDays >= 1 ? Tf($"من {(int)d.TotalDays} يوم") : d.TotalHours >= 1 ? Tf($"من {(int)d.TotalHours} ساعة") : Tr("هلق");
    }

    ImageSource? LoadIcon(string? exe)
    {
        if (exe == null || !File.Exists(exe)) return null;
        if (_libArt.TryGetValue("icon:" + exe, out var cached)) return cached;
        ImageSource? img = null;
        try
        {
            if (exe.EndsWith(".ico", StringComparison.OrdinalIgnoreCase)) img = ReadArt(exe, 64, 0);
            else
            {
                using var ico = System.Drawing.Icon.ExtractAssociatedIcon(exe);
                if (ico != null)
                {
                    var src = System.Windows.Interop.Imaging.CreateBitmapSourceFromHIcon(ico.Handle, Int32Rect.Empty, BitmapSizeOptions.FromEmptyOptions());
                    src.Freeze();
                    img = src;
                }
            }
        }
        catch { }
        return _libArt["icon:" + exe] = img;
    }
}
