using System.Windows;
using System.Windows.Media;

namespace Vitrio;

public enum BuddyMood { Idle, Watch, Look, Think, Search, Video, Talk, Happy, Sad, Sleep, Wave, Listen, Bored, Silly, Fear, Fire, Laugh, Cry, Angry }

/// <summary>
/// The companion itself: the program's V, alive. Its two tubes are the raised arms, a glass head sits between them,
/// and the liquid inside moves with what it's doing. Drawn from the mood and the time alone, so every moment can be
/// drawn (and checked) by itself.
/// </summary>
public sealed class Buddy : FrameworkElement
{
    public const double W = 220, H = 240;

    static readonly System.Diagnostics.Stopwatch Clock = System.Diagnostics.Stopwatch.StartNew();
    readonly System.Windows.Threading.DispatcherTimer _tick = new(System.Windows.Threading.DispatcherPriority.Background);
    BuddyMood _mood = BuddyMood.Idle;
    double _since;

    /// <summary>What it's doing. It only draws as often as that needs: resting or watching along costs next to nothing.</summary>
    public BuddyMood Mood
    {
        get => _mood;
        set
        {
            if (_mood == value) return;
            (_mood, _since) = (value, Clock.Elapsed.TotalSeconds);
            Pace();
            InvalidateVisual();
        }
    }

    public Buddy(double width)
    {
        (Width, Height, FlowDirection) = (width, width * H / W, FlowDirection.LeftToRight);
        _tick.Tick += (_, _) => InvalidateVisual();
        IsVisibleChanged += (_, _) => Pace();
    }

    void Pace()
    {
        _tick.Interval = TimeSpan.FromMilliseconds(_mood switch { BuddyMood.Sleep => 200, BuddyMood.Idle or BuddyMood.Watch => 100, _ => 40 });
        if (IsVisible) _tick.Start(); else _tick.Stop();
    }

    protected override void OnRender(DrawingContext dc)
    {
        dc.DrawRectangle(Brushes.Transparent, null, new Rect(RenderSize)); // the gaps can be clicked too
        dc.PushTransform(new ScaleTransform(ActualWidth / W, ActualWidth / W));
        // Moods with a beginning (a wave, a jump) start at theirs; the others keep the same clock, so nothing jerks.
        double now = Clock.Elapsed.TotalSeconds;
        Draw(dc, _mood, _mood is BuddyMood.Wave or BuddyMood.Happy or BuddyMood.Angry ? now - _since : now, (Application.Current?.TryFindResource("Accent") as SolidColorBrush)?.Color ?? Color.FromRgb(0x4F, 0xDD, 0xBB));
        dc.Pop();
    }

    static Color Mix(Color a, Color b, double k) => Color.FromArgb((byte)(a.A + (b.A - a.A) * k), (byte)(a.R + (b.R - a.R) * k), (byte)(a.G + (b.G - a.G) * k), (byte)(a.B + (b.B - a.B) * k));
    static Color A(Color c, double a) => Color.FromArgb((byte)(Math.Clamp(a, 0, 1) * 255), c.R, c.G, c.B);
    static SolidColorBrush B(Color c) { var b = new SolidColorBrush(c); b.Freeze(); return b; }
    static Pen P(Color c, double w) { var p = new Pen(B(c), w) { StartLineCap = PenLineCap.Round, EndLineCap = PenLineCap.Round, LineJoin = PenLineJoin.Round }; p.Freeze(); return p; }
    static double Ease(double x) => (x = Math.Clamp(x, 0, 1)) * x * (3 - 2 * x);

    static Geometry Line(params Point[] p)
    {
        var g = new StreamGeometry();
        using (var c = g.Open()) { c.BeginFigure(p[0], false, false); c.PolyLineTo(p.Skip(1).ToList(), true, true); }
        g.Freeze();
        return g;
    }

