using System.Windows;
using System.Windows.Controls;

namespace Vitrio;

/// <summary>The games as pictures: the first one large with four next to it, and the rest in rows of three under them (of two in a narrow window).</summary>
public sealed class GameWall : Panel
{
    const double Gap = 12, Tall = 212, Low = 180, Big = 1.7;

    protected override Size MeasureOverride(Size room)
    {
        double w = double.IsInfinity(room.Width) ? 1000 : room.Width;
        var spots = Spots(w, InternalChildren.Count);
        for (int i = 0; i < spots.Length; i++) InternalChildren[i].Measure(spots[i].Size);
        return new(w, spots.Length == 0 ? 0 : spots.Max(s => s.Bottom));
    }

    protected override Size ArrangeOverride(Size size)
    {
        var spots = Spots(size.Width, InternalChildren.Count);
        for (int i = 0; i < spots.Length; i++) InternalChildren[i].Arrange(spots[i]);
        return size;
    }

    internal static Rect[] Spots(double w, int n)
    {
        var spots = new Rect[n];
        if (n == 0) return spots;
        bool narrow = w < 760;
        double unit = Math.Max(1, narrow ? (w - Gap) / 2 : (w - 2 * Gap) / (Big + 2)), top;
        int i = 1;
        if (narrow)
        {
            spots[0] = new(0, 0, w, Tall * 1.4);
            top = Tall * 1.4 + Gap;
        }
        else
        {
            // Two or three games: one column next to the large one, as wide as what's left.
            int side = n <= 3 ? 1 : 2;
            double big = Big * unit, one = side == 1 ? w - big - Gap : unit;
            bool two = n > 1 + side; // a second row next to it
            double high = n == 1 ? 2 * Tall + Gap : two ? 2 * Tall + Gap : Tall * 1.5;
            spots[0] = new(0, 0, n == 1 ? w : big, high);
            for (; i < n && i <= 2 * side; i++)
                spots[i] = new(big + Gap + (i - 1) % side * (one + Gap), (i - 1) / side * (Tall + Gap), one, two ? Tall : high);
            top = high + Gap;
        }
        int cols = narrow ? 2 : 3;
        double each = Math.Max(1, (w - (cols - 1) * Gap) / cols);
        for (int k = 0; i < n; i++, k++) spots[i] = new(k % cols * (each + Gap), top + k / cols * (Low + Gap), each, Low);
        return spots;
    }
}
