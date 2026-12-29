using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using System.Windows.Interop;
using System.Windows.Media;
using System.Windows.Threading;

namespace Vitrio;

/// <summary>
/// V beside the player: a small figure over the game that watches along, remembers how far things got, and speaks up
/// when it can help. Exists only while a game is in front and it's switched on. One small picture a minute at most,
/// taken and packed by a thread that lets everything else go first; the thinking happens at Google.
/// </summary>
public sealed class Companion
{
    public static readonly TimeSpan Usual = TimeSpan.FromSeconds(70), Fight = TimeSpan.FromSeconds(45), Quiet = TimeSpan.FromMinutes(5);

    readonly App _host;
    readonly Settings _s;
    BuddyWindow? _win;
    Bubble? _bubble;
    AiChat? _chat;
    Watcher _watcher = new();
    CancellationTokenSource? _cts;
    int _pid;
    IntPtr _hwnd;
    string _game = "", _exe = "";
    DateTime _next, _away = DateTime.MaxValue, _top;
    GameBook? _book;
    /// <summary>"You died" is only there for a few seconds, and reading it costs nothing but a moment of a processor nobody else wants.</summary>
    static readonly TimeSpan Reading = TimeSpan.FromSeconds(5);
    bool _busy, _opening, _paused, _toldBlack, _toldQuota;
    int _still, _dark, _hiddenIn;
    /// <summary>Looked up ahead while the player is still trying: the way past this place, ready for the moment it's needed.</summary>
    (string Place, Task<(string Answer, AiRun Run)> Answer)? _ready;
    byte[]? _last;

    public Companion(App host, Settings s) => (_host, _s) = (host, s);

    /// <summary>The chat of the game it's watching, so the assistant's panel works on the same one.</summary>
    public AiChat? ChatOf(string dir) => _chat?.Dir is { Length: > 0 } d && string.Equals(d, dir, StringComparison.OrdinalIgnoreCase) ? _chat : null;

    /// <summary>Once a second, from the program's own clock.</summary>
    public void Tick(ForegroundInfo fg, bool panelOpen)
    {
        if (fg.IsGame && fg.Pid != _hiddenIn) _hiddenIn = 0; // sent away for that game only
        bool on = _s.AiBuddy && _hiddenIn == 0 && (GameAssistant.HasKey(_s) || _s.AiOffline);
        if (!on || _pid != 0 && fg.IsGame && fg.Pid != _pid) { Leave(); if (!on) return; }
        if (!fg.IsGame || panelOpen)
        {
            // Gone for a moment (Alt+Tab, or its big brother the panel is open): out of the way, but still there.
            if (_win is { IsVisible: true }) { _win.Hide(); _bubble?.Close(); _away = DateTime.UtcNow; }
            if (!panelOpen && _pid != 0 && DateTime.UtcNow - _away > TimeSpan.FromMinutes(3)) Leave();
            return;
        }
        if (_pid == 0) { if (!_opening && !_busy && DateTime.UtcNow >= _next) _ = Come(fg); return; }
        if (_win is not { } win) return;
        if (!win.IsVisible) { win.Place(fg.Monitor); win.Show(); _next = Later(TimeSpan.FromSeconds(12)); Settle(); }
        if (DateTime.UtcNow - _top > TimeSpan.FromSeconds(5)) { _top = DateTime.UtcNow; win.OnTop(); }
        if (!_busy && !_paused && DateTime.UtcNow >= _next) _ = LookNow();
        else if (!_busy && !_paused && _s.AiTalk == "chat" && DateTime.UtcNow - _told > Silence / Hurry) Chatter(win);
        else if (!_busy && !_paused && _s.AiBuddyRoam && _s.AiTalk != "quiet" && DateTime.UtcNow >= _play) Play(win);
    }

    /// <summary>The longest it stays silent when it's told to keep talking.</summary>
    static readonly TimeSpan Silence = TimeSpan.FromSeconds(60);
    DateTime _told = DateTime.UtcNow;
    string _state = "";
    readonly List<string> _tips = new(), _lines = new();
    bool _tipLast;
    static Dictionary<string, string[][]>? _talk;

    /// <summary>How often it looks whether somebody is there again.</summary>
    static readonly TimeSpan Standing = TimeSpan.FromSeconds(30);

    /// <summary>One of the friendly words for a moment; the same one only comes back when all of them were said.</summary>
    internal (string Text, BuddyMood Face) Line(string mood)
    {
        if (!_s.AiTease) mood = mood switch { "mad" or "sudden" => "died", "again" => "hurt", "zoned" => "idle", "joke" => "play", "mock" => "fight", _ => mood };
        using var file = _talk == null ? typeof(Companion).Assembly.GetManifestResourceStream("guide/talk.json") : null;
        if (file != null) _talk = System.Text.Json.JsonSerializer.Deserialize<Dictionary<string, string[][]>>(file);
        var all = _talk![mood].Select(x => x[Lang.Code switch { "en" => 1, "fus" => 2, _ => 0 }]).ToArray();
        var fresh = all.Where(x => !_lines.Contains(x)).ToArray();
        if (fresh.Length == 0) { string last = _lines[^1]; _lines.RemoveAll(x => all.Contains(x) && x != last); fresh = all.Where(x => !_lines.Contains(x)).ToArray(); }
        string say = fresh[Random.Shared.Next(fresh.Length)];
        _lines.Add(say);
        var line = _talk[mood].First(x => x.Contains(say));
        return (say, (line.Length > 3 ? Glance.Mood(line[3]) : null) ?? FightEye.Feeling(mood));
    }

