using System.Drawing;
using System.Drawing.Imaging;
using System.IO;
using System.Runtime.InteropServices;

namespace Vitrio;

/// <summary>
/// Reads the English words in a picture with the text recognition that's built into Windows: on this PC, without the
/// internet and without the graphics card. Called directly, because the usual way would make the program 20 MB bigger.
/// </summary>
public static unsafe class ScreenText
{
    static readonly HashSet<string> _none = new();

    /// <summary>The lines of text in the picture, English and, where Windows can read it, Arabic; empty when it can't. Not for the window's own thread.</summary>
    public static List<string> Read(byte[] picture)
    {
        lock (_none) return Read(picture, "en-US").Concat(Read(picture, "ar-SA").Where(l => l.Any(c => c is >= '\u0620' and <= '\u064a'))).ToList();
    }

    static List<string> Read(byte[] picture, string tongue)
    {
        if (_none.Contains(tongue)) return new();
        try
        {
            using var ms = new MemoryStream(picture);
            using var bmp = new Bitmap(ms);
            return Lines(bmp, tongue);
        }
        catch (Exception e) when (e is COMException or DllNotFoundException or EntryPointNotFoundException or ArgumentException) { if (e is not ArgumentException) _none.Add(tongue); App.Note(e); return new(); }
    }

    static List<string> Lines(Bitmap bmp, string tongue)
    {
        IntPtr engines = 0, languages = 0, language = 0, engine = 0, bitmaps = 0, buffers = 0, buffer = 0, bytes = 0, soft = 0, work = 0, info = 0, result = 0, lines = 0;
        try
        {
            engines = Factory("Windows.Media.Ocr.OcrEngine", new("5BFFA85A-3384-3540-9940-699120D428A8"));
            languages = Factory("Windows.Globalization.Language", new("9B0252AC-0C27-44F8-B792-9793FB66C63E"));
            using (var en = new Str(tongue)) Check(((delegate* unmanaged<IntPtr, IntPtr, IntPtr*, int>)Slot(languages, 6))(languages, en.H, &language));
            Check(((delegate* unmanaged<IntPtr, IntPtr, IntPtr*, int>)Slot(engines, 9))(engines, language, &engine));
            if (engine == 0) { _none.Add(tongue); return new(); } // Windows here can't read that language

            var area = new Rectangle(0, 0, bmp.Width, bmp.Height);
            int size = bmp.Width * bmp.Height * 4;
            buffers = Factory("Windows.Storage.Streams.Buffer", new("71AF914D-C10F-484B-BC50-14BC623B3A27"));
            Check(((delegate* unmanaged<IntPtr, uint, IntPtr*, int>)Slot(buffers, 6))(buffers, (uint)size, &buffer));
            Check(((delegate* unmanaged<IntPtr, uint, int>)Slot(buffer, 8))(buffer, (uint)size));
            Check(Marshal.QueryInterface(buffer, new Guid("905A0FEF-BC53-11DF-8C49-001E4FC686DA"), out bytes));
            byte* to;
            Check(((delegate* unmanaged<IntPtr, byte**, int>)Slot(bytes, 3))(bytes, &to));
            var data = bmp.LockBits(area, ImageLockMode.ReadOnly, PixelFormat.Format32bppRgb);
            try { for (int y = 0; y < bmp.Height; y++) Buffer.MemoryCopy((byte*)data.Scan0 + y * data.Stride, to + y * bmp.Width * 4, bmp.Width * 4, bmp.Width * 4); }
            finally { bmp.UnlockBits(data); }
            bitmaps = Factory("Windows.Graphics.Imaging.SoftwareBitmap", new("DF0385DB-672F-4A9D-806E-C2442F343E86"));
            Check(((delegate* unmanaged<IntPtr, IntPtr, int, int, int, IntPtr*, int>)Slot(bitmaps, 9))(bitmaps, buffer, 87 /* Bgra8 */, bmp.Width, bmp.Height, &soft));

            Check(((delegate* unmanaged<IntPtr, IntPtr, IntPtr*, int>)Slot(engine, 6))(engine, soft, &work));
            Check(Marshal.QueryInterface(work, new Guid("00000036-0000-0000-C000-000000000046"), out info));
            int state = 0;
            for (int i = 0; i < 1000 && state == 0; i++) { Check(((delegate* unmanaged<IntPtr, int*, int>)Slot(info, 7))(info, &state)); if (state == 0) Thread.Sleep(10); }
            if (state != 1) return new();
            Check(((delegate* unmanaged<IntPtr, IntPtr*, int>)Slot(work, 8))(work, &result));
            Check(((delegate* unmanaged<IntPtr, IntPtr*, int>)Slot(result, 6))(result, &lines));
            uint count;
            Check(((delegate* unmanaged<IntPtr, uint*, int>)Slot(lines, 7))(lines, &count));
            var all = new List<string>();
            for (uint i = 0; i < count && i < 200; i++)
            {
                IntPtr line = 0, text = 0;
                Check(((delegate* unmanaged<IntPtr, uint, IntPtr*, int>)Slot(lines, 6))(lines, i, &line));
                try { Check(((delegate* unmanaged<IntPtr, IntPtr*, int>)Slot(line, 7))(line, &text)); all.Add(tongue == "ar-SA" ? Turned(Said(text)) : Said(text)); }
                finally { WindowsDeleteString(text); Marshal.Release(line); }
            }
            return all;
        }
        finally { foreach (var p in new[] { lines, result, info, work, soft, bytes, buffer, buffers, bitmaps, engine, language, languages, engines }) if (p != 0) Marshal.Release(p); }
    }

    /// <summary>Windows gives the words of an Arabic line from left to right as they stand on the screen, so the last one comes first.</summary>
    internal static string Turned(string line) => line.Any(c => c is >= '\u0620' and <= '\u064a') ? string.Join(' ', line.Split(' ', StringSplitOptions.RemoveEmptyEntries).Reverse()) : line;

    static void* Slot(IntPtr thing, int n) => (*(void***)thing)[n];
    static void Check(int hr) { if (hr < 0) throw new COMException("text recognition", hr); }

    static IntPtr Factory(string name, Guid id)
    {
        using var s = new Str(name);
        Check(RoGetActivationFactory(s.H, id, out var f));
        return f;
    }

    readonly struct Str : IDisposable
    {
        public readonly IntPtr H;
        public Str(string s) { Check(WindowsCreateString(s, s.Length, out H)); }
        public void Dispose() => WindowsDeleteString(H);
    }

    static string Said(IntPtr h) { char* c = WindowsGetStringRawBuffer(h, out uint n); return new string(c, 0, (int)n); }

    [DllImport("combase.dll")] static extern int RoGetActivationFactory(IntPtr name, in Guid id, out IntPtr factory);
    [DllImport("combase.dll", CharSet = CharSet.Unicode)] static extern int WindowsCreateString(string s, int length, out IntPtr h);
    [DllImport("combase.dll")] static extern int WindowsDeleteString(IntPtr h);
    [DllImport("combase.dll")] static extern char* WindowsGetStringRawBuffer(IntPtr h, out uint length);
}
