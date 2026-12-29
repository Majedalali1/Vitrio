using System.IO;

namespace Vitrio;

/// <summary>
/// Follows a fight by the bars on the screen: the player's health and stamina in the upper left corner and the boss's health
/// at the bottom. Two narrow strips of the picture, compared by colour on this PC; nothing is sent, nothing is read from the game.
/// It finds the bars by itself (their length grows with the level) and says what just happened in one word.
/// </summary>
public sealed class FightEye
{
    /// <summary>The two strips on a screen 1920 wide.</summary>
    public static readonly System.Drawing.Rectangle Upper = new(40, 25, 720, 85), Lower = new(400, 815, 1120, 95);

    int _x, _red, _green, _seen; // where the bars start, and their rows
    int _bossX, _bossY, _bossSeen;
    double _hpFull, _stFull, _bossFull;
    double _hp = -1, _st = -1, _boss = -1;
    int _gone, _dead, _bossGone;
    double _before; // how healthy it was a moment before the end
    DateTime _hard;
    DateTime _lastHurt, _lastWord, _bossHit, _unseen = DateTime.MinValue;
    readonly Dictionary<string, DateTime> _said = new();
    bool _half, _almost, _died;

    public bool Found => _seen >= 2;
    public double Health => _hpFull > 0 ? Math.Clamp(_hp / _hpFull, 0, 1) : 1;
    public double Stamina => _stFull > 0 ? Math.Clamp(_st / _stFull, 0, 1) : 1;
    public double? Boss => _bossSeen >= 2 && _bossFull > 0 ? Math.Clamp(_boss / _bossFull, 0, 1) : null;
    public bool Fighting(DateTime now) => Boss != null || now - _lastHurt < TimeSpan.FromSeconds(15);

    static bool Red(byte[] p, int i) => p[i + 2] > 55 && p[i + 2] > p[i + 1] * 1.9 && p[i + 2] > p[i] * 1.9;
    static bool Green(byte[] p, int i) => p[i + 1] > 42 && p[i + 1] > p[i + 2] * 1.18 && p[i + 1] > p[i] * 1.25;

    static bool Gold(byte[] p, int i) => p[i + 2] > 84 && p[i + 2] >= p[i + 1] - 2 && p[i + 2] > p[i] * 1.12;

    /// <summary>The bright end of a filled bar is neither red nor green; it belongs to it all the same.</summary>
    const int Tip = 13;

    /// <summary>
    /// How long a bar is when it's full: the golden line under it goes all the way. Behind it can be something golden too, so only
    /// a length seen a few times counts, and the shortest one wins.
    /// </summary>
    sealed class Frame
    {
        double _seen;
        int _times;
        public double Length { get; private set; }

        public void Look(byte[] p, int w, int h, int x, int y, double fill, int most)
        {
            int best = 0;
            for (int r = y + 3; r <= Math.Min(h - 1, y + 9); r++) best = Math.Max(best, Line(p, w, x, y, r, x + (int)fill + 8));
            if (best < Math.Max(60, fill - 6) || best > most) return;
            _times = Math.Abs(best - _seen) <= 3 ? _times + 1 : 1;
            _seen = best;
            if (_times >= 3 && (Length == 0 || best < Length - 3)) Length = best;
        }

        /// <summary>A golden line, not a golden tree behind it: over the empty part of the bar it's dark, past its end it isn't.</summary>
        static int Line(byte[] p, int w, int x, int bar, int row, int filled)
        {
            int end = x, miss = 0;
            for (int i = x; i < w; i++)
            {
                if (Gold(p, (row * w + i) * 4) && (i < filled || !Bright(p, (row * w + i) * 4, (bar * w + i) * 4))) { end = i + 1; miss = 0; }
                else if (++miss > 3) break;
            }
            return end - x;
        }

        static bool Bright(byte[] p, int line, int bar) => p[bar] + p[bar + 1] + p[bar + 2] > (p[line] + p[line + 1] + p[line + 2]) * 0.72;

