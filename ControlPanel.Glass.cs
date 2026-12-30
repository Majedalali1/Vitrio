using System.IO;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using System.Windows.Media;

namespace Vitrio;

/// <summary>The panel in liquid glass: what's behind it, which colours become see-through, and the settings for it.</summary>
public partial class ControlPanel
{
    bool _glass;
    GlassPicture? _pic;
    GlassBehind? _behind;
    double _backBy;
    static (string Key, WeakReference<GlassPicture> Pic)? _last; // the panel is often opened again soon

    /// <summary>For --glasstest. An empty picture: as if there were none.</summary>
    public static string? TestPicture;
    public int GlassPieces => BarGlass.Count + PageGlass.Count;
    internal int GlassMissing => _glass ? BarGlass.Missing + PageGlass.Missing : 0;
    internal GlassBehind? Behind => _behind;
    internal GlassPicture? GlassNow => _pic;
    public string? GlassFrom { get; private set; }

    void InitGlass()
    {
        _glass = S.Glass && Glass.Can;
        Paint();
        if (!_glass) return;
        var r = Resources;
        r["RoundCard"] = new CornerRadius(CardRound); r["RoundBtn"] = r["RoundGroup"] = r["RoundPlay"] = new CornerRadius(14); r["RoundMenu"] = new CornerRadius(MenuRound);
        r["CardPad"] = new Thickness(24, 22, 24, 22); r["CardGap"] = new Thickness(0, 0, 0, 16);
        TopBar.Margin = new(24, 16, 24, 0);
        TopBar.Height = 52;
        TopBar.Padding = new(14, 0, 8, 0);
        Glass.SetKind(TopBar, "nav");
        PageScroll.Margin = new(0, 76, 0, 0);
        System.Windows.Shell.WindowChrome.GetWindowChrome(this).CaptionHeight = 68;

        LocationChanged += (_, _) => { if (_art == null) GlassMoved(); }; // the game's picture moves with the window
        SizeChanged += (_, _) => GlassMoved();
        PageScroll.ScrollChanged += (_, _) => PageGlass.Moved();
        MouseMove += (_, e) => GlassLight(e);
        MouseLeave += (_, _) => { BarGlass.Light(null); PageGlass.Light(null); };
        Activated += (_, _) => _behind?.Wake();
        Closed += (_, _) => { _behind?.Dispose(); _behind = null; };
        SearchPopup.Opened += (_, _) => Frost(SearchGlass);
        ColorPopup.Opened += (_, _) => Frost(ColorGlass);
    }

    // ---------- menus and what else opens over the panel ----------

    const double MenuRound = 21;

    void Frost(GlassLayer over) { if (_glass && _pic != null) over.Use(_pic, Looks(), GlassDim, App.IsDark ? 5 : 4.8); }

    /// <summary>A menu that looks like the rest of the panel: a piece of its glass, or a plain card when it isn't glass.</summary>
    ContextMenu NewMenu()
    {
        var menu = new ContextMenu { FlowDirection = Dir };
        // It opens in a window of its own and doesn't find the panel's colours by itself.
        foreach (var (k, b) in _live) menu.Resources[k] = b.Brush;
        if (!_glass) return menu;
        foreach (var k in new[] { "RoundBtn", "RoundMenu" }) menu.Resources[k] = Resources[k];
        menu.Loaded += (_, _) => { if (menu.Template.FindName("Pane", menu) is GlassLayer pane) Frost(pane); };
        return menu;
    }

    const double CardRound = 22;
    internal static Color GlassDim => App.Mix(App.Shade("Dim"), App.Shade("Text"), App.IsDark ? .4 : .3);

    void GlassLight(MouseEventArgs e)
    {
        bool side = TopBar.IsMouseOver;
        BarGlass.Light(side ? e.GetPosition(BarGlass) : null);
        PageGlass.Light(!side && PageScroll.IsMouseOver ? e.GetPosition(PageGlass) : null);
    }

    /// <summary>At every move, not once for every picture: put off to the next one, two of three pictures never reached the screen.</summary>
    void GlassMoved()
    {
        if (_pic == null) return;
        if (IsLoaded) TintBack();
        BackGlass.InvalidateVisual();
        BarGlass.Moved();
        PageGlass.Moved();
    }

    /// <summary>Where the picture behind the glass lies, on the screen: on all of it, or (the game's) filling this window.</summary>
    Rect GlassPlace()
    {
        double k = PresentationSource.FromVisual(this)?.CompositionTarget?.TransformToDevice.M11 ?? 1;
        if (_art != null && Art.ActualWidth > 0 && PresentationSource.FromVisual(Art) != null)
        {
            var at = Art.PointToScreen(new Point(0, 0));
            var c = _art.Cover(new Size(Art.ActualWidth, Art.ActualHeight));
            return new(at.X + c.X * k, at.Y + c.Y * k, c.Width * k, c.Height * k);
        }
        var m = Native.MonitorRect(Native.MonitorFromWindow(new System.Windows.Interop.WindowInteropHelper(this).Handle, Native.MONITOR_DEFAULTTONEAREST));
        return new(m.Left, m.Top, Math.Max(1, m.Width), Math.Max(1, m.Height));
    }