    /// <summary>0 = open, 1 = shut: a quick blink every few seconds, not always after the same time.</summary>
    static double Blink(double t)
    {
        double span = 4.2, n = Math.Floor(t / span), at = t - n * span - (0.9 + 2.1 * Math.Abs(Math.Sin(n * 12.9898)));
        return at is < 0 or > 0.2 ? 0 : 1 - Math.Abs(at - 0.1) / 0.1;
    }

    /// <summary>Where the eyes point, −1…1: it glances around, rests, and glances again.</summary>
    static (double X, double Y) Gaze(double t, double span)
    {
        double n = Math.Floor(t / span), k = Ease((t - n * span) / 0.25);
        (double, double) To(double i) => (Math.Sin(i * 78.233) , Math.Sin(i * 37.719) * 0.6);
        var (a, b) = (To(n - 1), To(n));
        return (a.Item1 + (b.Item1 - a.Item1) * k, a.Item2 + (b.Item2 - a.Item2) * k);
    }

    static readonly Color Tear = Color.FromRgb(120, 200, 255);

    public static void Draw(DrawingContext dc, BuddyMood mood, double t, Color accent)
    {
        if (mood == BuddyMood.Angry) accent = Mix(accent, Color.FromRgb(255, 74, 58), Ease(t / 0.5) * 0.9); // the anger rises into its head
        Color deep = Mix(accent, Color.FromRgb(4, 20, 24), 0.55), light = Mix(accent, Colors.White, 0.55), night = Color.FromRgb(8, 20, 24);
        bool asleep = mood == BuddyMood.Sleep;
        double bob = asleep ? Math.Sin(t * 1.3) * 1.5 : Math.Sin(t * (mood == BuddyMood.Happy ? 7 : 2)) * (mood == BuddyMood.Happy ? 5 : 2.5);

        if (mood == BuddyMood.Laugh) bob = Math.Abs(Math.Sin(t * 9)) * -7;
        if (mood == BuddyMood.Cry) bob = Math.Sin(t * 7) * 2 + 3;

        // The light it throws on the ground
        var ground = new RadialGradientBrush(A(accent, asleep ? 0.18 : 0.4), A(accent, 0)); ground.Freeze();
        dc.DrawEllipse(ground, null, new Point(110, 226), 44 - bob, 8);
        dc.PushTransform(new TranslateTransform(0, bob));

        // Arms: the ends of the V
        Point low = new(110, 200), l = new(44, 100), r = new(176, 100);
        switch (mood)
        {
            case BuddyMood.Wave: { double s = Math.Sin(t * 9) * 12; r = new(182 + s * 0.8, 78 + Math.Abs(s) * 0.3); break; }
            case BuddyMood.Happy: { double s = Math.Sin(t * 7) * 6; l = new(38, 82 + s); r = new(182, 82 - s); break; }
            case BuddyMood.Think: r = new(158, 122 + Math.Sin(t * 3) * 2); break;
            case BuddyMood.Search or BuddyMood.Video: r = new(172, 112); break;
            case BuddyMood.Sad: l = new(40, 128); r = new(180, 128); break;
            case BuddyMood.Bored: l = new(40, 124); r = new(168, 122 - Math.Pow(Math.Abs(Math.Sin(t * 5)), 3) * 14); break; // drums on the table
            case BuddyMood.Fear: { double s = Math.Sin(t * 34) * 3; l = new(62 + s, 74); r = new(158 + s, 74); break; } // hands to its cheeks, shaking
            case BuddyMood.Fire: { double s = Math.Sin(t * 13); l = new(42, 90 + s * 13); r = new(178, 90 - s * 13); break; } // punching along
            case BuddyMood.Laugh: { double s = Math.Abs(Math.Sin(t * 9)); l = new(60, 112); r = new(166 - s * 6, 100 + s * 20); break; } // holds its belly and slaps its knee
            case BuddyMood.Cry: { double s = Math.Sin(t * 7) * 3; l = new(38, 122 + s); r = new(182, 122 - s); break; }
            case BuddyMood.Angry: { double s = Math.Sin(t * 26) * 3.5; l = new(34, 92 + s); r = new(186, 92 - s); break; }
            case BuddyMood.Silly: { double s = Math.Sin(t * 8) * 9; l = new(42 + s, 86); r = new(178 + s, 86); break; }
            case BuddyMood.Sleep: l = new(42, 118); r = new(178, 118); break;
            case BuddyMood.Talk: { double s = Math.Sin(t * 5); r = new(178, 96 + s * 7); l = new(42, 100 - s * 3); break; }
        }
        Tubes(dc, l, low, r, 36, mood, t, accent, deep, light);
        Head(dc, new Point(110, mood is BuddyMood.Sad or BuddyMood.Sleep ? 94 : 78), mood, t, accent, light, night);
        Props(dc, mood, t, r, accent, light);
        dc.Pop();
    }