    /// <summary>
    /// Lives through the fight with the player: watches the bars a few times a second and shouts what matters at that moment.
    /// Two strips of the screen, a thread that only gets time nobody else wants, and hardly ever a look while nothing goes on.
    /// </summary>
    void Follow(BuddyWindow win, IntPtr hwnd, CancellationToken ct)
    {
        var eye = new FightEye();
        new Thread(() =>
        {
            try
            {
                bool was = false;
                while (!ct.IsCancellationRequested)
                {
                    if (!_s.AiFight || _paused || _s.AiTalk != "chat" || Front() != hwnd) { Thread.Sleep(1000); continue; }
                    var now = DateTime.UtcNow;
                    if (FightEye.Strip(hwnd, FightEye.Upper) is { } up && FightEye.Strip(hwnd, FightEye.Lower) is { } low && eye.Take(up, low, now) is { } word)
                    {
                        Trace?.Invoke($"fight: {word} health={eye.Health:0.00} stamina={eye.Stamina:0.00} boss={eye.Boss:0.00}");
                        win.Dispatcher.BeginInvoke(() =>
                        {
                            if (_win != win || !win.IsVisible || ct.IsCancellationRequested) return;
                            // It counts the tries by what it sees here, too.
                            if (word is "died" or "sudden" or "won") _watcher.Take(new Glance(word == "won" ? "win" : "dead", "", word, false, false, ""), now, _s.AiTalk);
                            else if (word == "boss") _watcher.Take(new Glance("playing", "", "", false, false, ""), now, _s.AiTalk);
                            Shout(win, word);
                        });
                        if (word == "boss") Meet(win, hwnd, ct);
                    }
                    bool fight = eye.Fighting(now);
                    if (fight) _state = "fight"; else if (was && _state == "fight") _state = "playing";
                    was = fight;
                    Thread.Sleep(fight ? 180 : 600);
                }
            }
            catch (Exception e) { App.Note(e); }
        }) { IsBackground = true, Priority = ThreadPriority.BelowNormal, Name = "fight" }.Start();
    }

    /// <summary>Who is it? His name over the bar, read on this PC, and the most useful thing to know about him; another one every time.</summary>
    void Meet(BuddyWindow win, IntPtr hwnd, CancellationToken ct)
    {
        if (_book is not { } book) return;
        var wide = MapFinder.Wide(GameAssistant.Area(hwnd));
        double k = wide.Width / 1920.0;
        var at = FightEye.Name;
        using var name = new System.Drawing.Bitmap((int)(at.Width * k), (int)(at.Height * k));
        using (var g = System.Drawing.Graphics.FromImage(name)) g.CopyFromScreen((int)(wide.Left + at.X * k), (int)(wide.Top + at.Y * k), 0, 0, name.Size);
        using var ms = new System.IO.MemoryStream();
        name.Save(ms, System.Drawing.Imaging.ImageFormat.Png);
        var seen = book.Look(ms.ToArray());
        Trace?.Invoke($"fight: against '{seen.Place}': {seen.Say}");
        if (seen.Say == "") return;
        win.Dispatcher.BeginInvoke(async () =>
        {
            await Task.Delay(3600);
            if (_win != win || !win.IsVisible || _busy || ct.IsCancellationRequested || _state != "fight") return;
            _watcher.Take(new Glance("playing", seen.Place, "", false, false, ""), DateTime.UtcNow, _s.AiTalk);
            Tell(seen.Say, null);
        });
    }

    /// <summary>Short and large, so it can be read out of the corner of an eye.</summary>
    void Shout(BuddyWindow win, string word)
    {
        win.Back();
        word = Fate(word);
        var (text, face) = Line(word);
        win.Feel(face);
        double secs = word is "mad" or "sudden" ? 4.5 : word is "died" or "won" or "boss" ? 3.5 : word == "again" ? 2.6 : 1.9;
        Tell(text, null, -secs);
        var said = _bubble;
        _ = Calm();
        async Task Calm() { await Task.Delay(TimeSpan.FromSeconds(secs)); if (!_busy && _win == win && (_bubble == said || !win.Speaking)) Settle(); }
    }

    readonly List<DateTime> _deaths = new();

    /// <summary>The first loss it mourns; from the second one on within a while it blows up, though not every single time.</summary>
    internal string Fate(string word)
    {
        if (word == "won") _deaths.Clear();
        if (word is not ("died" or "sudden")) return word;
        _deaths.RemoveAll(x => DateTime.UtcNow - x > TimeSpan.FromMinutes(20));
        _deaths.Add(DateTime.UtcNow);
        return _s.AiTease && (_deaths.Count == 2 || _deaths.Count > 2 && Random.Shared.Next(5) < 3) ? "mad" : word;
    }

    /// <summary>The places it moves between. Not the corners where games keep their numbers, and not where the bars of a fight are.</summary>
    static readonly (BuddyWindow.Edge Edge, double Along)?[] Seats = { null, (BuddyWindow.Edge.Right, 0.45), (BuddyWindow.Edge.Bottom, 0.8), (BuddyWindow.Edge.Left, 0.42), (BuddyWindow.Edge.Bottom, 0.22), (BuddyWindow.Edge.Right, 0.62) };
    int _seat;
    DateTime _seatAt = DateTime.UtcNow.AddMinutes(3);

    async Task Move(BuddyWindow win)
    {
        var r = Random.Shared;
        _seatAt = DateTime.UtcNow + TimeSpan.FromSeconds(_s.AiTalk == "chat" ? r.Next(180, 360) : r.Next(600, 900)) / Hurry;
        _seat = (_seat + r.Next(1, Seats.Length)) % Seats.Length;
        Trace?.Invoke("moves to " + (Seats[_seat] is { } s ? $"{s.Edge} {s.Along}" : "its own place"));
        try
        {
            await win.Sit(Seats[_seat]);
            if (!_s.AiTease || _s.AiTalk != "chat" || r.Next(2) == 0 || _busy || _win != win || !win.IsVisible || win.Speaking || _state == "fight") return;
            await Task.Delay(500);
            var (text, face) = Line("moved");
            win.Feel(face);
            Tell(text, null);
            await Task.Delay(3000);
            if (!_busy && _win == win) Settle();
        }
        catch (Exception e) { App.Note(e); }
    }

    DateTime _play = DateTime.UtcNow.AddMinutes(1);
    string _played = "";

