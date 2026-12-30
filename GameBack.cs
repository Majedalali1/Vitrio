using System.IO;
using System.Windows;
using System.Windows.Media;
using System.Windows.Media.Imaging;

namespace Vitrio;

/// <summary>A game's picture for the panel, with a soft small copy to tell how light it is in some place.</summary>
public sealed class GameArt
{
    public required string File { get; init; }
    public required BitmapSource Picture { get; init; }
    const int W = 64;
    int _h;
    byte[] _soft = Array.Empty<byte>();

    /// <summary>The largest place it can have to fill: the screen, in its own dots.</summary>
    public static Size Room = new(2560, 1440);

    static WeakReference<GameArt>? _last; // the panel is often opened again soon
    static string? _lastKey;

    /// <summary>On any thread. Null: not a picture, or gone.</summary>
    public static GameArt? Load(string file)
    {
        try
        {
            string key = $"{file}|{System.IO.File.GetLastWriteTimeUtc(file).Ticks}|{Lang.Rtl}|{Room}";
            lock (typeof(GameArt)) if (_lastKey == key && _last?.TryGetTarget(out var had) == true) return had;
            using var f = new FileStream(file, FileMode.Open, FileAccess.Read, FileShare.ReadWrite | FileShare.Delete);
            var d = BitmapDecoder.Create(f, BitmapCreateOptions.IgnoreColorProfile | BitmapCreateOptions.DelayCreation, BitmapCacheOption.None);
            int pw = d.Frames[0].PixelWidth, ph = d.Frames[0].PixelHeight;
            if (pw < 8 || ph < 8) return null;
            f.Position = 0;
            var b = new BitmapImage();
            b.BeginInit();
            b.CacheOption = BitmapCacheOption.OnLoad;
            b.CreateOptions = BitmapCreateOptions.IgnoreColorProfile;
            b.StreamSource = f;
            b.DecodePixelWidth = Math.Min(pw, (int)Math.Ceiling(pw * Math.Max(Room.Width / pw, Room.Height / ph))); // sharp on all of the screen, and no larger
            b.EndInit();
            b.Freeze();
            BitmapSource pic = pw < ph * 1.2 ? Beside(b) : b;
            var art = From(file, pic);
            lock (typeof(GameArt)) (_last, _lastKey) = (new(art), key);
            return art;
        }
        catch (Exception) { return null; }
    }

    public static GameArt From(string file, BitmapSource pic)
    {
        var art = new GameArt { File = file, Picture = pic };
        (art._soft, art._h) = Small(pic);
        return art;
    }

    static (byte[] Px, int H) Small(BitmapSource pic)
    {
        int h = Math.Max(1, (int)Math.Round((double)W * pic.PixelHeight / pic.PixelWidth));
        var small = new FormatConvertedBitmap(new TransformedBitmap(pic, new ScaleTransform((double)W / pic.PixelWidth, (double)h / pic.PixelHeight)), PixelFormats.Bgr32, null, 0);
        int w = Math.Min(W, small.PixelWidth); h = small.PixelHeight;
        var px = new byte[small.PixelWidth * h * 4];
        small.CopyPixels(px, small.PixelWidth * 4, 0);
        var o = new byte[W * h * 3];
        for (int y = 0; y < h; y++) for (int x = 0; x < W; x++) for (int c = 0; c < 3; c++) o[(y * W + x) * 3 + c] = px[(y * small.PixelWidth + Math.Min(x, w - 1)) * 4 + c];
        return (o, h);
    }