    /// <summary>The small things around it that say what it's doing.</summary>
    static void Props(DrawingContext dc, BuddyMood mood, double t, Point hand, Color accent, Color light)
    {
        switch (mood)
        {
            case BuddyMood.Think:
                for (int i = 0; i < 3; i++)
                {
                    double up = Math.Max(0, Math.Sin(t * 4 - i * 0.8));
                    dc.DrawEllipse(B(A(light, 0.35 + 0.65 * up)), null, new Point(172 + i * 15, 40 - i * 7 - up * 4), 4.5 + i * 0.8, 4.5 + i * 0.8);
                }
                break;
            case BuddyMood.Search:
            {
                // A magnifying glass, going back and forth
                var c = new Point(hand.X - 32 + Math.Sin(t * 1.7) * 9, hand.Y - 33 + Math.Cos(t * 1.7) * 4);
                dc.DrawLine(P(Color.FromRgb(214, 236, 235), 8), new Point(c.X + 17, c.Y + 17), new Point(c.X + 32, c.Y + 32));
                dc.DrawLine(P(Color.FromRgb(34, 60, 66), 4), new Point(c.X + 20, c.Y + 20), new Point(c.X + 32, c.Y + 32));
                dc.DrawEllipse(B(Color.FromRgb(16, 40, 45)), P(Color.FromRgb(214, 236, 235), 5), c, 24, 24);
                // What's behind it, larger: its own eye
                var bloom = new RadialGradientBrush(A(accent, 0.5), A(accent, 0)); bloom.Freeze();
                dc.DrawEllipse(bloom, null, c, 21, 21);
                var iris = new LinearGradientBrush(light, accent, 90); iris.Freeze();
                double h = Math.Max(2.5, 17 * (1 - Blink(t)));
                dc.DrawRoundedRectangle(iris, null, new Rect(c.X - 10.5, c.Y - h, 21, h * 2), 10.5, Math.Min(10.5, h));
                if (h > 7) dc.DrawEllipse(Brushes.White, null, new Point(c.X - 3.4, c.Y - h * 0.42), 3.6, 4.2);
                dc.DrawLine(P(A(Colors.White, 0.6), 3), new Point(c.X - 16, c.Y - 7), new Point(c.X - 10, c.Y - 14));
                break;
            }
            case BuddyMood.Video:
            {
                // A small screen it's watching
                var at = new Rect(hand.X - 22, hand.Y - 48, 60, 40);
                dc.DrawRoundedRectangle(B(Color.FromRgb(8, 20, 24)), P(Color.FromRgb(214, 236, 235), 3.5), at, 8, 8);
                var play = new StreamGeometry();
                using (var g = play.Open()) { g.BeginFigure(new Point(at.X + 23, at.Y + 9), true, true); g.LineTo(new Point(at.X + 40, at.Y + 18), true, true); g.LineTo(new Point(at.X + 23, at.Y + 27), true, true); }
                play.Freeze();
                dc.DrawGeometry(B(light), P(light, 2), play);
                dc.DrawLine(P(A(Colors.White, 0.25), 2.5), new Point(at.X + 8, at.Bottom - 6), new Point(at.Right - 8, at.Bottom - 6));
                dc.DrawLine(P(accent, 2.5), new Point(at.X + 8, at.Bottom - 6), new Point(at.X + 8 + 44 * (t * 0.12 % 1), at.Bottom - 6));
                break;
            }
            case BuddyMood.Happy:
                for (int i = 0; i < 6; i++)
                {
                    double u = (t * 0.9 + i * 0.31) % 1, a = i * 1.05 + 0.4, d = 62 + u * 42, s = 6 * Math.Sin(u * Math.PI);
                    var c = new Point(110 + Math.Cos(a) * d, 84 - Math.Abs(Math.Sin(a)) * d * 0.75);
                    dc.DrawLine(P(A(light, 1 - u), 2.4), new Point(c.X - s, c.Y), new Point(c.X + s, c.Y));
                    dc.DrawLine(P(A(light, 1 - u), 2.4), new Point(c.X, c.Y - s), new Point(c.X, c.Y + s));
                }
                break;
            case BuddyMood.Cry:
                // Two fountains and the puddle under them
                dc.DrawEllipse(B(A(Tear, 0.4)), null, new Point(110, 222), 58 + Math.Sin(t * 3) * 5, 8);
                for (int i = 0; i < 10; i++)
                {
                    double u = (t * 1.3 + i * 0.1) % 1; int side = i % 2 == 0 ? -1 : 1;
                    dc.DrawEllipse(B(A(Tear, 0.95 * (1 - u * u))), null, new Point(110 + side * (34 + u * 46), 74 - Math.Sin(u * 2.6) * 26 + u * u * 96), 4.6 - u * 1.4, 6 - u * 1.6);
                }
                break;
            case BuddyMood.Laugh:
                for (int i = 0; i < 4; i++)
                {
                    double u = (t * 1.6 + i * 0.25) % 1; int side = i % 2 == 0 ? -1 : 1;
                    dc.DrawEllipse(B(A(Tear, 1 - u)), null, new Point(110 + side * (40 + u * 26), 64 - Math.Sin(u * 3) * 12 + u * 14), 3.6, 4.4); // laughs till it cries
                }
                break;
            case BuddyMood.Angry:
                // Steam out of both ears
                for (int i = 0; i < 8; i++)
                {
                    double u = (t * 1.5 + i / 8.0 * 2) % 1; int side = i % 2 == 0 ? -1 : 1;
                    dc.DrawEllipse(B(Color.FromArgb((byte)(190 * (1 - u)), 235, 240, 242)), null, new Point(110 + side * (54 + u * 42), 62 - u * 30 + Math.Sin(u * 9 + i) * 3), 5 + u * 9, 5 + u * 8);
                }
                break;
            case BuddyMood.Sleep:
                for (int i = 0; i < 3; i++)
                {
                    double u = (t * 0.28 + i / 3.0) % 1, s = 4 + u * 7;
                    var c = new Point(166 + u * 22 + Math.Sin(u * 6) * 4, 62 - u * 46);
                    dc.DrawGeometry(null, P(A(light, Math.Sin(u * Math.PI)), 2.6), Line(new Point(c.X - s, c.Y - s), new Point(c.X + s, c.Y - s), new Point(c.X - s, c.Y + s), new Point(c.X + s, c.Y + s)));
                }
                break;
        }
    }