    /// <summary>
    /// Now and then it looks in from somewhere else, hops or pulls a face. Never in a fight, a menu or a cutscene, never while it
    /// says something, and only at edges where games seldom show anything.
    /// </summary>
    void Play(BuddyWindow win)
    {
        var r = Random.Shared;
        _play = DateTime.UtcNow + TimeSpan.FromSeconds(_s.AiTalk == "chat" ? r.Next(75, 170) : r.Next(260, 420)) / Hurry;
        if (_state is "fight" or "dead" or "menu" or "cutscene" or "loading" || _still > 2 || win.Speaking || win.IsMouseOver || win.Away) return;
        if (DateTime.UtcNow >= _seatAt) { _ = Move(win); return; }
        string[] all = { "left", "right", "top", "bottom", "left", "right", "hop", "sway", "spin" };
        string what = all.Where(x => x != _played).ElementAt(r.Next(all.Count(x => x != _played)));
        _played = what;
        Trace?.Invoke("plays: " + what);
        var mood = r.Next(4) switch { 0 => BuddyMood.Silly, 1 => BuddyMood.Wave, 2 => BuddyMood.Laugh, _ => BuddyMood.Watch };
        double secs = 4 + r.NextDouble() * 3;
        _ = Go();
        async Task Go()
        {
            try
            {
                await (what switch
                {
                    "left" => win.Visit(BuddyWindow.Edge.Left, 0.32 + r.NextDouble() * 0.3, secs, mood),
                    "right" => win.Visit(BuddyWindow.Edge.Right, 0.32 + r.NextDouble() * 0.3, secs, mood),
                    "top" => win.Visit(BuddyWindow.Edge.Top, 0.44 + r.NextDouble() * 0.2, secs, mood),
                    "bottom" => win.Visit(BuddyWindow.Edge.Bottom, 0.78 + r.NextDouble() * 0.06, secs, mood),
                    _ => win.Fool(what),
                });
            }
            catch (Exception e) { App.Note(e); }
        }
    }

    /// <summary>
    /// Nothing special happened for a minute: a tip about this place when there's one left, or a friendly word. All of it is on
    /// this PC, so it also goes on when the free limit is used up. Never in a cutscene, a menu, or when nobody's there.
    /// </summary>
    void Chatter(BuddyWindow win)
    {
        if (_state is "cutscene" or "loading" or "menu" || _still > 4 || _bubble != null && win.Speaking) return;
        string say = "", at = _watcher.Place;
        var face = _state == "win" ? BuddyMood.Happy : BuddyMood.Talk;
        if (!_tipLast && at != "" && _state != "pvp" && _s.AiSpoiler != "hint" && _book != null) say = GameSteps.In(_book.Dir)?.Hint(at, _book.Dir, _tips) ?? "";
        _tipLast = say != "";
        if (say != "") _tips.Add(say);
        else
        {
            // Half of it is nonsense, the other half helps.
            bool joke = _s.AiTease && Random.Shared.Next(2) == 0;
            (say, var how) = Line(_state is "dead" or "win" ? _state : _state == "fight" ? joke ? "mock" : "fight" : joke ? "joke" : _watcher.Tries >= 2 ? "stuck" : "play");
            if (joke && _state is not ("dead" or "win")) face = how;
        }
        win.Feel(face);
        Tell(say, null);
        // A loss or a win is talked about once; after that it's just playing again.
        if (_state is "dead" or "win") _state = "playing";
        _ = Calm(win);
        async Task Calm(BuddyWindow w) { await Task.Delay(3500); if (!_busy && _win == w) Settle(); }
    }

    static DateTime Later(TimeSpan t) => DateTime.UtcNow + t / Hurry;

    /// <summary>For the tests: another window stands in for the game in front, and the waiting is shorter.</summary>
    internal static Func<IntPtr> Front = Native.GetForegroundWindow;
    internal static double Hurry = 1;
    internal static Action<string>? Trace;
    internal BuddyWindow? Figure => _win;
    internal Bubble? Said => _bubble;
    internal AiChat? Chat => _chat;

    async Task Come(ForegroundInfo fg)
    {
        _opening = true;
        try
        {
            var hwnd = Front();
            Native.GetWindowThreadProcessId(hwnd, out uint pid);
            if (pid != fg.Pid) return;
            if (_ready != null || _dark != 0) (_ready, _dark) = (null, 0);
            var (name, exe, _) = _host.GameOf(hwnd);
            var chat = await Task.Run(() => AiChats.Load(name, exe));
            (_pid, _hwnd, _game, _exe, _chat, _watcher, _cts) = (fg.Pid, hwnd, name, exe, chat, new Watcher(), new CancellationTokenSource());
            (_last, _still, _toldBlack) = (null, 0, false);
            (_seat, _seatAt) = (0, DateTime.UtcNow + TimeSpan.FromMinutes(3) / Hurry);
            _deaths.Clear();
            _play = DateTime.UtcNow + TimeSpan.FromMinutes(1) / Hurry;
            _book = await Task.Run(() => GameBook.Of(name, exe) is { HasText: true } b ? b : null);
            _win = new BuddyWindow(_s);
            _win.Clicked += () => _host.ToggleAssistant(ask: false);
            _win.Asked += Menu;
            _win.Moved += () => { (_seat, _seatAt) = (0, DateTime.UtcNow.AddMinutes(10)); _s.Save(); _bubble?.Beside(_win!); };
            _win.Place(fg.Monitor);
            _win.Show();
            if (_book != null && GameSteps.HasBars(_book.Dir)) Follow(_win, _hwnd, _cts.Token);
            _win.Feel(BuddyMood.Wave);
            _next = Later(TimeSpan.FromSeconds(25)); // menus and logos aren't worth a look
            await Task.Delay(1200);
            if (_s.AiOffline && _book == null) Tell(Tr("ما في معلومات محفوظة لهاللعبة. احفظها من صفحة المساعد، أو رجّع الجواب أونلاين."), null, 11);
            else if (chat.Notes == null) Tell(Tr("أهلا! أنا V. رح اتفرج معك، وإذا علقت بمكان بدوّرلك عالحل."), null, 11);
            else if (chat.Place is { Length: > 0 } place) Tell(Tf($"رجعنا! آخر مرة كنا عند {"\u2068" + place + "\u2069"}."), null, 7);
            await Task.Delay(3500);
            Settle();
        }
        catch (Exception e) { App.Note(e); Leave(); _next = DateTime.UtcNow.AddMinutes(1); }
        finally { _opening = false; }
    }

