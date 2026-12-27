using System.Diagnostics;
using System.Globalization;
using System.Windows;
using System.Windows.Interop;
using System.Windows.Media;

namespace Vitrio;

/// <summary>
/// Points at things on the game's own map: when the player opens it, it finds out which part is shown and draws over it.
/// While the map is closed it only looks at one small spot of the screen now and then. It looks at the screen and nothing
/// else, never into the game, and the drawing is a window of its own that lets every click through.
/// </summary>
public sealed class MapPointer
{
    readonly Settings _s;
    string _dir = "";
    IntPtr _hwnd;
    Thread? _eye;
    volatile bool _leave, _front;
    MapPins? _pins;
    GamePlaces? _places;
    static double _zoom; // the game opens its map the same way every time

    public MapPointer(Settings s) => _s = s;

    /// <summary>What the player asked for last, with the game it belongs to.</summary>
    public static (string Dir, GamePlaces.Found What)? Wanted { get; set; }
    /// <summary>What the ring is around, for the menu that takes it away.</summary>
    public static string Named => Wanted is { } w ? w.What.Name ?? w.What.Kind?.Label ?? w.What.Area ?? "" : "";
    /// <summary>For the tests: another window stands in for the game.</summary>
    internal static Func<IntPtr> Front = Native.GetForegroundWindow;
    internal static Action<string>? Trace;
    internal MapPins? Pins => _pins;

    int _pid;
    bool _looking;
    DateTime _again;

    /// <summary>Once a second, from the program's own clock.</summary>
    public void Tick(ForegroundInfo fg, Func<IntPtr, (string Name, string Exe, bool IsGame)> gameOf)
    {
        if (!_s.AiMap) { Leave(); return; }
        _front = fg.IsGame && (_pid == 0 || fg.Pid == _pid);
        if (!fg.IsGame) { if (_eye != null && !Alive(_pid)) Leave(); return; }
        if (_pid == fg.Pid) return;
        if (_looking || DateTime.UtcNow < _again) return;
        Leave();
        _looking = true;
        var hwnd = Front();
        var (name, exe, _) = gameOf(hwnd);
        int pid = fg.Pid;
        _ = Task.Run(() => GameBook.Of(name, exe)?.Dir).ContinueWith(t =>
        {
            _looking = false;
            if (t.Exception != null) App.Note(t.Exception);
            if (t.Status != TaskStatus.RanToCompletion || t.Result is not { } dir || !System.IO.File.Exists(GamePlaces.FileIn(dir)) || MapInfo.In(dir) is not { Sign: not null } || BookPack.MapsMissing(dir).Count > 0) { _again = DateTime.UtcNow.AddSeconds(30); return; }
            (_dir, _hwnd, _pid, _leave, _front) = (dir, hwnd, pid, false, true);
            _eye = new Thread(Watch) { IsBackground = true, Priority = ThreadPriority.Lowest, Name = "map" };
            _eye.Start();
        }, TaskScheduler.FromCurrentSynchronizationContext());
    }

    static bool Alive(int pid) { try { using var p = Process.GetProcessById(pid); return !p.HasExited; } catch (ArgumentException) { return false; } }

    public void Leave()
    {
        _leave = true;
        _eye = null;
        _pid = 0;
        _pins?.Close();
        (_pins, _places) = (null, null);
    }