    /// <summary>The slider: up to its usual place the tint goes away, beyond it the pane gets sharper too.</summary>
    const double Usual = .6;
    double PaneSharp => GlassPicture.Sharp + Math.Max(0, S.GlassClear - Usual) * .8;

    async Task LoadGlass()
    {
        if (!_glass) return;
        try
        {
            bool dark = App.IsDark;
            double sharp = PaneSharp;
            var art = _art;
            GlassPicture? pic;
            if (art != null)
            {
                GlassFrom = art.File;
                double shape = art.Picture.PixelWidth / (double)art.Picture.PixelHeight;
                pic = await Task.Run(() => GlassPicture.From(art.Picture, shape, dark, sharp));
            }
            else
            {
                var m = GlassPlace();
                double aspect = m.Width / m.Height;
                string? file = TestPicture ?? await _host.Walls.Still() ?? GlassPicture.WindowsWallpaper();
                if (file == "") file = null;
                GlassFrom = file;
                string key = (file == null ? $"{App.Hex("Bg")}{App.Hex("Accent")}" : $"{file}|{File.GetLastWriteTimeUtc(file).Ticks}") + $"|{dark}|{aspect:0.000}|{sharp:0.00}";
                if (_last is not { } l || l.Key != key || !l.Pic.TryGetTarget(out pic))
                {
                    pic = file == null ? null : await Task.Run(() => GlassPicture.FromFile(file, aspect, dark, sharp));
                    pic ??= GlassPicture.Painted(App.Shade("Bg"), App.Shade("Accent"), App.Shade("Accent2"), aspect, dark, sharp);
                    _last = (key, new(pic));
                }
            }
            if (art != _art || dark != App.IsDark) return; // changed meanwhile: that brings its own
            pic.Place = GlassPlace;
            if (!IsLoaded) return;
            _pic = pic;
            UseGlass();
            SeeBehind();
        }
        catch (Exception ex) { App.Note(ex); }
    }

    /// <summary>The windows behind the panel colour the glass too, unless that's switched off.</summary>
    void SeeBehind()
    {
        if (_pic is not { } p) return;
        if (_art == null && S.GlassWindows && GlassBehind.Can)
        {
            _behind ??= new(new System.Windows.Interop.WindowInteropHelper(this).Handle, Dispatcher, l =>
            {
                if (_pic != l.Of || !IsLoaded) return;
                l.Of.Show(l);
                TintBack();
                BarGlass.Relight();
                PageGlass.Relight();
            }) { Game = _host.GameRunning };
            _behind.Use(p);
            return;
        }
        _behind?.Dispose();
        _behind = null;
        Array.Clear(p.Over);
        var none = p.NewLayer();
        p.Fill(none);
        p.Show(none);
        UseGlass();
    }

    double Less => Math.Max(0, Usual - S.GlassClear) * 1.1; // how much more tint than usual the user wants

    void TintBack()
    {
        var (low, high) = _pic!.Range(new Rect(0, 0, 1, 1));
        // The page's name and its tabs have no pane under them: there it has to be right in every place.
        if (!AtHome && IsLoaded && Art.ActualWidth > 0)
        {
            var place = GlassPlace();
            double k = PresentationSource.FromVisual(this)?.CompositionTarget?.TransformToDevice.M11 ?? 1;
            foreach (var e in SubTabs.Children.Cast<FrameworkElement>().Prepend(PageSub).Prepend(PageTitle))
            {
                if (!e.IsVisible || e.ActualWidth < 1) continue;
                var at = PartOf(new Rect(e.TransformToVisual(Art).TransformBounds(new Rect(e.RenderSize)).TopLeft + new Vector(0, PageScroll.VerticalOffset), e.RenderSize));
                if (at.Bottom <= 0 || at.Y >= 1) continue;
                var (l, h) = _pic.Worst(at, new Size(100 * k / place.Width, 36 * k / place.Height));
                (low, high) = (Math.Min(low, l), Math.Max(high, h));
            }
        }
        double by = Glass.TintFor(App.Shade("Bg"), GlassDim, App.IsDark ? high : low, Less, 4.6);
        if (Math.Abs(by - _backBy) < .004) return;
        _backBy = by;
        BackGlass.Use(_pic, App.Shade("Bg"), by);
    }