    void Leave()
    {
        if (_pid == 0) return;
        _cts?.Cancel();
        _bubble?.Close();
        _win?.Close();
        (_pid, _win, _bubble, _chat, _last, _ready, _next) = (0, null, null, null, null, null, DateTime.MinValue);
    }

    /// <summary>Program closes, or the game's chat was deleted.</summary>
    public void Stop() => Leave();

    void Settle() { if (_win != null && !_busy) _win.Feel(_paused ? BuddyMood.Sleep : BuddyMood.Watch); }

    async Task LookNow()
    {
        _busy = true;
        var (win, chat, watcher, hwnd, ct) = (_win!, _chat!, _watcher, _hwnd, _cts!.Token);
        try
        {
            // Its light goes white for the moment of the picture: nobody has to wonder when it looks.
            win.Feel(BuddyMood.Look);
            bool black = false;
            // Without the internet, or when told so, only the words on the screen are read, on this PC.
            bool here = _s.AiOffline || _book != null && !await GameAssistant.Online(ct);
            if (here && _book == null) { _next = Later(Quiet); return; }
            var picture = await Gently(() =>
            {
                // Only while the game itself is in front, before and after: never a glimpse of anything else.
                if (Front() != hwnd) return null;
                var p = GameAssistant.Capture(hwnd, out black, here ? 1600 : 1024, here ? 85 : 70); // small words have to stay readable
                return Front() == hwnd ? p : null;
            });
            await Task.Delay(350, ct);
            win.Feel(BuddyMood.Watch);
            if (picture == null) { _next = Later(TimeSpan.FromSeconds(15)); return; }
            if (black)
            {
                // A loading screen is black for a moment, too: only a game that stays black can't be seen.
                _next = Later(++_dark < 3 ? TimeSpan.FromSeconds(20) : Quiet);
                if (_dark >= 3 && !_toldBlack) { _toldBlack = true; Tell(Tr("ما عم شوف شي: اللعبة على Fullscreen حصري. خلّيها Borderless لاتفرج معك."), null, 12); }
                return;
            }
            _dark = 0;
            var sketch = await Gently(() => GameAssistant.Sketch(picture));
            if (GameAssistant.Apart(_last, sketch) < 2.5)
            {
                // Nothing moved: a menu, a pause, or nobody there. Not worth a question.
                // Comparing two pictures costs nothing, so it notices quickly when the player is back.
                _next = Later(Standing);
                if (_state is "cutscene" or "loading") return;
                if (++_still is 2 or 5 or 9 && _s.AiTalk == "chat")
                {
                    // Bored first, then it loses its patience
                    var (text, face) = Line(_still == 2 ? "idle" : "zoned");
                    win.Feel(_still == 2 ? BuddyMood.Bored : face);
                    Trace?.Invoke($"bored: {_still} {face}");
                    Tell(text, null);
                    await Task.Delay(4000, ct);
                }
                else if (_still > 10) win.Feel(BuddyMood.Sleep);
                return;
            }
            bool back = _still >= 5;
            (_last, _still) = (sketch, 0);
            if (back && _s.AiTalk == "chat") { win.Feel(BuddyMood.Happy); Tell(Line("back").Text, null); await Task.Delay(1500, ct); }

            var seen = here ? await Gently(() => _book!.Look(picture)) : await Task.Run(() => GameAssistant.Look(_s, _game, picture, chat, watcher, ct), ct);
            ct.ThrowIfCancellationRequested();
            bool lost = seen.State == "dead" && _state != "dead" && (_deaths.Count == 0 || DateTime.UtcNow - _deaths[^1] > TimeSpan.FromSeconds(25) / Hurry);
            _state = seen.State;
            var move = watcher.Take(seen, DateTime.Now, _s.AiTalk);
            Trace?.Invoke($"look: {picture.Length / 1024} KB, {seen.State} «{seen.Place}» tries={watcher.Tries} help={move.Help} say={move.Say}");
            bool moved = seen.Place != "" && seen.State is not ("menu" or "loading") && chat.Place != seen.Place;
            if (moved) chat.Place = seen.Place;
            if (seen.Note != "")
            {
                string where = seen.Place != "" ? $"[{seen.Place}{(watcher.Tries > 0 ? $", try {watcher.Tries + (seen.State == "dead" ? 0 : 1)}" : "")}] " : "";
                chat.Notes = (chat.Notes ?? new()).Append(new AiNote(DateTime.Now, where + seen.Note + (move.Say != "" ? $" (you said: {move.Say})" : ""))).TakeLast(80).ToList();
                await Keep(chat);
            }
            else if (moved && here) await Keep(chat);
            _next = Later(seen.State switch { "fight" or "dead" => Fight, "pvp" => Quiet, _ => Usual });
            if (here) _next = Later(Reading);
            // One loss before it would step in, it starts looking: then the way out is there without a wait.
            if (!here && !move.Help && watcher.Tries == 2 && _s.AiTalk != "quiet" && seen.State is "fight" or "dead" && watcher.Place != "" && _ready?.Place != watcher.Place)
                _ready = (watcher.Place, Find(chat, picture, true, _ => { }, ct));
            if (move.Help) await Help(win, chat, picture, ct);
            else if (lost && move.Say == "" && _s.AiTalk == "chat") { Shout(win, "died"); await Task.Delay(3500, ct); }
            else if (move.Say != "")
            {
                if (lost) Fate("died"); // counted, and talked about in its own words
                win.Feel(_s.AiTalk == "chat" && move.Say == seen.Say && seen.Face is { } face ? face : move.Cheer ? BuddyMood.Happy : BuddyMood.Talk);
                Tell(move.Say, null);
                await Task.Delay(move.Cheer ? 4000 : 2500, ct);
            }
        }
        catch (OperationCanceledException) { }
        catch (GameAssistant.WatchPause e)
        {
            _next = Later(e.Rest);
            if (e.Quota) { win.Feel(BuddyMood.Sleep); if (!_toldQuota) { _toldQuota = true; Tell(Tr("خلص حد الفرجة المجاني لهلق، رح ارتاح شوي. فيك تضل تسألني."), null, 10); } }
        }
        catch (Exception e) { App.Note(e); _next = Later(Quiet); }
        finally { _busy = false; if (_win == win && win.Figure.Mood != BuddyMood.Sleep) Settle(); }
    }

