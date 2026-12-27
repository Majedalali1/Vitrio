using System.IO;
using System.Runtime.InteropServices;
using System.Text.Json;
using System.Windows.Media;
using System.Windows.Media.Imaging;

namespace Vitrio;

/// <summary>One picture of a game's world map and how the game's own positions lie on it: pixel = A · position + B.</summary>
public sealed class MapSheet
{
    public string Layer { get; set; } = "s";
    public string File { get; set; } = "";
    /// <summary>How many pixels of the whole picture one saved pixel stands for.</summary>
    public int Unit { get; set; } = 4;
    public double Ax { get; set; } = 1;
    public double Bx { get; set; }
    public double Ay { get; set; } = 1;
    public double By { get; set; }
    /// <summary>Where the whole picture comes from, and which part of it.</summary>
    public string From { get; set; } = "";
    public double[] Part { get; set; } = Array.Empty<double>();
}

/// <summary>What tells the open map apart from the game, looked at first because it costs next to nothing: a small spot of the screen that's always the same.</summary>
public sealed class MapSign
{
    /// <summary>Left, top and side on a screen 1920 wide.</summary>
    public double X { get; set; }
    public double Y { get; set; }
    public double Side { get; set; }
    /// <summary>24 × 24 shades.</summary>
    public string Look { get; set; } = "";
}

public sealed class MapInfo
{
    public List<MapSheet> Sheets { get; set; } = new();
    public MapSign? Sign { get; set; }
    /// <summary>Parts of the screen that are never map: left, top, right, bottom as shares.</summary>
    public List<double[]> Covered { get; set; } = new();

    public static string FileIn(string dir) => Path.Combine(dir, "maps.json");
    public static MapInfo? In(string dir)
    {
        try { return System.IO.File.Exists(FileIn(dir)) ? JsonSerializer.Deserialize<MapInfo>(System.IO.File.ReadAllText(FileIn(dir))) : null; }
        catch (Exception e) when (e is IOException or JsonException or UnauthorizedAccessException) { return null; }
    }
}

/// <summary>Which part of the map the screen shows. X and Y: the map picture's pixel in the screen's upper left corner; Zoom: screen pixels (of 1920) for one of the picture's.</summary>
public readonly record struct MapView(MapSheet Sheet, double X, double Y, double Zoom, double Score)
{
    public (double X, double Y) On(double x, double y) => ((Sheet.Ax * x + Sheet.Bx - X) * Zoom, (Sheet.Ay * y + Sheet.By - Y) * Zoom);
}

/// <summary>
/// Finds the part of a map that's on the screen by comparing pictures, the way an eye would. It only ever looks at the
/// screen: nothing is read from the game and nothing is put into it.
/// </summary>
public sealed class MapFinder
{
    public const int W = 480, H = 270; // the screen as it's looked at
    const int R = 4;
    public const double Sure = 0.34;

    sealed class Plane
    {
        public int W, H;
        public float[] A = Array.Empty<float>();
        public float At(int x, int y) => A[y * W + x];
    }

    sealed class Level
    {
        public int Unit;
        public Plane Plain = null!;
        public int N;
        public float[]? Re, Im, Re2, Im2; // spectrum of the picture and of its square
    }

    sealed class Sheet { public MapSheet Info = null!; public List<Level> Levels = new(); }

    readonly List<Sheet> _sheets = new();
    readonly List<double[]> _covered;
    readonly Func<bool> _stop;
    double _zoom;
    Sheet? _last;

    MapFinder(List<double[]> covered, Func<bool> stop) => (_covered, _stop) = (covered, stop);

    /// <summary>The zoom it was found at last time: tried first, because a map mostly opens the same way.</summary>
    /// <summary>In the game map's own measure, so what's found on one map is right for the others, whose pictures are larger or smaller.</summary>
    public double Zoom { get => _zoom; set => _zoom = value; }

