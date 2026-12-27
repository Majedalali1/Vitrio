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
            _book = await Task.Run(() => GameBook.Of(name, exe) is { HasText: true } b ? b : null);
            _win = new BuddyWindow(_s);
            _win.Clicked += () => _host.ToggleAssistant(ask: false);
            _win.Asked += Menu;
            _win.Moved += () => { _s.Save(); _bubble?.Beside(_win!); };
            _win.Place(fg.Monitor);
            _win.Show();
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
                _next = Later(++_still > 4 && !here ? Quiet : here ? Reading * 3 : Usual);
                if (_still > 4) win.Feel(BuddyMood.Sleep);
                return;
            }
            (_last, _still) = (sketch, 0);

            var seen = here ? await Gently(() => _book!.Look(picture)) : await Task.Run(() => GameAssistant.Look(_s, _game, picture, chat, watcher, ct), ct);
            ct.ThrowIfCancellationRequested();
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
            else if (move.Say != "")
            {
                win.Feel(move.Cheer ? BuddyMood.Happy : BuddyMood.Talk);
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
        _bubble?.Close();
        if (more != null) buttons = new[] { (Tr("التفاصيل"), more) };
        _bubble = new Bubble(text, buttons, seconds > 0 ? seconds : Math.Clamp(4 + text.Length / 12.0, 6, 15), more != null, _s.HideFromCapture);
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
        Figure = new Buddy(Math.Clamp(s.AiBuddySize, 48, 140)) { RenderTransform = _sink };
        (WindowStyle, AllowsTransparency, Background, Topmost, ShowInTaskbar, ShowActivated, Focusable, ResizeMode, Title) = (WindowStyle.None, true, Brushes.Transparent, true, false, false, false, ResizeMode.NoResize, "Vitrio V");
        MouseEnter += (_, _) => Tuck();
        MouseLeave += (_, _) => Tuck();
        (Width, Height, Content, Cursor, FlowDirection) = (Figure.Width, Figure.Height, Figure, Cursors.Hand, FlowDirection.LeftToRight);
        MouseLeftButtonDown += (_, _) => { (_down, _dragged, _from, _start) = (true, false, System.Windows.Forms.Cursor.Position, (_s.AiBuddyX, _s.AiBuddyY)); CaptureMouse(); };
        MouseMove += (_, _) =>
        {
            if (!_down) return;
            var now = System.Windows.Forms.Cursor.Position;
            if (!_dragged && Math.Abs(now.X - _from.X) + Math.Abs(now.Y - _from.Y) < 6) return;
            _dragged = true;
            _s.AiBuddyX = Math.Clamp(_start.X + (now.X - _from.X) / (double)Math.Max(1, _mon.Width), 0, 1);
            _s.AiBuddyY = Math.Clamp(_start.Y + (now.Y - _from.Y) / (double)Math.Max(1, _mon.Height), 0, 1);
            Place(_mon);
            Tuck();
        };
        MouseLeftButtonUp += (_, _) => { if (!_down) return; _down = false; ReleaseMouseCapture(); if (_dragged) Moved?.Invoke(); else Clicked?.Invoke(); };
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

    /// <summary>At the bottom of the screen it sinks until only its head looks over the edge, as long as it's just watching.</summary>
    void Tuck()
    {
        bool down = !_speaking && !IsMouseOver && _s.AiBuddyY > 0.97 && Figure.Mood is BuddyMood.Watch or BuddyMood.Look or BuddyMood.Sleep or BuddyMood.Idle;
        double to = down ? Figure.Height * Under : 0;
        if (down == _tucked && Math.Abs((double)_sink.GetAnimationBaseValue(TranslateTransform.YProperty) - to) < 0.5) return;
        _tucked = down;
        var move = new System.Windows.Media.Animation.DoubleAnimation(_sink.Y, to, TimeSpan.FromMilliseconds(320)) { EasingFunction = new System.Windows.Media.Animation.CubicEase(), FillBehavior = System.Windows.Media.Animation.FillBehavior.Stop };
        System.Windows.Media.Animation.Timeline.SetDesiredFrameRate(move, 45);
        _sink.Y = to;
        _sink.BeginAnimation(TranslateTransform.YProperty, move);
    }

    public bool Tucked => _tucked;

    const uint Async = 0x4000; // the game's window is never waited for

    /// <summary>To its spot on this screen, kept as a share of it so another resolution doesn't lose it.</summary>
    public void Place(Native.RECT mon)
    {
        _mon = mon;
        var (w, h) = Pixels();
        Native.SetWindowPos(Handle, Native.HWND_TOPMOST, mon.Left + (int)((mon.Width - w) * _s.AiBuddyX), mon.Top + (int)((mon.Height - h) * _s.AiBuddyY), 0, 0, Native.SWP_NOSIZE | Native.SWP_NOACTIVATE | Async);
    }

    public (int W, int H) Pixels() { var d = VisualTreeHelper.GetDpi(this); return ((int)(Width * d.DpiScaleX), (int)(Height * d.DpiScaleY)); }
    public (int X, int Y) Corner() { var (w, h) = Pixels(); return (_mon.Left + (int)((_mon.Width - w) * _s.AiBuddyX), _mon.Top + (int)((_mon.Height - h) * _s.AiBuddyY)); }
    public Native.RECT Monitor => _mon;
    public void OnTop() => Native.SetWindowPos(Handle, Native.HWND_TOPMOST, 0, 0, 0, 0, Native.SWP_NOSIZE | 0x2 /* NOMOVE */ | Native.SWP_NOACTIVATE | Async);
}