    /// <summary>The player keeps losing or goes in circles: finds out how to get past it, says it in a sentence, and keeps the rest in the chat.</summary>
    async Task Help(BuddyWindow win, AiChat chat, byte[] picture, CancellationToken ct)
    {
        string place = "\u2068" + _watcher.Place + "\u2069";
        bool lost = _watcher.Tries >= 3;
        var ready = _ready is { } r && r.Place == _watcher.Place && !r.Answer.IsFaulted && !r.Answer.IsCanceled ? r.Answer : null;
        _ready = null;
        win.Feel(lost ? BuddyMood.Sad : BuddyMood.Think);
        if (ready is not { IsCompleted: true }) Tell(lost ? Tf($"{place} متعبك شوي. لحظة، عم دوّرلك عطريقة…") : Tf($"شكلك علقت عند {place}. لحظة، عم دوّرلك…"), null, 6);
        await Task.Delay(1800, ct);
        win.Feel(BuddyMood.Search);
        var asked = new AiTurn { User = true, Auto = true, Image = picture, Text = lost ? Tf($"خسرت كذا مرة عند {place}") : Tf($"علقت عند {place}") };
        try
        {
            var (answer, run) = await (ready ?? Find(chat, picture, lost,
                st => win.Dispatcher.BeginInvoke(() => { if (_busy && _win == win) win.Feel(st.StartsWith("🎬") ? BuddyMood.Video : st.StartsWith("📖") ? BuddyMood.Think : BuddyMood.Search); }), ct));
            // What was looked up ahead was about an older picture: its circles would be in the wrong place.
            var (text, marks) = GameAssistant.SplitMarks(answer);
            if (ready != null) marks.Clear();
            // A question of the player's own that's still being answered comes first, so the two don't get mixed up.
            while (chat.Turns.Count > 0 && chat.Turns[^1].User) await Task.Delay(300, ct);
            chat.Turns.Add(asked);
            chat.Turns.Add(new AiTurn { Text = text, Model = run.Offline ? null : GameAssistant.ModelInUse, Marks = marks.Count > 0 ? marks : null, Clip = run.Clip, Sources = run.Sources is { Count: > 0 } from ? from : null });
            await Keep(chat);
            win.Feel(BuddyMood.Talk);
            string first = text.Split('\n').Where(l => l.Trim() != "").Skip(run.Offline ? 1 : 0).FirstOrDefault()?.Replace("**", "").Trim(' ', '#', '-', '*') ?? "";
            Tell(first.Length > 140 ? first[..140].TrimEnd() + "…" : first, () => _host.ToggleAssistant(ask: false), 16);
            await Task.Delay(4000, ct);
        }
        catch (InvalidOperationException e) { win.Feel(BuddyMood.Sad); Tell(Tr("ما زبط دوّر هلق: ") + e.Message, null, 7); }
    }

    /// <summary>The way past the place the player is at, from the wiki, the web and videos.</summary>
    async Task<(string Answer, AiRun Run)> Find(AiChat chat, byte[] picture, bool lost, Action<string> status, CancellationToken ct)
    {
        string place = "\u2068" + _watcher.Place + "\u2069", game = _game, exe = _exe;
        var question = new AiTurn { User = true, Image = picture, Text = (lost ? Tf($"خسرت كذا مرة عند {place}") : Tf($"علقت عند {place}")) + ". كيف أتخطاه؟ ابدأ الجواب بجملة واحدة قصيرة (أقل من 20 كلمة) فيها أهم نصيحة وتكفي لوحدها، ثم سطر فارغ، ثم التفاصيل." };
        var run = new AiRun { Memory = chat, Place = _watcher.Place };
        var talk = chat.Turns.Where((t, i) => !(t.User && i == chat.Turns.Count - 1)).TakeLast(6).Append(question).ToList();
        return (await Task.Run(() => GameAssistant.Ask(_s, game, exe, talk, _s.AiSpoiler, _ => { }, status, ct, run), ct), run);
    }

    static async Task Keep(AiChat chat)
    {
        var turns = chat.Turns.ToList();
        // A question still waiting for its answer isn't kept without it.
        if (turns.Count > 0 && turns[^1] is { User: true }) turns.RemoveAt(turns.Count - 1);
        await Task.Run(() => AiChats.Save(chat, turns));
    }

    /// <summary>Runs something on a thread of its own that only gets the time the game leaves over.</summary>
    static Task<T> Gently<T>(Func<T> work)
    {
        var done = new TaskCompletionSource<T>(TaskCreationOptions.RunContinuationsAsynchronously);
        new Thread(() => { try { done.SetResult(work()); } catch (Exception e) { done.SetException(e); } }) { IsBackground = true, Priority = ThreadPriority.Lowest, Name = "companion" }.Start();
        return done.Task;
    }

    void Tell(string text, Action? more, double seconds = 0, params (string, Action)[] buttons)
    {
        if (_win is not { IsVisible: true } win || text == "") return;
        Trace?.Invoke("says: " + text);
        _told = DateTime.UtcNow;
        _bubble?.Close();
        if (more != null) buttons = new[] { (Tr("التفاصيل"), more) };
        _bubble = new Bubble(text, buttons, seconds < 0 ? -seconds : seconds > 0 ? seconds : Math.Clamp(4 + text.Length / 12.0, 6, 15), more != null, _s.HideFromCapture, seconds < 0);
        var said = _bubble;
        said.Closed += (_, _) => { if (_bubble == said) win.Speaking = false; };
        win.Speaking = true;
        _bubble.Beside(win);
    }