    public static MapFinder? Load(string dir, MapInfo info, Func<bool>? stop = null)
    {
        var f = new MapFinder(info.Covered, stop ?? (() => false));
        foreach (var s in info.Sheets)
        {
            string file = Path.Combine(dir, Path.GetFileName(s.File));
            if (!File.Exists(file)) continue;
            try
            {
                using var from = File.OpenRead(file);
                var bmp = new FormatConvertedBitmap(BitmapFrame.Create(from, BitmapCreateOptions.PreservePixelFormat, BitmapCacheOption.OnLoad), PixelFormats.Gray8, null, 0);
                var bytes = new byte[bmp.PixelWidth * bmp.PixelHeight];
                bmp.CopyPixels(bytes, bmp.PixelWidth, 0);
                var raw = new Plane { W = bmp.PixelWidth, H = bmp.PixelHeight, A = Array.ConvertAll(bytes, b => (float)b) };
                var sheet = new Sheet { Info = s };
                for (int unit = s.Unit; unit <= 32; unit *= 2)
                {
                    if (unit != s.Unit) raw = Shrink(raw, (raw.W + 1) / 2, (raw.H + 1) / 2);
                    var level = new Level { Unit = unit, Plain = Even(raw) };
                    if (unit >= 16) Spectrum(level);
                    sheet.Levels.Add(level);
                }
                f._sheets.Add(sheet);
            }
            catch (Exception e) when (e is IOException or NotSupportedException or FileFormatException or InvalidOperationException) { App.Note(e); }
        }
        return f._sheets.Count > 0 ? f : null;
    }

    /// <summary>Looks for the picture everywhere. <paramref name="shot"/> is the screen, W × H shades.</summary>
    public MapView? Find(byte[] shot, bool everywhere = true)
    {
        var screen = new Plane { W = W, H = H, A = Array.ConvertAll(shot, b => (float)b) };
        MapView? best = null;
        // First as last time, then every zoom on every sheet.
        if (_zoom > 0)
            foreach (var s in _sheets.OrderBy(s => s == _last ? 0 : 1))
            {
                if (Seek(screen, s, _zoom / s.Info.Ax) is { Score: >= Sure } v) return Keep(screen, s, v);
                if (_stop()) return null;
            }
        if (!everywhere) return null;
        foreach (var s in _sheets.OrderBy(s => s == _last ? 0 : 1))
        {
            var tried = new List<(double Fit, double X, double Y, double Zoom)>();
            for (double z = 3.5 / s.Info.Ax; z > 0.24 / s.Info.Ax && !_stop(); z /= 1.045) if (Coarse(screen, s, z) is { } c) tried.Add(c);
            foreach (var c in tried.OrderByDescending(c => c.Fit).Take(4))
            {
                if (_stop()) return null;
                var v = Fine(screen, s, c.X, c.Y, c.Zoom);
                if (best == null || v.Score > best.Value.Score) best = v;
                if (v.Score >= Sure + 0.1) return Keep(screen, s, v);
            }
            if (best is { Score: >= Sure } ok && ok.Sheet == s.Info) return Keep(screen, s, ok);
        }
        Best = best?.Score ?? 0;
        return null;
    }

    /// <summary>For the checks: how close the best miss came.</summary>
    public double Best { get; private set; }

    /// <summary>The map moved a little since last time: only looks around there.</summary>
    public MapView? Follow(byte[] shot, MapView last)
    {
        var s = _sheets.First(x => x.Info == last.Sheet);
        var screen = new Plane { W = W, H = H, A = Array.ConvertAll(shot, b => (float)b) };
        var near = Around(screen, s, 16, last.X, last.Y, last.Zoom, 9, new[] { 1.0 });
        var v = Fine(screen, s, near.X, near.Y, near.Zoom);
        if (v.Score >= Sure) return Keep(screen, s, v);
        if (Seek(screen, s, last.Zoom) is { Score: >= Sure } far) return Keep(screen, s, far);
        foreach (var f in new[] { 1.06, 0.94, 1.13, 0.88, 1.2, 0.82, 1.3, 0.75 })
        {
            // Zooming keeps the middle of the screen where it is.
            double z = last.Zoom * f;
            if (z * s.Info.Ax is > 3.7 or < 0.2) continue;
            var c = Around(screen, s, z >= 1 ? 16 : 32, last.X + 960 / last.Zoom - 960 / z, last.Y + 540 / last.Zoom - 540 / z, z, 4, new[] { 1.0, 1.03, 0.97 });
            v = Fine(screen, s, c.X, c.Y, c.Zoom);
            if (v.Score >= Sure) return Keep(screen, s, v);
        }
        return null;
    }