        /// <summary>It grew with the level.</summary>
        public void AtLeast(double fill) { if (fill > Length + 4 && Length > 0) (Length, _times) = (0, 0); }
    }

    readonly Frame _hpLine = new(), _stLine = new();
    Frame _bossLine = new();

    /// <summary>How far the colour goes on from here, a few odd pixels allowed.</summary>
    static int Run(byte[] p, int w, int x, int y, Func<byte[], int, bool> is_)
    {
        int end = x, miss = 0;
        for (int i = x; i < w; i++) { if (is_(p, (y * w + i) * 4)) { end = i + 1; miss = 0; } else if (++miss > 3) break; }
        return end - x;
    }

    /// <summary>The bar of a colour that starts between two places: a stripe of a few rows with the same beginning and end.</summary>
    static (int X, int Y, int Length)? Bar(byte[] p, int w, int h, int from, int to, int least, Func<byte[], int, bool> is_)
    {
        (int X, int Y, int Length)? best = null;
        int rows = 0, bx = 0, bl = 0, top = 0;
        for (int y = 0; y <= h; y++)
        {
            int x = from, len = 0;
            if (y < h)
            {
                while (x < to && !is_(p, (y * w + x) * 4)) x++;
                if (x < to) len = Run(p, w, x, y, is_);
            }
            if (rows > 0 && len >= least && Math.Abs(x - bx) <= 5 && Math.Abs(len - bl) <= 10) { rows++; continue; }
            // A bar is thin; a red wall behind it isn't.
            if (rows is >= 3 and <= 16 && (best == null || bl > best.Value.Length)) best = (bx, top + rows / 2, bl);
            (rows, bx, bl, top) = len >= least ? (1, x, len, y) : (0, 0, 0, 0);
        }
        return best;
    }

    int Length(byte[] p, int w, int x, int y, Func<byte[], int, bool> is_)
    {
        // The middle of three rows: one with a shine on it doesn't count.
        var all = new int[3];
        for (int k = 0; k < 3; k++)
        {
            int at = Math.Max(0, x - 4);
            while (at < x + 7 && !is_(p, ((y - 1 + k) * w + at) * 4)) at++;
            all[k] = at >= x + 7 ? 0 : Run(p, w, at, y - 1 + k, is_);
        }
        Array.Sort(all);
        return all[1];
    }

