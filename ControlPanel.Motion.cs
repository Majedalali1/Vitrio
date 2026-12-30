using System.Runtime.InteropServices;
using System.Windows;
using System.Windows.Input;
using System.Windows.Interop;
using System.Windows.Media;
using System.Windows.Media.Animation;
using System.Windows.Media.Imaging;
using System.Windows.Threading;

namespace Vitrio;

/// <summary>What moves in the panel: a page comes in, day turns into night, and the home page goes on to the game's next picture.</summary>
public partial class ControlPanel
{
    /// <summary>For tests that look at colours and places: everything is at its end at once.</summary>
    internal static bool Still;

    /// <summary>Windows has a switch for people who don't want things to move.</summary>
    bool Moves => !Still && IsLoaded && IsVisible && WindowState != WindowState.Minimized && SystemParameters.ClientAreaAnimation;

    static readonly IEasingFunction Out = new CubicEase { EasingMode = EasingMode.EaseOut };

    // ---------- from page to page ----------

    int _pageAt = -1;

    /// <summary>The page comes in from the side its name lies on, seen from the one before.</summary>
    void PageIn()
    {
        var all = _sections.SelectMany(s => s.Subs.Select(x => (s.Id, x.Page))).ToList();
        int before = _pageAt, now = _pageAt = all.FindIndex(x => x.Page == CurrentPage);
        if (before < 0 || before == now) return;
        Art.Fades = Moves;
        if (!Moves) return;
        void Fade(UIElement e, int ms) => e.BeginAnimation(OpacityProperty, new DoubleAnimation(0, 1, TimeSpan.FromMilliseconds(ms)) { EasingFunction = Out, FillBehavior = FillBehavior.Stop });
        Fade(PageBody, 260);
        Fade(HeadWords, 260);
        if (all[before].Id != all[now].Id) Fade(SubTabs, 260);
        if (_glass) { Fade(PageGlass, 260); return; } // the glass lies where the page does, so that one stays in its place
        if (PageBody.RenderTransform is not TranslateTransform { IsFrozen: false } t) PageBody.RenderTransform = t = new TranslateTransform();
        var slide = new DoubleAnimation(now > before ? 36 : -36, 0, TimeSpan.FromMilliseconds(320)) { EasingFunction = Out, FillBehavior = FillBehavior.Stop };
        slide.Completed += (_, _) => { if (IsLoaded && AtHome) KeepReadable(); }; // measured where it now stands
        t.BeginAnimation(TranslateTransform.XProperty, slide);
    }

    // ---------- day and night ----------

    Wipe? _wipe;

    /// <summary>Before the colours change: how the window looks now is laid over it.</summary>
    public void BeforeThemeTurns()
    {
        EndWipe();
        if (!Moves || Picture() is not { } was) return;
        var (pic, x, y, k) = was;
        _wipe = new Wipe(pic, new Rect(-x / k, -y / k, pic.PixelWidth / k, pic.PixelHeight / k));
        Root.Children.Add(_wipe);
        Root.UpdateLayout();
        var at = Mouse.GetPosition(_wipe);
        if (!new Rect(_wipe.RenderSize).Contains(at)) at = ThemeButton.TranslatePoint(new Point(ThemeButton.ActualWidth / 2, ThemeButton.ActualHeight / 2), _wipe);
        _wipe.From = at;
    }

    /// <summary>The new colours are under it: it opens as a circle, from where the mouse is.</summary>
    async void OpenWipe(Task ready)
    {
        if (_wipe is not { } w) return;
        await Task.WhenAny(ready, Task.Delay(800));
        await Dispatcher.InvokeAsync(() => { }, DispatcherPriority.ContextIdle);
        if (_wipe != w) return;
        var grow = new DoubleAnimation(0, w.Farthest, TimeSpan.FromMilliseconds(620)) { EasingFunction = new SineEase { EasingMode = EasingMode.EaseInOut } };
        grow.Completed += (_, _) => { if (_wipe == w) EndWipe(); };
        w.BeginAnimation(Wipe.RadiusProperty, grow);
    }