    /// <summary>A cover standing on end: it stands on the side away from the words, its own colours run on beside it.</summary>
    static BitmapSource Beside(BitmapSource tall)
    {
        const int w = 1600, h = 1000;
        int cw = tall.PixelWidth, ch = tall.PixelHeight;
        double tw = Math.Min(w * .5, (double)h * cw / ch);
        var cover = Pixels(tall, (int)tw, h);
        var (soft, sh) = Small(tall);
        var o = new byte[w * h * 4];
        Parallel.For(0, h, new() { MaxDegreeOfParallelism = 4 }, y =>
        {
            for (int x = 0; x < w; x++)
            {
                int from = Lang.Rtl ? x : w - 1 - x;                       // from the cover's side
                double t = Math.Clamp((from - tw * .72) / (tw * .28), 0, 1); // how far it has run out
                int cx = Lang.Rtl ? from : (int)tw - 1 - from, at = (y * w + x) * 4;
                double sx = Math.Clamp((double)x / w * W - .5, 0, W - 1.001), sy = Math.Clamp((double)y / h * sh - .5, 0, sh - 1.001);
                int x0 = (int)sx, y0 = (int)sy; sx -= x0; sy -= y0;
                for (int c = 0; c < 3; c++)
                {
                    double S(int xx, int yy) => soft[(Math.Min(yy, sh - 1) * W + xx) * 3 + c];
                    double s = (S(x0, y0) * (1 - sx) + S(x0 + 1, y0) * sx) * (1 - sy) + (S(x0, y0 + 1) * (1 - sx) + S(x0 + 1, y0 + 1) * sx) * sy;
                    double k = cx >= 0 && cx < (int)tw ? cover[(y * (int)tw + cx) * 4 + c] : s;
                    o[at + c] = (byte)(k + (s - k) * t + .5);
                }
            }
        });
        var r = BitmapSource.Create(w, h, 96, 96, PixelFormats.Bgr32, null, o, w * 4);
        r.Freeze();
        return r;
    }

    static byte[] Pixels(BitmapSource pic, int w, int h)
    {
        var s = new FormatConvertedBitmap(new TransformedBitmap(pic, new ScaleTransform((double)w / pic.PixelWidth, (double)h / pic.PixelHeight)), PixelFormats.Bgr32, null, 0);
        var px = new byte[s.PixelWidth * s.PixelHeight * 4];
        s.CopyPixels(px, s.PixelWidth * 4, 0);
        if (s.PixelWidth == w && s.PixelHeight == h) return px;
        var o = new byte[w * h * 4];
        for (int y = 0; y < h; y++) for (int x = 0; x < w; x++) Buffer.BlockCopy(px, (Math.Min(y, s.PixelHeight - 1) * s.PixelWidth + Math.Min(x, s.PixelWidth - 1)) * 4, o, (y * w + x) * 4, 4);
        return o;
    }

    /// <summary>Where the whole picture lies when it fills a place: its middle is what's seen.</summary>
    public Rect Cover(Size place)
    {
        double k = Math.Max(place.Width / Picture.PixelWidth, place.Height / Picture.PixelHeight), w = Picture.PixelWidth * k, h = Picture.PixelHeight * k;
        return new((place.Width - w) / 2, (place.Height - h) / 2, w, h);
    }

    /// <summary>Its colour at a point, 0–1 each way.</summary>
    public Color At(double x, double y)
    {
        int o = (Math.Clamp((int)(y * _h), 0, _h - 1) * W + Math.Clamp((int)(x * W), 0, W - 1)) * 3;
        return Color.FromRgb(_soft[o + 2], _soft[o + 1], _soft[o]);
    }
}

/// <summary>
/// The game's picture behind the panel, running out into the panel's own colour wherever there are words or numbers. It says how
/// light it is under a place, and goes further back under words that wouldn't read on it.
/// </summary>
public sealed class GameBack : FrameworkElement
{
    /// <summary>All of the window; a strip behind a page's name; all of it and hardly shaded, for glass to lie on.</summary>
    public enum How { None, Home, Strip, Clear }

    readonly DrawingVisual _v = new(), _was = new(); // the picture before lies on top while it fades
    readonly System.Windows.Threading.DispatcherTimer _calm;
    GameArt? _art;
    How _how;
    double _tall, _reach = .55, _more;
    Color _bg;