    void Watch()
    {
        var me = Thread.CurrentThread;
        bool Gone() => _leave || _eye != me;
        try
        {
            string dir = _dir;
            if (MapInfo.In(dir) is not { Sign: { } sign } info) return;
            byte[] look = Convert.FromBase64String(sign.Look);
            MapFinder? finder = null;
            MapView? view = null;
            DateTime closed = DateTime.UtcNow, rest = default;
            byte[]? before = null;
            int missed = 0;
            while (!Gone())
            {
                if (!_front || Front() != _hwnd) { Show(null, false); view = null; Thread.Sleep(700); continue; }
                var wide = MapFinder.Wide(GameAssistant.Area(_hwnd));
                double k = wide.Width / 1920.0;
                var spot = MapFinder.Shot(new((int)(wide.Left + sign.X * k), (int)(wide.Top + sign.Y * k), (int)(sign.Side * k), (int)(sign.Side * k)), 24, 24);
                if (spot == null || MapFinder.Alike(spot, look) < 0.35)
                {
                    if (view != null) { Show(null, false); view = null; closed = DateTime.UtcNow; before = null; }
                    // The pictures of the map go out of memory again when nobody has looked at it for a while.
                    if (finder != null && DateTime.UtcNow - closed > TimeSpan.FromMinutes(3)) { finder = null; _places = null; }
                    Thread.Sleep(450);
                    continue;
                }
                _places ??= GamePlaces.In(dir);
                finder ??= MapFinder.Load(dir, info, () => Gone() || !_front);
                if (finder == null || _places == null) return;
                if (finder.Zoom == 0) finder.Zoom = _zoom > 0 ? _zoom : 2.25;
                var shot = MapFinder.Shot(wide, MapFinder.W, MapFinder.H);
                if (shot == null) { Thread.Sleep(500); continue; }
                bool still = before != null && Differ(before, shot) < 1.2;
                before = shot;
                if (still && view != null) { Show(view, true); Thread.Sleep(90); continue; }
                var sw = Stopwatch.StartNew();
                var now = view is { } v ? finder.Follow(shot, v) : null;
                if (now == null && (view == null || ++missed > 4))
                {
                    if (DateTime.UtcNow < rest && !still) { Thread.Sleep(120); continue; }
                    bool all = DateTime.UtcNow >= rest;
                    now = finder.Find(shot, all);
                    if (now == null && all) rest = DateTime.UtcNow.AddSeconds(4); // covered by a menu, or nothing drawn yet: no need to try it all the time
                }
                if (now != null) { missed = 0; _zoom = finder.Zoom; }
                Trace?.Invoke($"map: {(now is { } n ? $"{n.Sheet.Layer} x={n.X:0} y={n.Y:0} zoom={n.Zoom:0.000} fit={n.Score:0.00}" : "not found")} in {sw.Elapsed.TotalMilliseconds:0} ms");
                if (now != null || missed is 0 or > 4) { view = now; Show(view, false); }
                Thread.Sleep(view == null ? 250 : 40);
            }
        }
        catch (Exception e) { App.Note(e); }
        finally { Application.Current?.Dispatcher.BeginInvoke(() => { if (_eye == null || _eye == me) _pins?.Hide(); }); }
    }

    static double Differ(byte[] a, byte[] b) { long d = 0; for (int i = 0; i < a.Length; i += 3) d += Math.Abs(a[i] - b[i]); return d * 3.0 / a.Length; }

    (MapView? View, bool Still, object? What, string Kinds) _shown;

    void Show(MapView? view, bool still)
    {
        var wanted = Wanted is { } w && w.Dir == _dir ? w.What : null;
        string kinds = string.Join(',', _s.AiMapShow);
        var now = (view, still, (object?)wanted, kinds);
        if (now.Equals(_shown)) return;
        _shown = now;
        var me = _eye;
        var places = _places;
        var wide = MapFinder.Wide(GameAssistant.Area(_hwnd));
        Application.Current?.Dispatcher.BeginInvoke(() =>
        {
            if (_eye != me || me == null) return;
            if (view == null || places == null) { _pins?.Hide(); return; }
            if (_pins == null) { _pins = new MapPins(_s.HideFromCapture); _pins.Show(); }
            _pins.Put(wide);
            _pins.Face.Set(places, view.Value, wanted, _s.AiMapShow, still);
            if (!_pins.IsVisible) _pins.Show();
        });
    }
}

/// <summary>The see-through window over the game's map.</summary>
public sealed class MapPins : Window
{
    public readonly MapFace Face = new();
    System.Drawing.Rectangle _at;

    public MapPins(bool hide)
    {
        (WindowStyle, AllowsTransparency, Background, Topmost, ShowInTaskbar, ShowActivated, Focusable, ResizeMode, Title, IsHitTestVisible) = (WindowStyle.None, true, Brushes.Transparent, true, false, false, false, ResizeMode.NoResize, "Vitrio map", false);
        (Left, Top, Width, Height, Content, FlowDirection) = (-6000, 0, 200, 100, Face, FlowDirection.LeftToRight);
        SourceInitialized += (_, _) =>
        {
            var h = new WindowInteropHelper(this).Handle;
            BuddyWindow.Quietly(h, hide);
            Native.SetWindowDisplayAffinity(h, 0x11); // never in a picture of the screen: it would find its own dots on the map
            Native.SetWindowLongPtr(h, Native.GWL_EXSTYLE, new IntPtr(Native.GetWindowLongPtr(h, Native.GWL_EXSTYLE).ToInt64() | Native.WS_EX_TRANSPARENT));
        };
    }