    void EndWipe()
    {
        if (_wipe == null) return;
        Root.Children.Remove(_wipe);
        _wipe = null;
    }
    internal int RootParts { get; private set; } // without anything laid over them
    internal BitmapSource? TestPictureNow() => Picture()?.Pic;
    internal double? WipeNow => _wipe?.Radius;

    sealed class Wipe : FrameworkElement
    {
        public static readonly DependencyProperty RadiusProperty = DependencyProperty.Register(nameof(Radius), typeof(double), typeof(Wipe), new FrameworkPropertyMetadata(0.0, FrameworkPropertyMetadataOptions.AffectsRender));
        public double Radius => (double)GetValue(RadiusProperty);
        public Point From;
        readonly ImageBrush _was;

        public Wipe(BitmapSource was, Rect place)
        {
            (IsHitTestVisible, ClipToBounds, FlowDirection) = (false, true, FlowDirection.LeftToRight);
            _was = new ImageBrush(was) { ViewportUnits = BrushMappingMode.Absolute, Viewport = place, Stretch = Stretch.Fill };
            RenderOptions.SetBitmapScalingMode(this, BitmapScalingMode.NearestNeighbor); // dot for dot
        }

        public double Farthest => new[] { new Point(0, 0), new(ActualWidth, 0), new(0, ActualHeight), new(ActualWidth, ActualHeight) }.Max(p => (p - From).Length) + 2;

        protected override void OnRender(DrawingContext dc)
        {
            var all = new RectangleGeometry(new Rect(RenderSize));
            dc.DrawGeometry(_was, null, Radius < .5 ? all : new CombinedGeometry(GeometryCombineMode.Exclude, all, new EllipseGeometry(From, Radius, Radius)));
        }
    }

    [DllImport("user32.dll")] static extern bool PrintWindow(nint h, nint dc, uint flags);
    [DllImport("user32.dll")] static extern bool GetClientRect(nint h, out Native.RECT r);
    [DllImport("user32.dll")] static extern nint GetWindowLongPtrW(nint h, int what);
    [DllImport("user32.dll")] static extern bool ClientToScreen(nint h, ref POINT p);
    [DllImport("user32.dll")] static extern nint GetDC(nint h);
    [DllImport("user32.dll")] static extern int ReleaseDC(nint h, nint dc);
    [DllImport("gdi32.dll")] static extern nint CreateCompatibleDC(nint dc);
    [DllImport("gdi32.dll")] static extern nint CreateCompatibleBitmap(nint dc, int w, int h);
    [DllImport("gdi32.dll")] static extern nint SelectObject(nint dc, nint o);
    [DllImport("gdi32.dll")] static extern bool DeleteObject(nint o);
    [DllImport("gdi32.dll")] static extern bool DeleteDC(nint dc);
    struct POINT { public int X, Y; }