    public GameBack()
    {
        IsHitTestVisible = false;
        FlowDirection = FlowDirection.LeftToRight; // a picture isn't mirrored in Arabic
        ClipToBounds = true;
        RenderOptions.SetBitmapScalingMode(_v, BitmapScalingMode.HighQuality);
        AddVisualChild(_v);
        AddVisualChild(_was);
        // While the window is being pulled larger, a 4K picture is only scaled quickly; properly once it stands still.
        _calm = new(System.Windows.Threading.DispatcherPriority.Background) { Interval = TimeSpan.FromMilliseconds(180) };
        _calm.Tick += (_, _) => { _calm.Stop(); RenderOptions.SetBitmapScalingMode(_v, BitmapScalingMode.HighQuality); };
        SizeChanged += (_, _) =>
        {
            RenderOptions.SetBitmapScalingMode(_v, BitmapScalingMode.Linear);
            _calm.Stop(); _calm.Start();
            Forget();
            Draw();
        };
    }

    protected override int VisualChildrenCount => 2;
    protected override Visual GetVisualChild(int i) => i == 0 ? _v : _was;

    /// <summary>The next change fades over instead of being there at once.</summary>
    public bool Fades;
    int _fade;

    void Forget() { _fade++; using var dc = _was.RenderOpen(); }

    void FadeFrom(int ms)
    {
        Forget();
        if (_v.Drawing is not { } old) return;
        int me = _fade;
        var gone = new System.Windows.Media.Animation.DoubleAnimation(1, 0, TimeSpan.FromMilliseconds(ms)) { EasingFunction = new System.Windows.Media.Animation.SineEase { EasingMode = System.Windows.Media.Animation.EasingMode.EaseInOut } };
        gone.Completed += (_, _) => { if (_fade == me) Forget(); };
        _was.Offset = _v.Offset;
        using var dc = _was.RenderOpen();
        dc.PushOpacity(1, gone.CreateClock());
        dc.DrawDrawing(old.CloneCurrentValue());
        dc.Pop();
    }

    public GameArt? Art => _art;
    public How Now => _art == null ? How.None : _how;

    /// <param name="strip">How tall the strip is.</param>
    public void Show(GameArt? art, How how, double strip, Color bg)
    {
        if (_art == art && _how == how && Math.Abs(_tall - strip) < .5 && _bg == bg) return;
        if (_art != art || _how != how)
        {
            if (Fades && ActualWidth > 0) FadeFrom(_art != art && _art != null ? 1100 : 300); else Forget();
            Fades = false;
            (_reach, _more) = (.55, 0);
        }
        (_art, _how, _tall, _bg) = (art, how, strip, bg);
        Draw();
    }

    /// <summary>It goes up with the page that's scrolled.</summary>
    public void Scrolled(double by) { var o = new Vector(0, Now == How.Clear ? 0 : -Math.Round(by)); if (_v.Offset != o) _v.Offset = o; }

    Size Place => new(ActualWidth, Now == How.Strip ? Math.Min(_tall, ActualHeight) : ActualHeight);

    /// <summary>What lies over the picture in the panel's colour: from which side, how far, and how much of it there.</summary>
    IEnumerable<(char From, (double At, double By)[] Stops)> Shades()
    {
        double L(double a) => 1 - (1 - a) * (1 - _more);
        char side = Lang.Rtl ? 'r' : 'l';
        double end = Math.Min(1, _reach + .22);
        bool light = _bg.R + _bg.G + _bg.B > 382; // dark words need more of it than light ones do
        switch (Now)
        {
            case How.Home:
                yield return (side, new[] { (0, L(.85)), (_reach * .62, L(.4)), (_reach, _more), (end, 0) });
                yield return ('b', new[] { (0, 1), (.19, 1), (.32, .72), (.58, 0) });
                yield return ('t', light ? new[] { (0, .86), (.1, .62), (.3, 0.0) } : new[] { (0, .7), (.17, 0.0) });
                break;
            case How.Strip:
                yield return (side, new[] { (0, L(.7)), (_reach * .8, L(.3)), (_reach, _more), (end, 0) });
                yield return ('b', light ? new[] { (0, 1), (.6, .58), (1, .84) } : new[] { (0, 1), (.6, .35), (1, .75) });
                break;
            case How.Clear:
                yield return ('t', new[] { (0, .22), (.18, 0.0) });
                break;
        }
    }