    public void Put(System.Drawing.Rectangle r)
    {
        if (_at == r) return;
        _at = r;
        Native.SetWindowPos(new WindowInteropHelper(this).Handle, Native.HWND_TOPMOST, r.Left, r.Top, r.Width, r.Height, Native.SWP_NOACTIVATE | 0x4000);
    }
}

/// <summary>What's drawn on the map: small dots for everything of the chosen kinds, a ring around what was asked for.</summary>
public sealed class MapFace : FrameworkElement
{
    GamePlaces? _places;
    MapView _view;
    GamePlaces.Found? _wanted;
    List<string> _kinds = new();
    bool _still;
    static readonly Typeface Face = new(new FontFamily("Segoe UI"), FontStyles.Normal, FontWeights.SemiBold, FontStretches.Normal);
    static readonly Brush Ink = Frozen("#E6141210"), Paper = Frozen("#FFF6EFDD"), Goal = Frozen("#FF39D98A");

    static Brush Frozen(string c) { var b = new SolidColorBrush((Color)ColorConverter.ConvertFromString(c)); b.Freeze(); return b; }
    static Pen Line(Brush b, double w) { var p = new Pen(b, w); p.Freeze(); return p; }

    /// <summary>How many dots and names the last drawing had, for the checks.</summary>
    public int Dots { get; private set; }
    public int Names { get; private set; }

    public void Set(GamePlaces places, MapView view, GamePlaces.Found? wanted, List<string> kinds, bool still)
    {
        (_places, _view, _wanted, _kinds, _still) = (places, view, wanted, kinds, still);
        InvalidateVisual();
    }