    /// <summary>
    /// Found. The land and what's under it are drawn in the same frame, and the one shows faintly through the other,
    /// so the same spot is looked at on both.
    /// </summary>
    MapView Keep(Plane screen, Sheet s, MapView v)
    {
        foreach (var o in _sheets)
            if (o != s && o.Info.Ax == s.Info.Ax && o.Info.Bx == s.Info.Bx && Fine(screen, o, v.X, v.Y, v.Zoom) is var twin && twin.Score > v.Score) (s, v) = (o, twin);
        (_last, _zoom) = (s, v.Zoom * s.Info.Ax);
        return v;
    }

    MapView? Seek(Plane screen, Sheet s, double zoom) => Coarse(screen, s, zoom) is { } c ? Fine(screen, s, c.X, c.Y, c.Zoom) : null;

    // ---------- comparing ----------

    /// <summary>The screen as it would look on a sheet of this scale, evened out, with what's never map taken out.</summary>
    (Plane T, float[] Mask, double Size)? Piece(Plane screen, double zoom, int unit)
    {
        int w = (int)Math.Round(1920 / zoom / unit), h = (int)Math.Round(1080 / zoom / unit);
        if (w is < 20 or > W || h < 12) return null;
        var t = Even(Shrink(screen, w, h));
        var mask = new float[w * h];
        Array.Fill(mask, 1f);
        foreach (var c in _covered)
            for (int y = Math.Max(0, (int)(c[1] * h)); y < Math.Min(h, (int)Math.Ceiling(c[3] * h)); y++)
                for (int x = Math.Max(0, (int)(c[0] * w)); x < Math.Min(w, (int)Math.Ceiling(c[2] * w)); x++) mask[y * w + x] = 0;
        double sum = 0, n = 0, sq = 0;
        for (int i = 0; i < mask.Length; i++) { sum += t.A[i] * mask[i]; n += mask[i]; }
        if (n < 60) return null;
        float mean = (float)(sum / n);
        for (int i = 0; i < mask.Length; i++) { t.A[i] = (t.A[i] - mean) * mask[i]; sq += t.A[i] * t.A[i]; }
        return sq < 1 ? null : (t, mask, Math.Sqrt(sq));
    }

    /// <summary>The best place on the whole sheet at one zoom.</summary>
    (double Fit, double X, double Y, double Zoom)? Coarse(Plane screen, Sheet s, double zoom)
    {
        int unit = zoom >= 1 ? 16 : 32;
        if (s.Levels.FirstOrDefault(l => l.Unit == unit) is not { } l || Piece(screen, zoom, unit) is not { } p) return null;
        int n = l.N, w = p.T.W, h = p.T.H;
        if (w > l.Plain.W * 1.15 || w + l.Plain.W / 2 > n || h > n) return null;
        // Two searches in one go: the piece in the real part, its mask in the other.
        var re = new float[n * n];
        var im = new float[n * n];
        for (int y = 0; y < h; y++) { Array.Copy(p.T.A, y * w, re, y * n, w); Array.Copy(p.Mask, y * w, im, y * n, w); }
        Fft.Go(re, im, n, false);
        var cr = new float[n * n];
        var ci = new float[n * n];
        for (int y = 0; y < n; y++)
        {
            int yy = (n - y) & (n - 1);
            for (int x = 0; x < n; x++)
            {
                int i = y * n + x, j = yy * n + ((n - x) & (n - 1));
                float ar = (re[i] + re[j]) / 2, ai = (im[i] - im[j]) / 2, br = (im[i] + im[j]) / 2, bi = (re[j] - re[i]) / 2; // spectra of piece and mask
                float ur = l.Re![i] * ar + l.Im![i] * ai, ui = l.Im[i] * ar - l.Re[i] * ai, vr = l.Re2![i] * br + l.Im2![i] * bi, vi = l.Im2[i] * br - l.Re2[i] * bi;
                cr[i] = ur - vi; ci[i] = ui + vr;
            }
        }
        Fft.Go(cr, ci, n, true);
        double low = 0;
        foreach (var m in p.Mask) low += m;
        low *= 0.06;
        double best = -1;
        int at = 0;
        for (int i = 0; i < cr.Length; i++)
        {
            if (cr[i] <= 0) continue;
            double q = cr[i] / Math.Sqrt(Math.Max(ci[i], low));
            if (q > best) (best, at) = (q, i);
        }
        int bx = at % n, by = at / n;
        if (bx > l.Plain.W) bx -= n;
        if (by > l.Plain.H) by -= n;
        return (best / p.Size, bx * (double)unit, by * (double)unit, zoom);
    }