    void Draw()
    {
        using var dc = _v.RenderOpen();
        var p = Place;
        if (Now == How.None || p.Width < 1 || p.Height < 1) return;
        var all = new Rect(p);
        dc.PushClip(new RectangleGeometry(all));
        dc.DrawImage(_art!.Picture, _art.Cover(p));
        foreach (var (from, stops) in Shades())
        {
            var g = new LinearGradientBrush { StartPoint = from switch { 'r' => new(1, 0), 'b' => new(0, 1), _ => new(0, 0) }, EndPoint = from switch { 'r' => new(0, 0), 'l' => new(1, 0), 'b' => new(0, 0), _ => new(0, 1) } };
            foreach (var (at, by) in stops) g.GradientStops.Add(new(Color.FromArgb((byte)Math.Round(by * 255), _bg.R, _bg.G, _bg.B), at));
            g.Freeze();
            dc.DrawRectangle(g, null, all);
        }
        dc.Pop();
    }

    /// <summary>What's seen at a point of the window.</summary>
    Color Seen(double x, double y)
    {
        var p = Place;
        if (Now == How.None || p.Width < 1 || p.Height < 1 || y >= p.Height) return _bg;
        var r = _art!.Cover(p);
        var c = _art.At((x - r.X) / r.Width, (y - r.Y) / r.Height);
        foreach (var (from, stops) in Shades())
        {
            double at = from switch { 'r' => 1 - x / p.Width, 'l' => x / p.Width, 'b' => 1 - y / p.Height, _ => y / p.Height }, by = stops[^1].By;
            if (at <= stops[0].At) by = stops[0].By;
            else for (int i = 1; i < stops.Length; i++) if (at <= stops[i].At) { var (a, b) = (stops[i - 1], stops[i]); by = a.By + (b.By - a.By) * (at - a.At) / Math.Max(1e-6, b.At - a.At); break; }
            c = App.Mix(c, _bg, Math.Clamp(by, 0, 1));
        }
        return c;
    }

    static IEnumerable<Point> Points(Rect r) { for (int i = 0; i < 10; i++) for (int k = 0; k < 5; k++) yield return new(r.X + r.Width * (i + .5) / 10, r.Y + r.Height * (k + .5) / 5); }

    /// <summary>The average colour under a place (in this element's own coordinates, before any scrolling).</summary>
    public Color Behind(Rect r)
    {
        double a = 0, b = 0, c = 0; int n = 0;
        foreach (var p in Points(r)) { var s = Seen(p.X, p.Y); a += s.R; b += s.G; c += s.B; n++; }
        return Color.FromRgb((byte)(a / n), (byte)(b / n), (byte)(c / n));
    }

    /// <summary>How well words there read at their worst spot.</summary>
    public double Reads(Rect r, Color ink) => Points(r).Min(p => App.Contrast(ink, Seen(p.X, p.Y)));

    /// <summary>Words lie here: the picture goes back under them as far as they need.</summary>
    public void KeepClear(Rect r, Color ink, double need = 4.6)
    {
        if (Now is How.None or How.Clear || r.IsEmpty || ActualWidth < 1) return;
        var had = (_reach, _more);
        double end = Lang.Rtl ? 1 - r.X / ActualWidth : r.Right / ActualWidth;
        _reach = Math.Clamp(end + .03, .55, 1);
        for (_more = 0; _more < .96 && Reads(r, ink) < need; _more += .06) { }
        if (had != (_reach, _more)) Draw();
    }
}