/// <summary>What it says, beside it. Goes away by itself; stays while the mouse is on it.</summary>
public sealed class Bubble : Window
{
    readonly DispatcherTimer _end = new();
    readonly bool _hide;

    public Bubble(string text, (string Label, Action Do)[] buttons, double seconds, bool keys, bool hide)
    {
        _hide = hide;
        (WindowStyle, AllowsTransparency, Background, Topmost, ShowInTaskbar, ShowActivated, Focusable, ResizeMode, Title) = (WindowStyle.None, true, Brushes.Transparent, true, false, false, false, ResizeMode.NoResize, "Vitrio V");
        (SizeToContent, FontFamily, FlowDirection) = (SizeToContent.WidthAndHeight, (FontFamily)Application.Current.FindResource("UiFont"), Dir);
        Content = Look(text, buttons.Select(b => (b.Label, (Action)(() => { Close(); b.Do(); }))).ToArray(), keys);
        MouseLeftButtonUp += (_, _) => { if (buttons.Length == 0) Close(); };
        _end.Interval = TimeSpan.FromSeconds(seconds);
        _end.Tick += (_, _) => { if (!IsMouseOver) Close(); };
        _end.Start();
        Closed += (_, _) => _end.Stop();
    }

    public static FrameworkElement Look(string text, (string Label, Action Do)[] buttons, bool keys)
    {
        Brush R(string k) => (Brush)Application.Current.FindResource(k);
        var box = new StackPanel();
        box.Children.Add(new TextBlock { Text = text, TextWrapping = TextWrapping.Wrap, MaxWidth = 250, FontSize = 13, LineHeight = 19.5, Foreground = R("Text"), FlowDirection = UiExt.SideOf(text) });
        if (buttons.Length > 0)
        {
            var row = new WrapPanel { Margin = new Thickness(0, 7, 0, 0) };
            foreach (var (label, act) in buttons)
            {
                var b = new Button { Content = label, Style = (Style)Application.Current.FindResource(row.Children.Count == 0 ? "Primary" : "Btn"), Padding = new Thickness(10, 3, 10, 3), Margin = new Thickness(0, 0, 8, 0), FontSize = 12 };
                b.Click += (_, _) => act();
                row.Children.Add(b);
            }
            if (keys) row.Children.Add(new TextBlock { Text = "Ctrl+Shift+A", Foreground = R("Dim"), FontSize = 11.5, VerticalAlignment = VerticalAlignment.Center, FlowDirection = FlowDirection.LeftToRight });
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