    /// <summary>This window as it's on the screen (its glass too, which WPF can't draw into a picture), and where the panel begins in it.</summary>
    (BitmapSource Pic, double X, double Y, double K)? Picture()
    {
        var h = new WindowInteropHelper(this).Handle;
        if (h == 0 || !GetClientRect(h, out var r) || r.Right < 1 || r.Bottom < 1) return null;
        nint screen = GetDC(0), dc = CreateCompatibleDC(screen), bmp = CreateCompatibleBitmap(screen, r.Right, r.Bottom), old = SelectObject(dc, bmp);
        try
        {
            if (!PrintWindow(h, dc, 3)) return null; // 3: only its inside, as Windows has it already
            SelectObject(dc, old);
            BitmapSource pic = new FormatConvertedBitmap(Imaging.CreateBitmapSourceFromHBitmap(bmp, 0, Int32Rect.Empty, BitmapSizeOptions.FromEmptyOptions()), PixelFormats.Bgr32, null, 0);
            // In Arabic Windows itself mirrors the window: its picture comes out the wrong way round, and its first corner is the right one.
            if ((GetWindowLongPtrW(h, -20) & 0x400000) != 0) pic = new TransformedBitmap(pic, new ScaleTransform(-1, 1));
            pic = new CachedBitmap(pic, BitmapCreateOptions.None, BitmapCacheOption.OnLoad);
            pic.Freeze();
            POINT zero = new(), far = new() { X = r.Right };
            ClientToScreen(h, ref zero);
            ClientToScreen(h, ref far);
            zero.X = Math.Min(zero.X, far.X);
            var a = Root.PointToScreen(new Point(0, 0));
            var b = Root.PointToScreen(new Point(Root.ActualWidth, 0)); // mirrored in Arabic: the left edge is one of the two
            return (pic, Math.Min(a.X, b.X) - zero.X, a.Y - zero.Y, VisualTreeHelper.GetDpi(this).DpiScaleX);
        }
        catch (Exception e) when (e is COMException or OutOfMemoryException or InvalidOperationException or ArgumentException) { return null; }
        finally { SelectObject(dc, old); DeleteObject(bmp); DeleteDC(dc); ReleaseDC(0, screen); }
    }

    // ---------- the game's next picture ----------

    internal static TimeSpan TurnEvery = TimeSpan.FromMinutes(1);
    DispatcherTimer? _turn;
    List<string> _homePics = new();
    string? _homePicsOf;
    int _picAt;

    void InitTurn()
    {
        RootParts = Root.Children.Count;
        _turn = new DispatcherTimer(DispatcherPriority.Background) { Interval = TurnEvery };
        _turn.Tick += (_, _) => TurnArt();
        _turn.Start();
        Closed += (_, _) => _turn.Stop();
    }

    /// <summary>The picture for the home page's game: the one that was on, if it's still that game.</summary>
    string? HomePicture(LibraryGame? g)
    {
        if (g == null) { (_homePics, _homePicsOf) = (new(), null); return null; }
        string? now = _homePicsOf == g.Key && _picAt < _homePics.Count ? _homePics[_picAt] : null;
        bool first = _picAt == 0;
        _homePics = GamePictures.Of(g, S.GamePictures.ContainsKey(g.Key));
        _homePicsOf = g.Key;
        _picAt = now == null || first ? 0 : Math.Max(0, _homePics.IndexOf(now)); // the first may have come in a better size
        if (S.GameBack && Sample == null && !S.GamePictures.ContainsKey(g.Key)) _ = FetchPictures(g);
        return _homePics.Count > 0 ? _homePics[_picAt] : null;
    }

    async Task FetchPictures(LibraryGame g)
    {
        bool more = await Task.Run(() => GamePictures.Fetch(g, () => _host.GameRunning));
        if (more && IsLoaded && _homePicsOf == g.Key) UseArt(HomePicture(g));
    }

    async void TurnArt() => await TurnNow();
    internal async Task TestTurn(int? at = null) { if (at is { } i) _picAt = i - 1 + (i == 0 ? _homePics.Count : 0); await TurnNow(); }

    async Task TurnNow()
    {
        if (!S.GameBack || !S.GameBackTurn || !AtHome || !IsVisible || WindowState == WindowState.Minimized || _host.GameRunning || _artLoading || _homePics.Count < 2) return;
        var list = _homePics;
        int next = (_picAt + 1) % list.Count;
        var art = await Task.Run(() => GameArt.Load(list[next]));
        if (!IsLoaded || !AtHome || _artLoading || _homePics != list) return;
        _picAt = next;
        if (art == null) return; // the one after it, in a minute
        _artFile = list[next];
        Art.Fades = Moves;
        SetArt(art);
    }
    internal string HomeName => _heroName?.Text ?? "";
    internal string? PictureNow => Art.Art?.File;
}