    /// <summary>Tries the spots right around one, at a few zooms; the middle of the screen stays put while zooming.</summary>
    (double Fit, double X, double Y, double Zoom) Around(Plane screen, Sheet s, int unit, double x, double y, double zoom, int reach, double[] zooms)
    {
        var l = s.Levels.First(l => l.Unit == unit);
        (double Fit, double X, double Y, double Zoom) best = (-1, x, y, zoom);
        foreach (double f in zooms)
        {
            double z = zoom * f;
            if (Piece(screen, z, unit) is not { } p) continue;
            double x0 = (x + 960 / zoom - 960 / z) / unit, y0 = (y + 540 / zoom - 540 / z) / unit;
            int cx = (int)Math.Round(x0), cy = (int)Math.Round(y0), side = 2 * reach + 1;
            var fit = new double[side * side];
            for (int j = 0; j < side; j++) for (int i = 0; i < side; i++) fit[j * side + i] = Fit(p, l.Plain, cx + i - reach, cy + j - reach);
            int at = Array.IndexOf(fit, fit.Max());
            if (fit[at] <= best.Fit) continue;
            int bi = at % side, bj = at / side;
            double Part(int d) // between the pixels
            {
                double a = fit[at - d], b = fit[at], c = fit[at + d], under = a - 2 * b + c;
                return under < -1e-9 ? Math.Clamp((a - c) / (2 * under), -0.5, 0.5) : 0;
            }
            best = (fit[at], (cx + bi - reach + (bi > 0 && bi < side - 1 ? Part(1) : 0)) * unit, (cy + bj - reach + (bj > 0 && bj < side - 1 ? Part(side) : 0)) * unit, z);
        }
        return best;
    }

    MapView Fine(Plane screen, Sheet s, double x, double y, double zoom)
    {
        var at = (Fit: 0.0, X: x, Y: y, Zoom: zoom);
        // The screen isn't looked at closer than it was taken.
        int finest = Math.Max(s.Info.Unit, zoom >= 0.99 ? 4 : zoom >= 0.49 ? 8 : 16);
        for (int unit = 16; unit >= finest; unit /= 2)
            at = Around(screen, s, unit, at.X, at.Y, at.Zoom, unit == 16 ? 2 : 3, unit == 16 ? new[] { 1, 1.022, 0.978 } : unit == 8 ? new[] { 1, 1.01, 0.99, 1.02, 0.98 } : new[] { 1, 1.004, 0.996, 1.008, 0.992 });
        return new MapView(s.Info, at.X, at.Y, at.Zoom, at.Fit);
    }

    static double Fit((Plane T, float[] Mask, double Size) p, Plane on, int ox, int oy)
    {
        int w = p.T.W, h = p.T.H, x0 = Math.Max(0, -ox), x1 = Math.Min(w, on.W - ox);
        if (x1 - x0 < 8) return -1;
        double c = 0, q = 0;
        int step = System.Numerics.Vector<float>.Count;
        var vc = System.Numerics.Vector<float>.Zero;
        var vq = System.Numerics.Vector<float>.Zero;
        for (int y = Math.Max(0, -oy); y < Math.Min(h, on.H - oy); y++)
        {
            int a = y * w + x0, b = (y + oy) * on.W + x0 + ox, n = x1 - x0, i = 0;
            for (; i <= n - step; i += step)
            {
                var r = new System.Numerics.Vector<float>(on.A, b + i);
                vc += r * new System.Numerics.Vector<float>(p.T.A, a + i);
                vq += r * r * new System.Numerics.Vector<float>(p.Mask, a + i);
            }
            for (; i < n; i++) { float r = on.A[b + i]; c += r * p.T.A[a + i]; q += r * r * p.Mask[a + i]; }
        }
        c += System.Numerics.Vector.Sum(vc);
        q += System.Numerics.Vector.Sum(vq);
        double low = 0.06 * w * h;
        return c / (p.Size * Math.Sqrt(Math.Max(q, low)));
    }