    protected override void OnRender(DrawingContext dc)
    {
        if (_places == null || ActualWidth < 50) return;
        double k = ActualWidth / 1920, dpi = VisualTreeHelper.GetDpi(this).PixelsPerDip, u = Math.Max(k, 0.55);
        char layer = _view.Sheet.Layer[0];
        var room = new Rect(0, 0, ActualWidth, ActualHeight);
        Point Spot(GamePlace p) { var (x, y) = _view.On(p.X, p.Y); return new(x * k, y * k); }

        FormattedText Text(string s, double size, Brush b) => new(s, CultureInfo.InvariantCulture, FlowDirection.LeftToRight, Face, size * u, b, dpi) { MaxTextWidth = 330 * u, MaxLineCount = 1, Trimming = TextTrimming.CharacterEllipsis };
        var taken = new List<Rect>();
        bool Label(string s, Point at, double off, double size, Brush b, bool must)
        {
            var t = Text(s, size, b);
            foreach (var (dx, dy) in new[] { (off, -t.Height / 2), (-off - t.Width, -t.Height / 2), (-t.Width / 2, off * 0.8), (-t.Width / 2, -off * 0.8 - t.Height) })
            {
                var r = new Rect(at.X + dx - 5 * u, at.Y + dy - 2 * u, t.Width + 10 * u, t.Height + 4 * u);
                if (!must && (!room.Contains(r) || taken.Any(o => o.IntersectsWith(r)))) continue;
                if (must && !room.Contains(r) && dx > 0) continue;
                taken.Add(r);
                dc.DrawRoundedRectangle(Ink, null, r, 5 * u, 5 * u);
                dc.DrawText(t, new Point(at.X + dx, at.Y + dy));
                return true;
            }
            return false;
        }

        // Everything of the chosen kinds. What's in the same cave is one dot.
        var groups = GamePlaces.Groups.Where(g => _kinds.Contains(g.Key)).ToList();
        var dots = new List<(Point At, List<(GamePlace P, GamePlaces.Group G)> What)>();
        if (groups.Count > 0)
        {
            var here = new Dictionary<(int, int), List<(GamePlace, GamePlaces.Group)>>();
            foreach (var p in _places.All)
            {
                if (p.Layer != layer || p.X < 0) continue;
                var at = Spot(p);
                if (!room.Contains(at) || groups.FirstOrDefault(g => g.Has(p)) is not { } g) continue;
                var key = p.Inside ? (p.X, p.Y) : ((int)(p.X / 6) + 100000, (int)(p.Y / 6));
                if (!here.TryGetValue(key, out var list)) here[key] = list = new();
                list.Add((p, g));
            }
            // A boss is what one wants to know of first; what it leaves comes after its name.
            dots = here.Values.Select(l => (Spot(l[0].Item1), l.OrderBy(w => w.Item2.Key == "bosses" ? 0 : 1).ToList())).ToList();
        }
        double small = dots.Count > 260 ? 3.4 : dots.Count > 110 ? 4.8 : 7;
        var edge = Line(Ink, 1.6 * u);
        foreach (var (at, what) in dots)
        {
            var brush = (Brush)Frozen(what.MinBy(w => Array.IndexOf(GamePlaces.Groups, w.G)).G.Color);
            dc.DrawEllipse(brush, edge, at, small * u, small * u);
            if (what.Count > 1) dc.DrawEllipse(null, Line(brush, 1.3 * u), at, (small + 3) * u, (small + 3) * u);
        }
        Dots = dots.Count;

        // What was asked for.
        var goals = _wanted?.Places.Where(p => p.X >= 0).ToList() ?? new();
        var on = goals.Where(p => p.Layer == layer).ToList();
        string name = _wanted?.Name ?? (_wanted?.Kind?.Label ?? "");
        var inside = new List<Point>();
        foreach (var g in on.GroupBy(p => (p.X / 6, p.Y / 6)))
        {
            var at = Spot(g.First());
            if (!room.Contains(at)) continue;
            inside.Add(at);
            double r = (on.Count > 30 ? 11 : 17) * u;
            dc.DrawEllipse(null, Line(Ink, 6 * u), at, r, r);
            dc.DrawEllipse(null, Line(Goal, 3.2 * u), at, r, r);
            if (inside.Count <= 6)
            {
                var p = g.First();
                string s = _wanted!.Name ?? p.Name;
                if (p.Inside) s += " · " + p.Where;
                Label(s, at, r + 7 * u, 17, Goal, true);
            }
        }
        if (goals.Count > 0 && inside.Count == 0)
        {
            string say;
            if (on.Count == 0) say = goals[0].Layer switch { 'u' => Tf($"{name}: تحت الأرض. بدّل الخريطة لتحت الأرض."), 'd' => Tf($"{name}: بخريطة التوسعة."), _ => Tf($"{name}: على الخريطة الرئيسية، فوق الأرض.") };
            else
            {
                // Not in view: an arrow at the edge of the screen says which way.
                var mid = new Point(ActualWidth / 2, ActualHeight / 2);
                var to = on.Select(Spot).MinBy(p => (p - mid).LengthSquared);
                var way = to - mid;
                double f = Math.Min((ActualWidth / 2 - 70 * u) / Math.Max(1, Math.Abs(way.X)), (ActualHeight / 2 - 90 * u) / Math.Max(1, Math.Abs(way.Y)));
                var tip = mid + way * f;
                way.Normalize();
                var side = new Vector(-way.Y, way.X);
                var arrow = new StreamGeometry();
                using (var c = arrow.Open()) { c.BeginFigure(tip + way * 20 * u, true, true); c.LineTo(tip - way * 14 * u + side * 17 * u, true, true); c.LineTo(tip - way * 6 * u, true, true); c.LineTo(tip - way * 14 * u - side * 17 * u, true, true); }
                arrow.Freeze();
                dc.DrawGeometry(Goal, Line(Ink, 3 * u), arrow);
                say = Tf($"{name}: حرّك الخريطة باتجاه السهم.");
            }
            var t = new FormattedText(say, CultureInfo.InvariantCulture, UiExt.SideOf(say), Face, 18 * u, Paper, dpi);
            var box = new Rect((ActualWidth - t.Width) / 2 - 14 * u, 26 * u, t.Width + 28 * u, t.Height + 12 * u);
            dc.DrawRoundedRectangle(Ink, Line(Goal, 1.5 * u), box, 9 * u, 9 * u);
            dc.DrawText(t, new Point(UiExt.SideOf(say) == FlowDirection.RightToLeft ? box.Right - 14 * u : box.Left + 14 * u, box.Top + 6 * u));
            taken.Add(box);
        }

        // Names: all of them when there are few, otherwise those next to the cross in the middle. Not while the map moves.
        Names = 0;
        if (!_still) return;
        var cross = new Point(ActualWidth / 2, ActualHeight / 2);
        double near = dots.Count <= 16 ? double.MaxValue : 230 * k;
        foreach (var (at, what) in dots.Where(d => (d.At - cross).Length < near).OrderBy(d => (d.At - cross).LengthSquared).Take(18))
        {
            string s = what.Count == 1 ? what[0].P.Name : what[0].P.Inside ? what[0].P.Where + ": " + string.Join(", ", what.Select(w => w.P.Name).Distinct().Take(3)) + (what.Select(w => w.P.Name).Distinct().Count() > 3 ? " …" : "") : string.Join(", ", what.Select(w => w.P.Name).Distinct().Take(3));
            if (Label(s, at, (small + 5) * u, 13, Paper, false)) Names++;
        }
    }
}