    /// <summary>A right click on it.</summary>
    void Menu()
    {
        var all = new List<(string, Action)>
        {
            (_paused ? Tr("اتفرج معي") : Tr("وقّف فرجة"), () => { _paused = !_paused; _next = Later(TimeSpan.FromSeconds(3)); Settle(); }),
            (Tr("خبّي حالك"), () => { _hiddenIn = _pid; Leave(); }),
        };
        if (MapPointer.Wanted != null) all.Add((Tr("شيل الدائرة عن الخريطة"), () => MapPointer.Wanted = null));
        Tell(_paused ? Tr("عم ارتاح. بدك ارجع اتفرج معك؟") : Tr("شو بدك اعمل؟"), null, 9, all.ToArray());
    }

    /// <summary>The settings changed: come back if it was sent away.</summary>
    public void Changed() { _hiddenIn = 0; if (!_s.AiBuddy) Leave(); else _win?.Size(_s.AiBuddySize); }
}

/// <summary>The window the figure lives in: over the game, never in its way, never with the focus.</summary>
public sealed class BuddyWindow : Window
{
    /// <summary>How much of the figure goes under the edge while it only watches: its head stays in view, and with it the light that says it's taking a picture.</summary>
    const double Under = 0.48;
    public readonly Buddy Figure;
    readonly TranslateTransform _sink = new();
    readonly RotateTransform _turn = new();
    bool _tucked, _speaking;
    readonly Settings _s;
    Native.RECT _mon;
    System.Drawing.Point _from;
    (double X, double Y) _start;
    bool _down, _dragged;

    public event Action? Clicked, Asked, Moved;
    public IntPtr Handle => new WindowInteropHelper(this).EnsureHandle();

    public BuddyWindow(Settings s)
    {
        _s = s;
        Figure = new Buddy(Math.Clamp(s.AiBuddySize, 48, 140)) { RenderTransformOrigin = new Point(0.5, 0.5), RenderTransform = new TransformGroup { Children = { _turn, _sink } } };
        (WindowStyle, AllowsTransparency, Background, Topmost, ShowInTaskbar, ShowActivated, Focusable, ResizeMode, Title) = (WindowStyle.None, true, Brushes.Transparent, true, false, false, false, ResizeMode.NoResize, "Vitrio V");
        MouseEnter += (_, _) => Tuck();
        MouseLeave += (_, _) => Tuck();
        (Width, Height, Content, Cursor, FlowDirection) = (Figure.Width, Figure.Height, Figure, Cursors.Hand, FlowDirection.LeftToRight);
        MouseLeftButtonDown += (_, _) => { (_down, _dragged, _from, _start) = (true, false, System.Windows.Forms.Cursor.Position, Spot); CaptureMouse(); };
        MouseMove += (_, _) =>
        {
            if (!_down) return;
            var now = System.Windows.Forms.Cursor.Position;
            if (!_dragged && Math.Abs(now.X - _from.X) + Math.Abs(now.Y - _from.Y) < 6) return;
            if (!_dragged) { _trip++; (_out, _seat, _moving, _turn.Angle) = (null, null, false, 0); Slide(0, 0); } // taken along from wherever it was
            _dragged = true;
            _s.AiBuddyX = Math.Clamp(_start.X + (now.X - _from.X) / (double)Math.Max(1, _mon.Width), 0, 1);
            _s.AiBuddyY = Math.Clamp(_start.Y + (now.Y - _from.Y) / (double)Math.Max(1, _mon.Height), 0, 1);
            Place(_mon);
            Tuck();
        };
        MouseLeftButtonUp += (_, _) => { if (!_down) return; _down = false; ReleaseMouseCapture(); if (_dragged) Moved?.Invoke(); else { if (_out != null) Home(); Clicked?.Invoke(); } };
        MouseRightButtonUp += (_, _) => Asked?.Invoke();
    }

    protected override void OnSourceInitialized(EventArgs e)
    {
        base.OnSourceInitialized(e);
        Quietly(Handle, _s.HideFromCapture);
    }

    /// <summary>No focus, no taskbar, and out of recordings when the numbers are too.</summary>
    public static void Quietly(IntPtr h, bool hide)
    {
        Native.SetWindowLongPtr(h, Native.GWL_EXSTYLE, new IntPtr(Native.GetWindowLongPtr(h, Native.GWL_EXSTYLE).ToInt64() | Native.WS_EX_TOOLWINDOW | Native.WS_EX_NOACTIVATE));
        Native.SetWindowDisplayAffinity(h, hide ? Native.WDA_EXCLUDEFROMCAPTURE : Native.WDA_NONE);
    }

    public void Feel(BuddyMood mood) { Figure.Mood = mood; Tuck(); }
    /// <summary>It has something to say: up it comes.</summary>
    public bool Speaking { get => _speaking; set { _speaking = value; Tuck(); } }

    public void Size(int width)
    {
        (Figure.Width, Figure.Height) = (width, width * Buddy.H / Buddy.W);
        (Width, Height) = (Figure.Width, Figure.Height);
        Place(_mon);
        Tuck();
    }

    public enum Edge { Free, Bottom, Left, Right, Top }

    /// <summary>Out for a moment: another edge of the screen it looks in from. Null = where the player put it.</summary>
    (Edge Edge, double X, double Y)? _out;
    /// <summary>Another place it has moved to for a while. Null = where the player put it.</summary>
    (Edge Edge, double X, double Y)? _seat;
    bool _moving;
    int _trip;
    (double X, double Y) Spot => (_out ?? _seat) is { } o ? (o.X, o.Y) : (_s.AiBuddyX, _s.AiBuddyY);
    Edge At => (_out ?? _seat)?.Edge ?? (_s.AiBuddyY > 0.97 ? Edge.Bottom : Edge.Free);
    static (Edge, double, double) On(Edge edge, double along) => edge switch { Edge.Left => (edge, 0, along), Edge.Right => (edge, 1, along), Edge.Top => (edge, along, 0), _ => (Edge.Bottom, along, 1) };
    /// <summary>Its head always points into the screen.</summary>
    static double Turned(Edge edge) => edge switch { Edge.Left => 90, Edge.Right => -90, Edge.Top => 180, _ => 0 };