    static void Tubes(DrawingContext dc, Point l, Point low, Point r, double thick, BuddyMood mood, double t, Color accent, Color deep, Color light)
    {
        var spine = Line(l, low, r);
        var body = spine.GetWidenedPathGeometry(P(Colors.White, thick)).GetOutlinedPathGeometry();
        body.Freeze();
        dc.DrawGeometry(null, P(A(accent, 0.10), 9), body); // a soft edge against bright games
        var glass = new LinearGradientBrush(Color.FromArgb(150, 190, 225, 225), Color.FromArgb(120, 40, 70, 76), 90); glass.Freeze();
        dc.DrawGeometry(B(Color.FromArgb(120, 10, 26, 30)), null, body);
        dc.DrawGeometry(glass, null, body);

        // What's inside
        double level = mood switch { BuddyMood.Sleep => 176, BuddyMood.Sad => 172, BuddyMood.Cry => 164, BuddyMood.Angry => 118, BuddyMood.Happy or BuddyMood.Laugh => 128, BuddyMood.Think or BuddyMood.Search or BuddyMood.Video => 140 + Math.Sin(t * 2.2) * 7, _ => 146 };
        double wave = mood switch { BuddyMood.Sleep => 0.8, BuddyMood.Angry => 6, BuddyMood.Think or BuddyMood.Search or BuddyMood.Happy or BuddyMood.Video or BuddyMood.Laugh => 4, _ => 1.8 };
        var top = new StreamGeometry();
        using (var c = top.Open())
        {
            c.BeginFigure(new Point(0, 240), true, true);
            for (double x = 0; x <= W; x += 8) c.LineTo(new Point(x, level + Math.Sin(x * 0.07 + t * 3.2) * wave), true, true);
            c.LineTo(new Point(W, 240), true, true);
        }
        top.Freeze();
        var liquid = new LinearGradientBrush(light, deep, new Point(0, level), new Point(0, 218)) { MappingMode = BrushMappingMode.Absolute };
        liquid.GradientStops.Insert(1, new GradientStop(accent, 0.3)); liquid.Freeze();
        dc.PushClip(body);
        dc.DrawGeometry(liquid, null, top);
        if (mood is BuddyMood.Think or BuddyMood.Search or BuddyMood.Happy or BuddyMood.Video or BuddyMood.Talk or BuddyMood.Laugh or BuddyMood.Angry)
            for (int i = 0; i < 7; i++)
            {
                double u = (t * (0.45 + i * 0.05) + i * 0.37) % 1, y = 212 - u * (212 - level), side = i % 2 == 0 ? -1 : 1;
                dc.DrawEllipse(B(A(Colors.White, 0.55 * (1 - u))), null, new Point(110 + side * (212 - y) * 0.62 + Math.Sin(t * 4 + i) * 2, y), 2 + i % 3, 2 + i % 3);
            }
        dc.Pop();

        // Light on the glass
        dc.DrawGeometry(null, P(A(Colors.White, 0.42), 1.6), body);
        void Shine(Point a, Point b, double side)
        {
            var v = b - a; v.Normalize();
            var n = new Vector(-v.Y, v.X) * side * thick * 0.24;
            dc.DrawLine(P(A(Colors.White, 0.5), 3.6), a + n + v * 4, a + n + v * 34);
            dc.DrawLine(P(A(Colors.White, 0.35), 3.6), a + n + v * 43, a + n + v * 47);
        }
        Shine(l, low, 1);
        Shine(r, low, 1);
    }