    /// <summary>One look at the two strips; what V has to say about it, or null.</summary>
    public string? Take(byte[] upper, byte[] lower, DateTime now)
    {
        int w = Upper.Width, h = Upper.Height;
        if (!Found)
        {
            var red = Bar(upper, w, h, 20, 190, 10, Red);
            var green = Bar(upper, w, h, 20, 190, 50, Green);
            if (red is { } r && green is { } g && Math.Abs(r.X - g.X) <= 7 && g.Y - r.Y is >= 10 and <= 46)
            {
                _seen = _seen > 0 && Math.Abs(_x - r.X) <= 3 && Math.Abs(_red - r.Y) <= 2 && Math.Abs(_green - g.Y) <= 2 ? _seen + 1 : 1;
                (_x, _red, _green) = (r.X, r.Y, g.Y);
                (_hp, _st) = (r.Length, g.Length);
                (_hp, _st) = (_hp + Tip, _st + Tip);
                Full(upper, w, h);
            }
            else _seen = 0;
            return null;
        }
        double hp = Length(upper, w, _x, _red, Red), st = Length(upper, w, _x, _green, Green), hpWas = _hp, stWas = _st;
        if (hp > 0) hp += Tip;
        if (st > 0) st += Tip;
        if (hp == 0 && st == 0)
        {
            // Hidden by the game, a menu or a cutscene: nothing is known, and nothing is said.
            if (_unseen == DateTime.MinValue) _unseen = now;
            if (now - _unseen > TimeSpan.FromSeconds(90)) (_seen, _unseen) = (0, DateTime.MinValue);
            if (++_gone > 6) { _bossSeen = 0; _boss = -1; }
            return null;
        }
        bool back = _gone > 6;
        (_gone, _unseen) = (0, DateTime.MinValue);
        (_hp, _st) = (hp, st);
        Full(upper, w, h);

        // Dead: the red is gone and stays gone while the rest is still there.
        if (hp == 0) { if (++_dead == 3 && !_died) { _died = true; bool sudden = _before > 0.6 && _bossSeen < 2; (_bossSeen, _boss) = (0, -1); return Say(sudden ? "sudden" : "died", now, 0, 0); } return null; }
        _dead = 0;
        _before = Health;
        if (Health > 0.5) _died = false;

        string? boss = Foe(lower, now);
        if (boss != null) return boss;
        if (back || hpWas <= 0) return null;

        double lost = (hpWas - hp) / _hpFull;
        if (lost > 0.03) _lastHurt = now;
        if (Health < 0.35 && lost > 0.02) return Say("heal", now, 5, 0.8);
        if (lost > 0.22)
        {
            // Walked right into the next one, without having hit anything in between
            bool again = now - _hard < TimeSpan.FromSeconds(9) && now - _hard > TimeSpan.FromSeconds(1.2) && _bossHit < _hard;
            _hard = now;
            return (again ? Say("again", now, 25, 0.2) : null) ?? Say("hurt", now, 4, 0.2);
        }
        if (Health < 0.35 && Fighting(now)) return Say("heal", now, 9, 2);
        if (lost < -0.15 && Fighting(now)) return Say("healed", now, 12, 2.5);
        if (Fighting(now) && Stamina < 0.08 && stWas >= st) return Say("stamina", now, 11, 2.5);
        if (Boss != null && now - _bossHit < TimeSpan.FromSeconds(1.2)) return Say("hit", now, 9, 3);
        if (Boss != null && Stamina > 0.9 && Health > 0.5 && now - _bossHit > TimeSpan.FromSeconds(7) && now - _lastHurt > TimeSpan.FromSeconds(4)) return Say("go", now, 14, 4);
        return null;
    }

    void Full(byte[] p, int w, int h)
    {
        _hpLine.AtLeast(_hp);
        _stLine.AtLeast(_st);
        _hpLine.Look(p, w, h, _x, _red, _hp, 620);
        _stLine.Look(p, w, h, _x, _green, _st, 620);
        _hpFull = _hpLine.Length > 0 ? Math.Max(_hpLine.Length, _hp) : Math.Max(_hpFull, _hp);
        _stFull = _stLine.Length > 0 ? Math.Max(_stLine.Length, _st) : Math.Max(_stFull, _st);
    }

    string? Foe(byte[] p, DateTime now)
    {
        int w = Lower.Width, h = Lower.Height;
        if (_bossSeen < 2)
        {
            // Always at the same place: full, or with its golden line all the way under it.
            if (Bar(p, w, h, 30, 130, 24, Red) is { } b && (b.Length >= 640 || Lined(p, w, h, b.X, b.Y)))
            {
                _bossSeen = _bossSeen > 0 && Math.Abs(b.X - _bossX) <= 3 && Math.Abs(b.Y - _bossY) <= 2 ? _bossSeen + 1 : 1;
                (_bossX, _bossY, _boss, _bossFull, _bossGone, _half, _almost, _bossHit) = (b.X, b.Y, b.Length + Tip, 0, 0, false, false, now);
                if (_bossSeen == 1) _bossLine = new();
                BossFull(p, w, h);
                if (_bossSeen == 2) return Say("boss", now, 60, 0);
            }
            else _bossSeen = 0;
            return null;
        }
        double was = _boss, len = Length(p, w, _bossX, _bossY, Red);
        if (len > 0) len += Tip;
        if (len == 0)
        {
            if (++_bossGone < 5) return null;
            bool won = was / _bossFull < 0.12 && _hp > 0;
            (_bossSeen, _boss) = (0, -1);
            return won ? Say("won", now, 5, 0) : null;
        }
        _bossGone = 0;
        _boss = len;
        BossFull(p, w, h);
        if (was - len > 2) _bossHit = now;
        if (!_almost && len / _bossFull < 0.2) { _almost = _half = true; return Say("almost", now, 0, 0.5); }
        if (!_half && len / _bossFull < 0.5) { _half = true; return Say("half", now, 0, 0.5); }
        return null;
    }