    static Plane Shrink(Plane a, int w, int h)
    {
        if (w == a.W && h == a.H) return new Plane { W = w, H = h, A = (float[])a.A.Clone() };
        // Every new pixel is the mean of what it covers, split fairly at the borders.
        var wide = new float[w * a.H];
        for (int x = 0; x < w; x++)
        {
            double from = (double)x * a.W / w, to = (double)(x + 1) * a.W / w;
            int f = (int)from, t = Math.Min(a.W, (int)Math.Ceiling(to));
            for (int i = f; i < t; i++)
            {
                float part = (float)((Math.Min(to, i + 1) - Math.Max(from, i)) / (to - from));
                for (int y = 0; y < a.H; y++) wide[y * w + x] += a.A[y * a.W + i] * part;
            }
        }
        var r = new float[w * h];
        for (int y = 0; y < h; y++)
        {
            double from = (double)y * a.H / h, to = (double)(y + 1) * a.H / h;
            int f = (int)from, t = Math.Min(a.H, (int)Math.Ceiling(to));
            for (int j = f; j < t; j++)
            {
                float part = (float)((Math.Min(to, j + 1) - Math.Max(from, j)) / (to - from));
                for (int x = 0; x < w; x++) r[y * w + x] += wide[j * w + x] * part;
            }
        }
        return new Plane { W = w, H = h, A = r };
    }

    /// <summary>Only the drawing is left: light, colour and fog don't count.</summary>
    static Plane Even(Plane a)
    {
        var mean = Blur(a.A, a.W, a.H, R);
        var d = new float[a.A.Length];
        for (int i = 0; i < d.Length; i++) d[i] = a.A[i] - mean[i];
        var sq = new float[d.Length];
        for (int i = 0; i < d.Length; i++) sq[i] = d[i] * d[i];
        var spread = Blur(sq, a.W, a.H, 2 * R);
        for (int i = 0; i < d.Length; i++) d[i] = Math.Clamp(d[i] / MathF.Sqrt(spread[i] + 9), -2f, 2f);
        return new Plane { W = a.W, H = a.H, A = d };
    }

    static float[] Blur(float[] a, int w, int h, int r)
    {
        var t = new float[a.Length];
        var o = new float[a.Length];
        float n = 2 * r + 1;
        for (int y = 0; y < h; y++)
        {
            int row = y * w;
            double sum = 0;
            for (int i = -r; i <= r; i++) sum += a[row + Math.Clamp(i, 0, w - 1)];
            for (int x = 0; x < w; x++) { t[row + x] = (float)(sum / n); sum += a[row + Math.Min(w - 1, x + r + 1)] - a[row + Math.Max(0, x - r)]; }
        }
        var col = new double[w];
        for (int i = -r; i <= r; i++) { int row = Math.Clamp(i, 0, h - 1) * w; for (int x = 0; x < w; x++) col[x] += t[row + x]; }
        for (int y = 0; y < h; y++)
        {
            int row = y * w, add = Math.Min(h - 1, y + r + 1) * w, off = Math.Max(0, y - r) * w;
            for (int x = 0; x < w; x++) { o[row + x] = (float)(col[x] / n); col[x] += t[add + x] - t[off + x]; }
        }
        return o;
    }

