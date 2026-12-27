using System.IO;
using System.Runtime.InteropServices;

namespace Vitrio;

/// <summary>
/// Records what the player says, only while they hold the key (or until they press the button again). Kept in memory,
/// never on disk, and the microphone is closed the moment it ends.
/// </summary>
public sealed class Mic
{
    const int Rate = 16000, Piece = Rate / 10; // a tenth of a second at a time
    public static readonly TimeSpan Longest = TimeSpan.FromSeconds(20);

    volatile bool _stop;
    double _level;
    /// <summary>How loud it is right now, 0…1.</summary>
    public double Level => Volatile.Read(ref _level);
    /// <summary>The recording as a WAV file; null when there was nothing to hear. Fails with a readable reason.</summary>
    public Task<byte[]?> Sound { get; }

    /// <param name="held">Asked ten times a second: false ends it.</param>
    /// <param name="pause">Ends by itself after a short silence (for the button, which nobody holds).</param>
    public Mic(Func<bool> held, bool pause)
    {
        var done = new TaskCompletionSource<byte[]?>(TaskCreationOptions.RunContinuationsAsynchronously);
        Sound = done.Task;
        new Thread(() => { try { done.SetResult(Record(held, pause)); } catch (Exception e) { done.SetException(e); } }) { IsBackground = true, Name = "microphone" }.Start();
    }

    public void Stop() => _stop = true;

    byte[]? Record(Func<bool> held, bool pause)
    {
        // Test runs only: a file stands in for the microphone, which stays closed.
        if (Environment.GetEnvironmentVariable("VITRIO_MIC") is { Length: > 0 } file)
        {
            var c = System.Diagnostics.Stopwatch.StartNew();
            while (!_stop && held() && c.Elapsed.TotalSeconds < 1.5) { Volatile.Write(ref _level, 0.5); Thread.Sleep(50); }
            return File.ReadAllBytes(file);
        }

        var format = new WAVEFORMATEX { Tag = 1, Channels = 1, Rate = Rate, BytesPerSecond = Rate * 2, Align = 2, Bits = 16 };
        using var ready = new AutoResetEvent(false);
        int error = waveInOpen(out IntPtr mic, -1 /* the one Windows uses */, ref format, ready.SafeWaitHandle.DangerousGetHandle(), IntPtr.Zero, 0x50000 /* CALLBACK_EVENT */);
        if (error != 0) throw new InvalidOperationException(error is 2 or 6 ? Tr("ما لقيت مايك موصول.") : Tr("ما قدرت افتح المايك. تأكد من إعدادات ويندوز ← الخصوصية ← الميكروفون."));
        int head = Marshal.SizeOf<WAVEHDR>(), flags = (int)Marshal.OffsetOf<WAVEHDR>(nameof(WAVEHDR.Flags)), used = (int)Marshal.OffsetOf<WAVEHDR>(nameof(WAVEHDR.Recorded));
        var buffers = new IntPtr[5];
        var sound = new MemoryStream();
        double loudest = 0;
        try
        {
            for (int i = 0; i < buffers.Length; i++)
            {
                buffers[i] = Marshal.AllocHGlobal(head + Piece * 2);
                Marshal.StructureToPtr(new WAVEHDR { Data = buffers[i] + head, Length = Piece * 2 }, buffers[i], false);
                waveInPrepareHeader(mic, buffers[i], head);
                waveInAddBuffer(mic, buffers[i], head);
            }
            waveInStart(mic);
            var clock = System.Diagnostics.Stopwatch.StartNew();
            double spoke = -1;
            var piece = new byte[Piece * 2];
            void Take(IntPtr b)
            {
                int n = Math.Min(Marshal.ReadInt32(b + used), piece.Length);
                if (n <= 0) return;
                Marshal.Copy(b + head, piece, 0, n);
                sound.Write(piece, 0, n);
                double sum = 0;
                for (int i = 0; i + 1 < n; i += 2) { double v = BitConverter.ToInt16(piece, i) / 32768.0; sum += v * v; }
                double level = Math.Min(1, Math.Sqrt(sum / (n / 2)) * 6);
                Volatile.Write(ref _level, level);
                loudest = Math.Max(loudest, level);
                if (level > 0.12) spoke = clock.Elapsed.TotalSeconds;
            }
            for (int next = 0; ;)
            {
                ready.WaitOne(150);
                // They come back in the order they went in.
                while ((Marshal.ReadInt32(buffers[next] + flags) & 1 /* WHDR_DONE */) != 0)
                {
                    Take(buffers[next]);
                    Marshal.WriteInt32(buffers[next] + used, 0); // or its old sound would count twice at the end
                    waveInAddBuffer(mic, buffers[next], head);
                    next = (next + 1) % buffers.Length;
                }
                double now = clock.Elapsed.TotalSeconds;
                if (!_stop && held() && now < Longest.TotalSeconds && !(pause && (spoke >= 0 && now - spoke > 1.4 || spoke < 0 && now > 6))) continue;
                // What's in the half-full ones belongs to the last word.
                waveInReset(mic);
                for (int i = 0; i < buffers.Length; i++) Take(buffers[(next + i) % buffers.Length]);
                break;
            }
        }
        finally
        {
            waveInReset(mic);
            foreach (var b in buffers.Where(b => b != IntPtr.Zero)) { waveInUnprepareHeader(mic, b, head); Marshal.FreeHGlobal(b); }
            waveInClose(mic);
            Volatile.Write(ref _level, 0);
        }
        return sound.Length < Rate * 2 * 0.4 || loudest < 0.02 ? null : Wav(sound.ToArray());
    }

    /// <summary>The samples with the header a WAV file starts with.</summary>
    public static byte[] Wav(byte[] samples)
    {
        var ms = new MemoryStream();
        using var w = new BinaryWriter(ms);
        w.Write("RIFF"u8); w.Write(36 + samples.Length); w.Write("WAVEfmt "u8); w.Write(16); w.Write((short)1); w.Write((short)1);
        w.Write(Rate); w.Write(Rate * 2); w.Write((short)2); w.Write((short)16); w.Write("data"u8); w.Write(samples.Length); w.Write(samples);
        w.Flush();
        return ms.ToArray();
    }

    /// <summary>Whether Windows has a microphone at all. Asks only, opens nothing.</summary>
    public static bool Exists => waveInGetNumDevs() > 0;

    [StructLayout(LayoutKind.Sequential, Pack = 2)] struct WAVEFORMATEX { public short Tag, Channels; public int Rate, BytesPerSecond; public short Align, Bits, Extra; }
    [StructLayout(LayoutKind.Sequential)] struct WAVEHDR { public IntPtr Data; public int Length, Recorded; public IntPtr User; public int Flags, Loops; public IntPtr Next, Reserved; }
    [DllImport("winmm.dll")] static extern int waveInGetNumDevs();
    [DllImport("winmm.dll")] static extern int waveInOpen(out IntPtr mic, int device, ref WAVEFORMATEX format, IntPtr callback, IntPtr instance, int flags);
    [DllImport("winmm.dll")] static extern int waveInPrepareHeader(IntPtr mic, IntPtr header, int size);
    [DllImport("winmm.dll")] static extern int waveInUnprepareHeader(IntPtr mic, IntPtr header, int size);
    [DllImport("winmm.dll")] static extern int waveInAddBuffer(IntPtr mic, IntPtr header, int size);
    [DllImport("winmm.dll")] static extern int waveInStart(IntPtr mic);
    [DllImport("winmm.dll")] static extern int waveInReset(IntPtr mic);
    [DllImport("winmm.dll")] static extern int waveInClose(IntPtr mic);
}
