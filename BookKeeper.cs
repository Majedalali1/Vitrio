using System.Net.Http;

namespace Vitrio;

/// <summary>
/// Gets the books the player asked for, one after the other, whenever it can: it stands still while a game runs, waits
/// for the internet and for the free limit to come back, and goes on where it stopped, also after a restart.
/// </summary>
public static class BookKeeper
{
    static readonly object Gate = new();
    static CancellationTokenSource? _stop;
    static string? _now;
    static string _said = "";
    static bool _running;
    static DateTime _rest;
    static double _speed;
    static int _lost;

    /// <summary>Goes up when there's something new to show.</summary>
    public static int Version { get; private set; }
    /// <summary>The folder of the book it's busy with.</summary>
    public static string? Now => _now;
    /// <summary>What it's doing or waiting for, in a few words.</summary>
    public static string Said => _said;
    /// <summary>Pages put into Arabic a minute, lately.</summary>
    public static double Speed => _speed;

    static void Say(string text) { if (_said != text) { _said = text; Version++; } }

    /// <summary>Called now and then from the program's clock; starts the next piece of work when there is some.</summary>
    public static void Tick(Settings s, Func<bool> game)
    {
        lock (Gate) if (_running || DateTime.UtcNow < _rest || game()) return; else _running = true;
        _ = Task.Run(async () =>
        {
            try { await Work(s, game); }
            catch (Exception e) { App.Note(e); _rest = DateTime.UtcNow.AddMinutes(5); }
            finally { lock (Gate) { _running = false; _now = null; } Version++; }
        });
    }

    public static bool Done(BookInfo i) => i.Fetched && (i.ArabicDone || !GameBook.Arabic);

    /// <summary>Fetching is one step and putting it into Arabic the next; how much of the step is done, 0 to 1.</summary>
    public static (bool Arabic, double Part) Step(BookInfo i) =>
        i.Fetched ? (true, Math.Min(1, i.Cards / (double)Math.Max(1, i.Pages)))
        : i.WikiDone ? (false, i.GuidesDone ? 0.98 : 0.95) // the guides and questions at the end are few
        : (false, i.Expected > 0 ? Math.Min(0.95, i.Pages / (double)i.Expected) : 0);

    static async Task Work(Settings s, Func<bool> game)
    {
        BookPack.Ready();
        var next = GameBook.All().FirstOrDefault(b => b.Info.Wanted && !Done(b.Info));
        if (next == null) { _rest = DateTime.UtcNow.AddSeconds(5); return; }
        var stop = new CancellationTokenSource();
        lock (Gate) { _stop = stop; _now = next.Dir; }
        string doing = "";
        async Task Free()
        {
            while (game()) { Say(Tr("واقف لأنك عم تلعب. بيكمّل لحاله بعدها.")); await Task.Delay(3000, stop.Token); }
            Say(doing);
        }
        try
        {
            if (!next.Info.Fetched)
            {
                Say(doing = Tr("عم ينزّل الصفحات…"));
                await next.Fetch(s, Free, () => { _lost = 0; Version++; }, int.MaxValue, stop.Token);
            }
            if (GameBook.Arabic && next.Info.Fetched && !next.Info.ArabicDone)
            {
                Say(doing = Tr("عم يترجم للعربي…"));
                if (GameAssistant.Key(s) is not { } key) { Pause(TimeSpan.FromMinutes(1), Tr("بدو مفتاح جيميناي ليترجم.")); return; }
                var clock = System.Diagnostics.Stopwatch.StartNew();
                int before = -1;
                await next.Translate(key, Free, () =>
                {
                    if (before < 0) { before = next.Info.Cards; clock.Restart(); }
                    else if (clock.Elapsed.TotalSeconds > 15) _speed = (next.Info.Cards - before) / clock.Elapsed.TotalMinutes;
                    Version++;
                }, int.MaxValue, stop.Token);
            }
            Say("");
        }
        catch (OperationCanceledException) { Say(""); }
        catch (BookPause p) { Pause(p.For, p.Message); }
        catch (Exception e) when (e is HttpRequestException or System.IO.IOException or System.Text.Json.JsonException)
        {
            // Without a connection it asks again soon; a site that's in trouble gets longer and longer rests.
            bool net = await GameAssistant.Online(default);
            if (net) Pause(TimeSpan.FromMinutes(Math.Min(30, 1 << Math.Min(_lost++, 5))), Tr("الموقع ما عم يرد هلق. بيرجع يجرّب لحاله."));
            else Pause(TimeSpan.FromSeconds(30), Tr("النت مقطوع. بيكمّل لحاله لما يرجع."));
        }
        catch (InvalidOperationException e) { Pause(TimeSpan.FromMinutes(10), e.Message); }
        finally { lock (Gate) if (_stop == stop) _stop = null; }
    }

    static void Pause(TimeSpan wait, string why) { _rest = DateTime.UtcNow + wait; Say(why); }

    /// <summary>Go on with this one, now.</summary>
    public static void Want(GameBook book)
    {
        if (GameBook.Open(book.Dir) is not { } b) return; // as it is now, not as it was when it was shown
        b.Info.Wanted = true;
        b.Save();
        _rest = default;
        Version++;
    }

    /// <summary>Stands still until the player says otherwise; what's there stays.</summary>
    public static async Task Leave(string dir)
    {
        lock (Gate) if (_now == dir) _stop?.Cancel();
        for (int i = 0; i < 50 && _now == dir; i++) await Task.Delay(100); // its last page is still being written
        if (GameBook.Open(dir) is { } b) { b.Info.Wanted = false; b.Save(); }
        Version++;
    }

    /// <summary>Takes a game's saved pages off this PC.</summary>
    public static async Task Delete(string dir)
    {
        await Leave(dir);
        GameBook.Open(dir)?.Delete();
        Version++;
    }
}