    static void Head(DrawingContext dc, Point c, BuddyMood mood, double t, Color accent, Color light, Color night)
    {
        bool asleep = mood == BuddyMood.Sleep;
        double tilt = mood switch { BuddyMood.Laugh => Math.Sin(t * 9) * 7, BuddyMood.Cry => Math.Sin(t * 3.5) * 6, BuddyMood.Angry => Math.Sin(t * 26) * 2.2, BuddyMood.Bored => 9, BuddyMood.Fear => Math.Sin(t * 34) * 2.5, BuddyMood.Fire => Math.Sin(t * 6.5) * 6, BuddyMood.Silly => Math.Sin(t * 4) * 9, BuddyMood.Think => -7 + Math.Sin(t * 1.5) * 2, BuddyMood.Search => 3, BuddyMood.Listen => 9 + Math.Sin(t * 1.6) * 2, BuddyMood.Wave => 6, BuddyMood.Sad => -5, BuddyMood.Sleep => 8, BuddyMood.Happy => Math.Sin(t * 7) * 4, _ => Math.Sin(t * 0.8) * 2 };
        dc.PushTransform(new RotateTransform(tilt, c.X, c.Y + 30));

        // The drop on top: lights up the moment it takes a picture, so there's never a doubt about it
        bool seeing = mood == BuddyMood.Look;
        dc.DrawLine(P(Color.FromArgb(200, 150, 185, 188), 3), new Point(c.X, c.Y - 38), new Point(c.X, c.Y - 50));
        bool hearing = mood == BuddyMood.Listen;
        double glow = seeing ? 0.9 : asleep ? 0.05 : hearing ? 0.75 : 0.25 + 0.1 * Math.Sin(t * 2);
        if (hearing)
            for (int i = 0; i < 2; i++)
            {
                double u = (t * 1.1 + i * 0.5) % 1; // rings around the drop: the microphone is open
                dc.DrawEllipse(null, P(A(light, 0.8 * (1 - u)), 2.6), new Point(c.X, c.Y - 55), 8 + u * 16, 8 + u * 16);
            }
        var halo = new RadialGradientBrush(A(seeing ? Colors.White : accent, glow), A(accent, 0)); halo.Freeze();
        dc.DrawEllipse(halo, null, new Point(c.X, c.Y - 55), seeing ? 24 : 14, seeing ? 24 : 14);
        dc.DrawEllipse(B(asleep ? Mix(accent, night, 0.6) : seeing ? Colors.White : accent), P(A(Colors.White, 0.5), 1), new Point(c.X, c.Y - 55), 6, 6);

        var shell = new Rect(c.X - 50, c.Y - 38, 100, 76);
        dc.DrawRoundedRectangle(B(A(accent, 0.12)), null, Rect.Inflate(shell, 4, 4), 40, 40);
        // The same glass as the tubes, with a little of the liquid at the bottom
        var pane = new LinearGradientBrush(Color.FromArgb(215, 62, 92, 98), Color.FromArgb(235, 14, 32, 37), 90); pane.Freeze();
        dc.DrawRoundedRectangle(pane, null, shell, 36, 36);
        dc.PushClip(new RectangleGeometry(shell, 36, 36));
        var pool = new StreamGeometry();
        using (var g = pool.Open())
        {
            g.BeginFigure(new Point(shell.Left, shell.Bottom), true, true);
            for (double x = shell.Left; x <= shell.Right; x += 5) g.LineTo(new Point(x, shell.Bottom - 13 + Math.Sin(x * 0.1 - t * 2.6) * 1.8), true, true);
            g.LineTo(new Point(shell.Right, shell.Bottom), true, true);
        }
        pool.Freeze();
        var tint = new LinearGradientBrush(A(light, 0.95), A(accent, 0.75), 90); tint.Freeze();
        dc.DrawGeometry(tint, null, pool);
        dc.Pop();
        dc.DrawRoundedRectangle(null, P(A(Colors.White, 0.6), 2), shell, 36, 36);
        Face(dc, new Point(c.X, c.Y - 3), mood, t, accent, light);
        // Glass over the face
        var sheen = new StreamGeometry();
        using (var g = sheen.Open()) { g.BeginFigure(new Point(c.X - 36, c.Y - 16), false, false); g.QuadraticBezierTo(new Point(c.X - 27, c.Y - 28), new Point(c.X - 6, c.Y - 29), true, true); }
        sheen.Freeze();
        dc.DrawGeometry(null, P(A(Colors.White, 0.55), 3.5), sheen);
        dc.Pop();
    }