    static bool Lined(byte[] p, int w, int h, int x, int y)
    {
        for (int r = y + 3; r <= Math.Min(h - 1, y + 9); r++) if (Run(p, w, x, r, Gold) is > 940 and < 1060) return true; // not longer: then it's something behind it
        return false;
    }

    void BossFull(byte[] p, int w, int h)
    {
        _bossLine.Look(p, w, h, _bossX, _bossY, _boss, w);
        // Every boss's bar is equally long.
        _bossFull = Math.Max(_boss, _bossLine.Length is > 940 and < 1060 ? _bossLine.Length : 995);
    }

    /// <summary>The word, unless it was said just now or something else was.</summary>
    string? Say(string word, DateTime now, double again, double after)
    {
        if (_said.TryGetValue(word, out var last) && now - last < TimeSpan.FromSeconds(again) || now - _lastWord < TimeSpan.FromSeconds(after)) return null;
        _said[word] = _lastWord = now;
        return word;
    }

    public static BuddyMood Feeling(string word) => word switch
    {
        "died" or "sudden" => BuddyMood.Cry, "mad" or "again" or "zoned" => BuddyMood.Angry, "mock" or "joke" => BuddyMood.Laugh, "won" or "healed" => BuddyMood.Happy, "heal" or "hurt" or "stamina" => BuddyMood.Fear, _ => BuddyMood.Fire,
    };

    /// <summary>The boss's name, over his bar.</summary>
    public static readonly System.Drawing.Rectangle Name = new(440, 822, 1040, 44);

    /// <summary>The strips of a saved picture, for checking.</summary>
    public static (byte[] Upper, byte[] Lower) Of(System.Drawing.Bitmap picture)
    {
        byte[] Cut(System.Drawing.Rectangle part)
        {
            double k = picture.Width / 1920.0;
            using var small = new System.Drawing.Bitmap(part.Width, part.Height, System.Drawing.Imaging.PixelFormat.Format32bppRgb);
            using (var g = System.Drawing.Graphics.FromImage(small))
            {
                g.InterpolationMode = System.Drawing.Drawing2D.InterpolationMode.HighQualityBilinear;
                g.DrawImage(picture, new System.Drawing.RectangleF(0, 0, part.Width, part.Height), new System.Drawing.RectangleF((float)(part.X * k), (float)(part.Y * k), (float)(part.Width * k), (float)(part.Height * k)), System.Drawing.GraphicsUnit.Pixel);
            }
            var d = small.LockBits(new(0, 0, part.Width, part.Height), System.Drawing.Imaging.ImageLockMode.ReadOnly, small.PixelFormat);
            var px = new byte[part.Width * part.Height * 4];
            System.Runtime.InteropServices.Marshal.Copy(d.Scan0, px, 0, px.Length);
            small.UnlockBits(d);
            return px;
        }
        return (Cut(Upper), Cut(Lower));
    }

    /// <summary>The strips as they are on the screen now, measured as if it were 1920 wide.</summary>
    public static byte[]? Strip(IntPtr hwnd, System.Drawing.Rectangle part)
    {
        var wide = MapFinder.Wide(GameAssistant.Area(hwnd));
        double k = wide.Width / 1920.0;
        return MapFinder.Colours(new((int)(wide.Left + part.X * k), (int)(wide.Top + part.Y * k), (int)(part.Width * k), (int)(part.Height * k)), part.Width, part.Height);
    }
}