    static void Spectrum(Level l)
    {
        int n = 512;
        while (n < l.Plain.W * 3 / 2) n *= 2;
        l.N = n;
        // Both at once again: two real pictures make one complex one.
        var re = new float[n * n];
        var im = new float[n * n];
        for (int y = 0; y < l.Plain.H; y++) for (int x = 0; x < l.Plain.W; x++) { float v = l.Plain.At(x, y); re[y * n + x] = v; im[y * n + x] = v * v; }
        Fft.Go(re, im, n, false);
        (l.Re, l.Im, l.Re2, l.Im2) = (new float[n * n], new float[n * n], new float[n * n], new float[n * n]);
        for (int y = 0; y < n; y++)
            for (int x = 0; x < n; x++)
            {
                int i = y * n + x, j = ((n - y) & (n - 1)) * n + ((n - x) & (n - 1));
                (l.Re[i], l.Im[i], l.Re2[i], l.Im2[i]) = ((re[i] + re[j]) / 2, (im[i] - im[j]) / 2, (im[i] + im[j]) / 2, (re[j] - re[i]) / 2);
            }
    }

    // ---------- the screen ----------

    /// <summary>The part of the game's window the picture fills: always 16:9, black beside it on other screens.</summary>
    public static System.Drawing.Rectangle Wide(System.Drawing.Rectangle a)
    {
        int w = Math.Min(a.Width, a.Height * 16 / 9), h = Math.Min(a.Height, a.Width * 9 / 16);
        return new(a.Left + (a.Width - w) / 2, a.Top + (a.Height - h) / 2, w, h);
    }

    /// <summary>A part of the screen, made small by Windows itself, in shades of grey.</summary>
    public static byte[]? Shot(System.Drawing.Rectangle part, int w, int h) => Colours(part, w, h) is { } px ? Grey(px, w * h) : null;

    /// <summary>The same in colour: blue, green, red and an empty byte for each pixel.</summary>
    public static byte[]? Colours(System.Drawing.Rectangle part, int w, int h)
    {
        IntPtr screen = GetDC(IntPtr.Zero), mem = CreateCompatibleDC(screen), bits, dib = IntPtr.Zero, old = IntPtr.Zero;
        try
        {
            var head = new BitmapInfo { Size = 40, Width = w, Height = -h, Planes = 1, Bits = 32 };
            dib = CreateDIBSection(screen, ref head, 0, out bits, IntPtr.Zero, 0);
            if (dib == IntPtr.Zero) return null;
            old = SelectObject(mem, dib);
            SetStretchBltMode(mem, 4 /* HALFTONE */);
            if (!StretchBlt(mem, 0, 0, w, h, screen, part.Left, part.Top, part.Width, part.Height, 0x00CC0020)) return null;
            GdiFlush();
            var px = new byte[w * h * 4];
            Marshal.Copy(bits, px, 0, px.Length);
            return px;
        }
        finally
        {
            if (old != IntPtr.Zero) SelectObject(mem, old);
            if (dib != IntPtr.Zero) DeleteObject(dib);
            DeleteDC(mem);
            ReleaseDC(IntPtr.Zero, screen);
        }
    }

    public static byte[] Grey(byte[] bgra, int n)
    {
        var g = new byte[n];
        for (int i = 0; i < n; i++) g[i] = (byte)((bgra[4 * i] * 29 + bgra[4 * i + 1] * 150 + bgra[4 * i + 2] * 77) >> 8);
        return g;
    }

    /// <summary>How much two small pictures are alike, −1…1, whatever their brightness.</summary>
    public static double Alike(byte[] a, byte[] b)
    {
        if (a.Length != b.Length || a.Length == 0) return 0;
        double ma = a.Average(x => (double)x), mb = b.Average(x => (double)x), ab = 0, aa = 0, bb = 0;
        for (int i = 0; i < a.Length; i++) { double x = a[i] - ma, y = b[i] - mb; ab += x * y; aa += x * x; bb += y * y; }
        return aa < 1 || bb < 1 ? 0 : ab / Math.Sqrt(aa * bb);
    }