    /// <summary>Goes under, comes up somewhere else and stays there; null = back to where the player put it.</summary>
    public async Task Sit((Edge Edge, double Along)? place)
    {
        if (Away || _down) return;
        int trip = ++_trip;
        _moving = true;
        Slide(1.1, 260);
        await Task.Delay(300);
        if (trip != _trip) return;
        _seat = place is { } p ? On(p.Edge, p.Along) : null;
        Home();
    }
    public bool Away => _out != null || _moving;

    /// <summary>How far it's out of the picture, as a share of itself, towards the edge it hangs on.</summary>
    void Slide(double share, int ms, bool bounce = false)
    {
        double x = At switch { Edge.Left => -share * Figure.Width, Edge.Right => share * Figure.Width, _ => 0 }, y = At switch { Edge.Left or Edge.Right => 0, Edge.Top => -share * Figure.Height, _ => share * Figure.Height };
        void To(DependencyProperty p, double now, double to)
        {
            System.Windows.Media.Animation.IEasingFunction ease = bounce ? new System.Windows.Media.Animation.BackEase { Amplitude = 0.35 } : new System.Windows.Media.Animation.CubicEase();
            var move = new System.Windows.Media.Animation.DoubleAnimation(now, to, TimeSpan.FromMilliseconds(ms)) { EasingFunction = ease, FillBehavior = System.Windows.Media.Animation.FillBehavior.Stop };
            System.Windows.Media.Animation.Timeline.SetDesiredFrameRate(move, 45);
            _sink.SetValue(p, to);
            _sink.BeginAnimation(p, ms == 0 ? null : move);
        }
        To(TranslateTransform.XProperty, _sink.X, x);
        To(TranslateTransform.YProperty, _sink.Y, y);
    }

    /// <summary>At an edge of the screen it sinks until only its head looks in, as long as it's just watching.</summary>
    void Tuck()
    {
        if (_moving) return;
        bool down = !_speaking && !IsMouseOver && At != Edge.Free && Figure.Mood is BuddyMood.Watch or BuddyMood.Look or BuddyMood.Sleep or BuddyMood.Idle or BuddyMood.Bored && !_speaking && !IsMouseOver && At != Edge.Free;
        double to = down ? Figure.Height * Under : 0, now = Math.Abs((double)_sink.GetAnimationBaseValue(TranslateTransform.YProperty)) + Math.Abs((double)_sink.GetAnimationBaseValue(TranslateTransform.XProperty));
        if (down == _tucked && Math.Abs(now - to) < Figure.Height * 0.06) return;
        _tucked = down;
        Slide(down ? Under : 0, 320);
    }

    /// <summary>Goes under, comes up at another edge for a few seconds, and goes home again. A touch or a word keeps it there until that's over.</summary>
    public async Task Visit(Edge edge, double along, double seconds, BuddyMood mood = BuddyMood.Watch, Action? there = null)
    {
        if (Away || _down) return;
        int trip = ++_trip;
        bool Over() => trip != _trip || !IsVisible || _down;
        try
        {
            _moving = true;
            Slide(1.1, 260);
            await Task.Delay(300);
            if (Over()) return;
            _out = On(edge, along);
            _turn.Angle = Turned(edge);
            Slide(1.1, 0);
            Place(_mon);
            Figure.Mood = mood;
            await Task.Delay(120);
            if (Over()) return;
            Slide(mood == BuddyMood.Watch ? Under * 0.8 : 0.1, 420, true);
            await Task.Delay(450);
            _moving = false;
            if (Over()) return;
            there?.Invoke();
            var end = DateTime.UtcNow.AddSeconds(seconds);
            var latest = DateTime.UtcNow.AddSeconds(30);
            while (!Over() && (DateTime.UtcNow < end || (_speaking || IsMouseOver) && DateTime.UtcNow < latest)) await Task.Delay(200);
            if (Over()) return;
            _moving = true;
            Slide(1.1, 260);
            await Task.Delay(300);
        }
        finally
        {
            if (trip == _trip && !_down) Home();
        }
    }

    /// <summary>Something is happening: no more fooling around.</summary>
    public void Back() { if (Away) Home(); }

    /// <summary>Back to its place.</summary>
    void Home()
    {
        _trip++;
        (_out, _moving) = (null, false);
        _turn.Angle = Turned(At);
        if (Figure.Mood is BuddyMood.Silly or BuddyMood.Wave or BuddyMood.Laugh) Figure.Mood = BuddyMood.Watch;
        Slide(1.1, 0);
        Place(_mon);
        _tucked = !_tucked; // whatever it was, it comes up now
        Tuck();
    }

    /// <summary>A little fun where it sits: hops, sways, or turns once around.</summary>
    public async Task Fool(string what)
    {
        if (Away || _down || At != Edge.Bottom) return;
        int trip = ++_trip;
        _moving = true;
        try
        {
            Figure.Mood = what == "sway" ? BuddyMood.Silly : BuddyMood.Happy;
            if (what == "hop")
                for (int i = 0; i < 3 && trip == _trip; i++) { Slide(0.05, 190, true); await Task.Delay(230); Slide(0.42, 170); await Task.Delay(190); }
            else
            {
                Slide(0.12, 260);
                var turn = new System.Windows.Media.Animation.DoubleAnimationUsingKeyFrames { FillBehavior = System.Windows.Media.Animation.FillBehavior.Stop };
                var frames = what == "spin" ? new[] { (0, 0.0), (650, 360) } : new[] { (0, 0.0), (250, -16), (650, 16), (1050, -16), (1450, 16), (1750, 0) };
                foreach (var (ms, angle) in frames)
                    turn.KeyFrames.Add(new System.Windows.Media.Animation.EasingDoubleKeyFrame(angle, System.Windows.Media.Animation.KeyTime.FromTimeSpan(TimeSpan.FromMilliseconds(ms)), new System.Windows.Media.Animation.SineEase { EasingMode = System.Windows.Media.Animation.EasingMode.EaseInOut }));
                System.Windows.Media.Animation.Timeline.SetDesiredFrameRate(turn, 45);
                _turn.BeginAnimation(RotateTransform.AngleProperty, turn);
                await Task.Delay(what == "spin" ? 1300 : 2300);
            }
        }
        finally
        {
            if (trip == _trip) { _moving = false; Figure.Mood = BuddyMood.Watch; _tucked = !_tucked; Tuck(); }
        }
    }