    static void Face(DrawingContext dc, Point c, BuddyMood mood, double t, Color accent, Color light)
    {
        bool asleep = mood == BuddyMood.Sleep, sad = mood == BuddyMood.Sad, seeing = mood == BuddyMood.Look;
        // Eyes
        var (gx, gy) = mood switch
        {
            BuddyMood.Watch => Gaze(t, 1.7), BuddyMood.Idle => Gaze(t, 3.1), BuddyMood.Think => (0.7, -0.9), BuddyMood.Search => (0.3, 0.4), BuddyMood.Video => (Math.Sin(t * 1.2) * 0.4, 0.5), BuddyMood.Sad => (0, 0.7), _ => (0, 0),
        };
        if (mood == BuddyMood.Bored) (gx, gy) = (Math.Sin(t * 0.9) * 0.8, -0.7);
        double shut = asleep ? 1 : mood == BuddyMood.Happy ? 0 : mood == BuddyMood.Bored ? Math.Max(0.5, Blink(t)) : Blink(t);
        foreach (int side in new[] { -1, 1 })
        {
            var e = new Point(c.X + side * 18 + gx * 6, c.Y + gy * 5);
            if (mood == BuddyMood.Happy || mood == BuddyMood.Wave && t % 3 > 1.6 || mood == BuddyMood.Silly && side == (t % 2.4 > 1.2 ? 1 : -1))
            {
                var arc = new StreamGeometry();
                using (var g = arc.Open()) { g.BeginFigure(new Point(e.X - 10, e.Y + 5), false, false); g.QuadraticBezierTo(new Point(e.X, e.Y - 13), new Point(e.X + 10, e.Y + 5), true, true); }
                arc.Freeze();
                dc.DrawGeometry(null, P(A(accent, 0.3), 11), arc);
                dc.DrawGeometry(null, P(light, 5.5), arc);
                continue;
            }
            if (mood == BuddyMood.Laugh)
            {
                // Squeezed shut: > <
                var tight = Line(new Point(e.X + side * 9, e.Y - 9), new Point(e.X - side * 7, e.Y), new Point(e.X + side * 9, e.Y + 8));
                dc.DrawGeometry(null, P(A(accent, 0.3), 10), tight);
                dc.DrawGeometry(null, P(light, 5), tight);
                continue;
            }
            if (mood == BuddyMood.Cry)
            {
                var lid = new StreamGeometry();
                using (var g = lid.Open()) { g.BeginFigure(new Point(e.X - 10, e.Y - 3), false, false); g.QuadraticBezierTo(new Point(e.X, e.Y + 9), new Point(e.X + 10, e.Y - 3), true, true); }
                lid.Freeze();
                dc.DrawRoundedRectangle(B(A(Tear, 0.75)), null, new Rect(e.X - 4, e.Y + 3, 8, 24 + Math.Sin(t * 12 + side) * 3), 4, 4);
                dc.DrawGeometry(null, P(light, 5), lid);
                dc.DrawLine(P(light, 4), new Point(e.X - 9, e.Y - 14 - side * 4), new Point(e.X + 9, e.Y - 14 + side * 4));
                continue;
            }
            double w = seeing || mood is BuddyMood.Listen or BuddyMood.Fear ? 9.5 : 7.5, h = Math.Max(1.8, (seeing || mood == BuddyMood.Fear ? 14 : mood == BuddyMood.Angry ? 8 : sad ? 9 : 12.5) * (1 - shut));
            var bloom = new RadialGradientBrush(A(accent, 0.45), A(accent, 0)); bloom.Freeze();
            dc.DrawEllipse(bloom, null, e, w * 2.6, h + 13);
            var iris = new LinearGradientBrush(light, accent, 90); iris.Freeze();
            dc.DrawRoundedRectangle(iris, null, new Rect(e.X - w, e.Y - h, w * 2, h * 2), w, Math.Min(w, h));
            if (h > 5) dc.DrawEllipse(Brushes.White, null, new Point(e.X - 2.4, e.Y - h * 0.42), 2.6, 3);
            if (sad) dc.DrawLine(P(light, 4), new Point(e.X - 9, e.Y - 15 - side * 3), new Point(e.X + 9, e.Y - 15 + side * 3));
        }
        if (mood == BuddyMood.Fear) dc.DrawEllipse(B(light), null, new Point(c.X, c.Y + 20), 6.5, 7.5 + Math.Sin(t * 20));
        if (mood == BuddyMood.Fire)
        {
            foreach (int side in new[] { -1, 1 }) dc.DrawLine(P(light, 4.5), new Point(c.X + side * 30, c.Y - 21), new Point(c.X + side * 8, c.Y - 13)); // brows
            dc.DrawRoundedRectangle(B(light), null, new Rect(c.X - 9, c.Y + 14, 18, 4 + Math.Abs(Math.Sin(t * 11)) * 7), 4, 4);
        }
        if (mood == BuddyMood.Angry)
        {
            foreach (int side in new[] { -1, 1 }) dc.DrawLine(P(light, 6), new Point(c.X + side * 32, c.Y - 23), new Point(c.X + side * 7, c.Y - 9));
            // Gritted teeth
            var teeth = new Rect(c.X - 14, c.Y + 13, 28, 11);
            dc.DrawRoundedRectangle(B(light), null, teeth, 4, 4);
            for (int i = 1; i < 4; i++) dc.DrawLine(P(Color.FromRgb(60, 14, 14), 1.8), new Point(teeth.X + i * 7, teeth.Y + 1.5), new Point(teeth.X + i * 7, teeth.Bottom - 1.5));
            dc.DrawLine(P(Color.FromRgb(60, 14, 14), 1.8), new Point(teeth.X + 2, c.Y + 18.5), new Point(teeth.Right - 2, c.Y + 18.5));
        }
        if (mood is BuddyMood.Laugh or BuddyMood.Cry)
        {
            // Wide open; the corners say which of the two it is
            bool up = mood == BuddyMood.Laugh;
            double open = up ? 14 + Math.Abs(Math.Sin(t * 9)) * 5 : 9 + Math.Abs(Math.Sin(t * 7)) * 4;
            var mouth = new StreamGeometry();
            using (var g = mouth.Open())
            {
                double edge = up ? c.Y + 9 : c.Y + 9 + open;
                g.BeginFigure(new Point(c.X - 14, edge), true, true);
                g.QuadraticBezierTo(new Point(c.X, edge + (up ? open * 2 : -open * 2)), new Point(c.X + 14, edge), true, true);
            }
            mouth.Freeze();
            dc.DrawGeometry(B(Color.FromRgb(40, 12, 20)), P(light, 3.2), mouth);
            if (up) dc.DrawEllipse(B(Color.FromRgb(255, 128, 148)), null, new Point(c.X, c.Y + 9 + open * 0.68), 6, 3.4);
        }
        if (mood == BuddyMood.Silly)
        {
            var grin = new StreamGeometry();
            using (var g = grin.Open()) { g.BeginFigure(new Point(c.X - 12, c.Y + 13), false, false); g.QuadraticBezierTo(new Point(c.X, c.Y + 24), new Point(c.X + 12, c.Y + 13), true, true); }
            grin.Freeze();
            double wag = Math.Sin(t * 9) * 2;
            dc.DrawRoundedRectangle(B(Color.FromRgb(255, 128, 148)), null, new Rect(c.X - 5 + wag, c.Y + 17, 10, 13), 5, 5);
            dc.DrawGeometry(null, P(light, 3.5), grin);
        }
        if (mood == BuddyMood.Bored) dc.DrawLine(P(light, 3.2), new Point(c.X - 7, c.Y + 18), new Point(c.X + 7, c.Y + 16));
        if (mood == BuddyMood.Talk)
        {
            double open = Math.Abs(Math.Sin(t * 11) * Math.Sin(t * 4.3));
            dc.DrawRoundedRectangle(B(light), null, new Rect(c.X - 6, c.Y + 15, 12, 2.5 + open * 6), 3, 3);
        }
    }
}