    [StructLayout(LayoutKind.Sequential)]
    struct BitmapInfo { public int Size, Width, Height; public short Planes, Bits; public int Compression, SizeImage, X, Y, Used, Important, Colour; }
    [DllImport("user32.dll")] static extern IntPtr GetDC(IntPtr h);
    [DllImport("user32.dll")] static extern int ReleaseDC(IntPtr h, IntPtr dc);
    [DllImport("gdi32.dll")] static extern IntPtr CreateCompatibleDC(IntPtr dc);
    [DllImport("gdi32.dll")] static extern bool DeleteDC(IntPtr dc);
    [DllImport("gdi32.dll")] static extern IntPtr SelectObject(IntPtr dc, IntPtr o);
    [DllImport("gdi32.dll")] static extern bool DeleteObject(IntPtr o);
    [DllImport("gdi32.dll")] static extern int SetStretchBltMode(IntPtr dc, int mode);
    [DllImport("gdi32.dll")] static extern bool GdiFlush();
    [DllImport("gdi32.dll")] static extern IntPtr CreateDIBSection(IntPtr dc, ref BitmapInfo info, uint use, out IntPtr bits, IntPtr section, uint offset);
    [DllImport("gdi32.dll")] static extern bool StretchBlt(IntPtr to, int x, int y, int w, int h, IntPtr from, int fx, int fy, int fw, int fh, uint how);
}

/// <summary>A plain two-dimensional Fourier transform, for squares whose side is a power of two.</summary>
static class Fft
{
    static readonly System.Collections.Concurrent.ConcurrentDictionary<int, (float[] C, float[] S, int[] Rev)> Tables = new();

    static (float[] C, float[] S, int[] Rev) Table(int n) => Tables.GetOrAdd(n, k =>
    {
        var (c, s, rev) = (new float[k / 2], new float[k / 2], new int[k]);
        for (int i = 0; i < k / 2; i++) (s[i], c[i]) = MathF.SinCos(-2 * MathF.PI * i / k);
        int bits = System.Numerics.BitOperations.Log2((uint)k);
        for (int i = 0; i < k; i++) for (int b = 0; b < bits; b++) if ((i >> b & 1) != 0) rev[i] |= 1 << (bits - 1 - b);
        return (c, s, rev);
    });

    public static void Go(float[] re, float[] im, int n, bool back)
    {
        if (back) (re, im) = (im, re); // the way back is the same way with the parts swapped
        for (int pass = 0; pass < 2; pass++)
        {
            // All rows at once, a column of numbers at a time: that's what the processor is quick at.
            Columns(re, im, n);
            Turn(re, n);
            Turn(im, n);
        }
        if (back) { float k = 1f / n / n; for (int i = 0; i < re.Length; i++) { re[i] *= k; im[i] *= k; } }
    }

    static void Columns(float[] re, float[] im, int n)
    {
        var (c, s, rev) = Table(n);
        var line = new float[n];
        for (int i = 0; i < n; i++)
        {
            int j = rev[i];
            if (j <= i) continue;
            foreach (var a in new[] { re, im })
            {
                Array.Copy(a, i * n, line, 0, n);
                Array.Copy(a, j * n, a, i * n, n);
                Array.Copy(line, 0, a, j * n, n);
            }
        }
        int step = System.Numerics.Vector<float>.Count;
        for (int half = 1; half < n; half *= 2)
            for (int k = 0; k < half; k++)
            {
                float wr = c[k * (n / 2 / half)], wi = s[k * (n / 2 / half)];
                var (vr, vi) = (new System.Numerics.Vector<float>(wr), new System.Numerics.Vector<float>(wi));
                for (int top = k; top < n; top += 2 * half)
                {
                    int a = top * n, b = (top + half) * n;
                    for (int x = 0; x < n; x += step)
                    {
                        System.Numerics.Vector<float> br = new(re, b + x), bi = new(im, b + x), ar = new(re, a + x), ai = new(im, a + x);
                        var tr = br * vr - bi * vi;
                        var ti = br * vi + bi * vr;
                        (ar - tr).CopyTo(re, b + x); (ai - ti).CopyTo(im, b + x);
                        (ar + tr).CopyTo(re, a + x); (ai + ti).CopyTo(im, a + x);
                    }
                }
            }
    }

    static void Turn(float[] a, int n)
    {
        const int B = 32;
        for (int y0 = 0; y0 < n; y0 += B)
            for (int x0 = y0; x0 < n; x0 += B)
                for (int y = y0; y < y0 + B; y++)
                    for (int x = x0 == y0 ? y + 1 : x0; x < x0 + B; x++)
                        (a[y * n + x], a[x * n + y]) = (a[x * n + y], a[y * n + x]);
    }
}
