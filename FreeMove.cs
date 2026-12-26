using System.Runtime.InteropServices;
using System.Windows;
using System.Windows.Interop;

namespace GameHUD;

/// <summary>
/// WPF stops drawing at every step of a window that's dragged, starts again, and waits for the graphics card both times. With glass,
/// drawn anew at every step, and a card that's busy with something else, the window got stuck under the mouse. While it's only
/// moved and keeps its size none of that is needed: these messages go straight to Windows. WPF hears of the place at the end.
/// </summary>
sealed class FreeMove
{
    delegate nint Proc(nint h, uint m, nint w, nint l, nuint id, nuint data);
    [DllImport("comctl32.dll")] static extern bool SetWindowSubclass(nint h, Proc p, nuint id, nuint data);
    [DllImport("comctl32.dll")] static extern bool RemoveWindowSubclass(nint h, Proc p, nuint id);
    [DllImport("comctl32.dll")] static extern nint DefSubclassProc(nint h, uint m, nint w, nint l);
    [DllImport("user32.dll")] static extern nint DefWindowProcW(nint h, uint m, nint w, nint l);

    [StructLayout(LayoutKind.Sequential)] struct Pos { public nint Window, After; public int X, Y, W, H; public uint Flags; }

    internal const uint Enter = 0x231, Exit = 0x232;
    const uint Changing = 0x46, Changed = 0x47, Gone = 0x82;
    const uint NoSize = 1, NoMove = 2, Frame = 0x20, Show = 0x40, Hide = 0x80;

    readonly Proc _proc;
    bool _dragged, _skipped;
    int _w, _h;
    /// <summary>For the test: as it was without this.</summary>
    internal static bool Off;

    FreeMove() => _proc = Handle;

    public static void On(Window w)
    {
        var me = new FreeMove();
        nint h = new WindowInteropHelper(w).Handle;
        if (!SetWindowSubclass(h, me._proc, 1, 0)) return;
        w.Closed += (_, _) => GC.KeepAlive(me); // as long as the window
    }

    unsafe nint Handle(nint h, uint m, nint w, nint l, nuint id, nuint data)
    {
        switch (m)
        {
            case Enter:
                _dragged = !Off; _skipped = false;
                if (Native.GetWindowRect(h, out var r)) (_w, _h) = (r.Width, r.Height); else _dragged = false;
                break;
            case Changing or Changed when _dragged:
                var p = (Pos*)l;
                bool size = (p->Flags & NoSize) == 0 && (p->W != _w || p->H != _h);
                if (size) { _dragged = _skipped = false; break; } // another size (snapped, another screen): all of it as always from here on
                if ((p->Flags & (NoMove | Frame | Show | Hide)) != 0) break;
                _skipped = true;
                return DefWindowProcW(h, m, w, l);
            case Exit:
                bool tell = _skipped;
                _dragged = _skipped = false;
                nint done = DefSubclassProc(h, m, w, l);
                if (tell && Native.GetWindowRect(h, out var at))
                {
                    // A place that differs is what WPF listens to, so there and back: one point, within one picture.
                    const uint how = NoSize | 4 /* order */ | Native.SWP_NOACTIVATE;
                    Native.SetWindowPos(h, 0, at.Left, at.Top + 1, 0, 0, how);
                    Native.SetWindowPos(h, 0, at.Left, at.Top, 0, 0, how);
                }
                return done;
            case Gone:
                RemoveWindowSubclass(h, _proc, 1);
                break;
        }
        return DefSubclassProc(h, m, w, l);
    }
}