    /// <summary>Clear glass: hardly any tint, an edge that bends what's behind it, and light only where the mouse is.</summary>
    Dictionary<string, GlassLook> Looks()
    {
        bool dark = App.IsDark;
        double less = Less;
        Color bg = App.Shade("Bg"), card = App.Shade("Card"), side = App.Shade("Side");
        return new()
        {
            ["card"] = dark ? new(CardRound, 22, 46, bg, .02 + less, .90, .62, .05, .34, 1.2, 3.4) : new(CardRound, 20, 40, card, .10 + less, .84, .90, .10, .20, 1.2, .9),
            ["nav"] = dark ? new(26, 26, 54, bg, .04 + less, .88, .62, .05, .40, 1.2, 3.4) : new(26, 26, 50, side, .12 + less, .80, .90, .12, .28, 1.2, .9),
            // It lies on top of the others: a deeper shadow, a brighter edge.
            ["menu"] = dark ? new(MenuRound, 18, 40, bg, .16 + less, .86, .85, .07, .62, 1.2, 3.4) : new(MenuRound, 18, 36, card, .22 + less, .80, 1, .10, .34, 1.2, .9),
        };
    }

    void UseGlass()
    {
        if (_pic is not { } p) return;
        var looks = Looks();
        double need = App.IsDark ? 5 : 4.8;
        _backBy = -1;
        TintBack();
        BarGlass.Use(p, looks, GlassDim, need);
        PageGlass.Use(p, looks, GlassDim, need);
        PaintBack();
    }

    void BuildGlass()
    {
        GlassBody.Children.Clear();
        CheckBox Row(string name, string what, bool on, Action<bool> set)
        {
            var words = new StackPanel();
            words.Children.Add(new TextBlock { Text = name });
            words.Children.Add(Dim(what));
            var box = new CheckBox { Style = (Style)FindResource("Switch"), IsChecked = on, Content = words };
            box.Click += (_, _) => { set(box.IsChecked == true); S.Save(); };
            GlassBody.Children.Add(box);
            return box;
        }
        Row(Tr("صورة اللعبة بالخلفية"), Tr("صورة آخر لعبة لعبتها، ورا اسم الصفحة وبكل الرئيسية."), S.GameBack, on =>
        {
            S.GameBack = on;
            _artFile = null;
            FillHomeGame();
            if (!on) SetArt(null);
        });
        Row(Tr("بدّل صورة اللعبة كل دقيقة"), Tr("بالرئيسية بس، ولألعاب Steam: صور اللعبة نفسها من المتجر، بدقة عالية. بتوقف لما تفتح لعبة."), S.GameBackTurn, on => S.GameBackTurn = on);
        Row(Tr("ليكويد غلاس"), Glass.Can ? Tr("القوائم والأقسام قطع زجاج شفاف، وبتاخد لون الثيم. بتشتغل بس وهالنافذة مفتوحة.") : Tr("كرت الشاشة هون ما بيرسم الزجاج، فالشكل العادي شغّال."), S.Glass, on => { S.Glass = on; S.Save(); _host.ReopenPanel(); }).IsEnabled = Glass.Can;
        if (!_glass) return;
        var row = new DockPanel { Margin = new Thickness(0, 12, 0, 0), MaxWidth = 420, HorizontalAlignment = HorizontalAlignment.Left };
        var name = new TextBlock { Text = Tr("صفاء الزجاج"), VerticalAlignment = VerticalAlignment.Center, Margin = new Thickness(0, 0, 16, 0) };
        DockPanel.SetDock(name, Dock.Left);
        row.Children.Add(name);
        var clear = new Slider { Minimum = 0, Maximum = 1, Value = S.GlassClear, Width = 240 };
        clear.ValueChanged += (_, e) => { S.GlassClear = e.NewValue; UseGlass(); };
        clear.PreviewMouseUp += (_, _) => { S.Save(); _ = LoadGlass(); };
        clear.LostKeyboardFocus += (_, _) => { S.Save(); _ = LoadGlass(); };
        row.Children.Add(clear);
        GlassBody.Children.Add(row);
        GlassBody.Children.Add(Dim(Tr("إذا الصورة فاتحة، البرنامج بيغمّق الزجاج لحاله لتضل الكتابة واضحة.")).WithMargin(0, 4, 0, 12));
        if (!GlassBehind.Can) return;
        Row(Tr("ياخد لون النوافذ يلي وراه"), Tr("لما صورة اللعبة مطفية. ألوانها بس، والكتابة يلي فيها ما بتنقرا، وما بينحفظ ولا بينبعت منها شي. وإذا في لعبة شغّالة بيشوف مرة وحدة وبيوقف، كرمال الأداء."), S.GlassWindows, on => { S.GlassWindows = on; SeeBehind(); });
    }
}