    public bool Tucked => _tucked;

    const uint Async = 0x4000; // the game's window is never waited for

    /// <summary>To its spot on this screen, kept as a share of it so another resolution doesn't lose it.</summary>
    public void Place(Native.RECT mon)
    {
        _mon = mon;
        var (w, h) = Pixels();
        Native.SetWindowPos(Handle, Native.HWND_TOPMOST, mon.Left + (int)((mon.Width - w) * Spot.X), mon.Top + (int)((mon.Height - h) * Spot.Y), 0, 0, Native.SWP_NOSIZE | Native.SWP_NOACTIVATE | Async);
    }

    public (int W, int H) Pixels() { var d = VisualTreeHelper.GetDpi(this); return ((int)(Width * d.DpiScaleX), (int)(Height * d.DpiScaleY)); }
    public (int X, int Y) Corner() { var (w, h) = Pixels(); return (_mon.Left + (int)((_mon.Width - w) * Spot.X), _mon.Top + (int)((_mon.Height - h) * Spot.Y)); }
    public Native.RECT Monitor => _mon;
    public void OnTop() => Native.SetWindowPos(Handle, Native.HWND_TOPMOST, 0, 0, 0, 0, Native.SWP_NOSIZE | 0x2 /* NOMOVE */ | Native.SWP_NOACTIVATE | Async);
}

/// <summary>What it says, beside it. Goes away by itself; stays while the mouse is on it.</summary>
public sealed class Bubble : Window
{
    readonly DispatcherTimer _end = new();
    readonly bool _hide;

    public Bubble(string text, (string Label, Action Do)[] buttons, double seconds, bool keys, bool hide, bool loud = false)
    {
        _hide = hide;
        (WindowStyle, AllowsTransparency, Background, Topmost, ShowInTaskbar, ShowActivated, Focusable, ResizeMode, Title) = (WindowStyle.None, true, Brushes.Transparent, true, false, false, false, ResizeMode.NoResize, "Vitrio V");
        (SizeToContent, FontFamily, FlowDirection) = (SizeToContent.WidthAndHeight, (FontFamily)Application.Current.FindResource("UiFont"), Dir);
        Content = Look(text, buttons.Select(b => (b.Label, (Action)(() => { Close(); b.Do(); }))).ToArray(), keys, loud);
        MouseLeftButtonUp += (_, _) => { if (buttons.Length == 0) Close(); };
        _end.Interval = TimeSpan.FromSeconds(seconds);
        _end.Tick += (_, _) => { if (!IsMouseOver) Close(); };
        _end.Start();
        Closed += (_, _) => _end.Stop();
    }

    public static FrameworkElement Look(string text, (string Label, Action Do)[] buttons, bool keys, bool loud = false)
    {
        Brush R(string k) => (Brush)Application.Current.FindResource(k);
        var box = new StackPanel();
        box.Children.Add(new TextBlock { Text = text, TextWrapping = TextWrapping.Wrap, MaxWidth = loud ? 320 : 250, FontSize = loud ? 21 : 13, FontWeight = loud ? FontWeights.Bold : FontWeights.Normal, LineHeight = loud ? 28 : 19.5, Foreground = R("Text"), FlowDirection = UiExt.SideOf(text) });
        if (buttons.Length > 0)
        {
            var row = new WrapPanel { Margin = new Thickness(0, 7, 0, 0) };
            foreach (var (label, act) in buttons)
            {
                var b = new Button { Content = label, Style = (Style)Application.Current.FindResource(row.Children.Count == 0 ? "Primary" : "Btn"), Padding = new Thickness(10, 3, 10, 3), Margin = new Thickness(0, 0, 8, 0), FontSize = 12 };
                b.Click += (_, _) => act();
                row.Children.Add(b);
            }
            if (keys) row.Children.Add(new TextBlock { Text = App.AskName(((App)Application.Current).Settings), Foreground = R("Dim"), FontSize = 11.5, VerticalAlignment = VerticalAlignment.Center, FlowDirection = FlowDirection.LeftToRight });
            box.Children.Add(row);
        }
        return new Border { Background = R("Card"), BorderBrush = R("Accent"), BorderThickness = new Thickness(1.5), CornerRadius = new CornerRadius(14), Padding = new Thickness(12, 8, 12, 9), Margin = new Thickness(5), Child = box };
    }

    protected override void OnSourceInitialized(EventArgs e) { base.OnSourceInitialized(e); BuddyWindow.Quietly(new WindowInteropHelper(this).Handle, _hide); }

    /// <summary>On the side of the figure where there's room, level with its head.</summary>
    public void Beside(BuddyWindow v)
    {
        var h = new WindowInteropHelper(this).EnsureHandle();
        if (!IsVisible) { (Left, Top) = (-6000, 0); Show(); }
        UpdateLayout();
        var d = VisualTreeHelper.GetDpi(this);
        int w = (int)(ActualWidth * d.DpiScaleX), t = (int)(ActualHeight * d.DpiScaleY);
        var ((x, y), (vw, vh), m) = (v.Corner(), v.Pixels(), v.Monitor);
        int left = x + vw / 2 < m.Left + m.Width / 2 ? x + vw : x - w, top = Math.Clamp(y + vh / 3 - t / 2, m.Top + 8, Math.Max(m.Top + 8, m.Top + m.Height - t - 8));
        Native.SetWindowPos(h, Native.HWND_TOPMOST, left, top, 0, 0, Native.SWP_NOSIZE | Native.SWP_NOACTIVATE | 0x4000);
    }
}
