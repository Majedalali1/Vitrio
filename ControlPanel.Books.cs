using System.Windows;
using System.Windows.Controls;
using System.Windows.Controls.Primitives;
using System.Windows.Media;
using System.Windows.Threading;

namespace Vitrio;

/// <summary>The games whose pages are saved on this PC, so the assistant can answer without the internet.</summary>
public partial class ControlPanel
{
    DispatcherTimer? _bookClock;

    StackPanel BooksBox()
    {
        var box = new StackPanel();
        box.Children.Add(H2(Tr("المعلومات المحفوظة")));
        box.Children.Add(new TextBlock
        {
            Text = Tr("احفظ لعبتك وانت عالنت: ويكي اللعبة كامل، وأحسن أدلة اللاعبين على ستيم، وأسئلة اللاعبين وأجوبتها، وكلها بالعربي. بعدها طفي النت والعب، وV بيجاوبك من جهازك."),
            Style = (Style)FindResource("DimText"), TextWrapping = TextWrapping.Wrap, Margin = new Thickness(0, -4, 0, 12),
        });

        box.Children.Add(new TextBlock { Text = Tr("من وين يجاوب:"), Margin = new Thickness(0, 0, 0, 6) });
        var from = new UniformGrid { Columns = 2, Width = 420, HorizontalAlignment = HorizontalAlignment.Left };
        foreach (var (off, name) in new[] { (false, Tr("🌐 أونلاين")), (true, Tr("📚 أوفلاين")) })
        {
            bool offline = off;
            from.Children.Add(new Border { Background = (Brush)FindResource("Card2"), CornerRadius = (CornerRadius)FindResource("RoundGroup"), Margin = new Thickness(2), Child = SegButton(name, "aifrom", S.AiOffline == off, () => { S.AiOffline = offline; S.Save(); }) });
        }
        box.Children.Add(from);
        box.Children.Add(new TextBlock
        {
            Text = Tr("أونلاين: بيدوّر بالويكي والنت وفيديوهات يوتيوب، وإذا انقطع النت بيرجع للمحفوظ لحاله. أوفلاين: من المحفوظ على جهازك بس، وما بينبعت شي لبرا."),
            Style = (Style)FindResource("DimText"), TextWrapping = TextWrapping.Wrap, Margin = new Thickness(0, 6, 0, 0),
        });

        var list = new StackPanel { Margin = new Thickness(0, 10, 0, 0) };
        box.Children.Add(list);

        var add = new DockPanel { Margin = new Thickness(0, 12, 0, 0) };
        var pick = new Button { Style = (Style)FindResource("Primary"), Content = Tr("احفظ لعبة ▾"), Padding = new Thickness(16, 7, 16, 7), IsEnabled = GameAssistant.HasKey(S) || !GameBook.Arabic };
        DockPanel.SetDock(pick, Dock.Left);
        add.Children.Add(pick);
        var typed = new DockPanel { Margin = new Thickness(10, 0, 0, 0), Visibility = Visibility.Collapsed };
        var ok = new Button { Style = (Style)FindResource("Btn"), Content = Tr("احفظ"), Padding = new Thickness(12, 6, 12, 6), Margin = new Thickness(6, 0, 0, 0) };
        DockPanel.SetDock(ok, Dock.Right);
        var name2 = new TextBox { MinHeight = 34, VerticalContentAlignment = VerticalAlignment.Center, FlowDirection = FlowDirection.LeftToRight, MaxLength = 80, ToolTip = Tr("اسم اللعبة بالإنكليزي") };
        typed.Children.Add(ok);
        typed.Children.Add(name2);
        add.Children.Add(typed);
        box.Children.Add(add);

        int shown = -1;
        string shape = "";
        var rows = new List<BookLine>();
        void Start(string game, string exe)
        {
            if (game.Trim() == "") return;
            BookKeeper.Want(GameBook.Begin(game.Trim(), exe));
            Fill();
        }
        ok.Click += (_, _) => { Start(name2.Text, ""); name2.Text = ""; typed.Visibility = Visibility.Collapsed; };
        pick.Click += async (_, _) =>
        {
            pick.IsEnabled = false;
            var games = _games ?? await Task.Run(() => GameLibrary.Scan(S));
            pick.IsEnabled = true;
            var have = GameBook.All().Select(b => b.Info.Game).ToHashSet(StringComparer.OrdinalIgnoreCase);
            var menu = NewMenu();
            foreach (var g in games.Where(g => !have.Contains(g.Name)).OrderByDescending(g => g.LastPlayed ?? DateTime.MinValue).Take(25))
            {
                var game = g;
                var item = new MenuItem { Header = g.Name };
                item.Click += (_, _) => Start(game.Name, game.Exe == null ? "" : System.IO.Path.GetFileNameWithoutExtension(game.Exe));
                menu.Items.Add(item);
            }
            var other = new MenuItem { Header = Tr("لعبة تانية، بكتب اسمها…") };
            other.Click += (_, _) => { typed.Visibility = Visibility.Visible; name2.Focus(); };
            menu.Items.Add(other);
            menu.PlacementTarget = pick;
            menu.Placement = PlacementMode.Bottom;
            menu.IsOpen = true;
        };

        if (GameBook.Arabic) box.Children.Add(new TextBlock
        {
            Text = Tr("الترجمة بتستعمل حدك المجاني اليومي بجيميناي (من نماذج غير اللي بتجاوب أسئلتك)، فاللعبة الكبيرة ممكن بدها أكتر من يوم. مشانها بتنبعت نصوص الصفحات لـ Google، وصور شاشتك لا."),
            Style = (Style)FindResource("DimText"), TextWrapping = TextWrapping.Wrap, Margin = new Thickness(0, 10, 0, 0),
        });

        void Fill()
        {
            shown = BookKeeper.Version;
            var books = GameBook.All();
            // The rows are only made anew when their buttons change; otherwise just the numbers and the bar move.
            string now = string.Join('|', books.Select(b => (b.Dir, BookKeeper.Done(b.Info), b.Info.Wanted, BookPack.MapsMissing(b.Dir).Count > 0, BookPack.Loading?.Dir == b.Dir)));
            if (now == shape) { for (int n = 0; n < rows.Count; n++) rows[n].Show(books[n]); return; }
            shape = now;
            rows = books.Select(b => BookRow(b, () => { shape = ""; Fill(); })).ToList();
            list.Children.Clear();
            foreach (var r in rows) list.Children.Add(r.Row);
        }
        Fill();
        // The first time, the games that come with the program still have to be put in their place.
        _ = Task.Run(BookPack.Ready).ContinueWith(_ => Fill(), TaskScheduler.FromCurrentSynchronizationContext());
        _bookClock?.Stop();
        _bookClock = new DispatcherTimer { Interval = TimeSpan.FromSeconds(0.5) };
        _bookClock.Tick += (_, _) =>
        {
            if (!IsLoaded) _bookClock?.Stop();
            else if (box.IsVisible)
            {
                if (shown != BookKeeper.Version || (BookPack.Loading != null) != rows.Any(r => r.Maps != null)) Fill();
                foreach (var r in rows) r.Maps?.Invoke();
            }
        };
        _bookClock.Start();

        // On the game's own map.
        box.Children.Add(new TextBlock { Text = Tr("على خريطة اللعبة"), FontWeight = FontWeights.SemiBold, Margin = new Thickness(0, 20, 0, 2) });
        box.Children.Add(new TextBlock
        {
            Text = Tr("افتح الخريطة جوا اللعبة، وبيبين عليها وين كل شي. وإذا سألت «وين…» بيحط دائرة خضرا عليه. بيتعرف على الخريطة من صورة الشاشة بس، وما بيلمس ملفات اللعبة ولا ذاكرتها. هلق للعبة ELDEN RING."),
            Style = (Style)FindResource("DimText"), TextWrapping = TextWrapping.Wrap,
        });
        var kinds = new WrapPanel { Margin = new Thickness(0, 8, 0, 0), IsEnabled = S.AiMap };
        var on = Switch(Tr("أشّر على خريطة اللعبة"), S.AiMap, v => { S.AiMap = v; kinds.IsEnabled = v; S.Save(); });
        on.Margin = new Thickness(0, 10, 0, 0);
        box.Children.Add(on);
        foreach (var g in GamePlaces.Groups)
        {
            var group = g;
            var label = new StackPanel { Orientation = Orientation.Horizontal };
            label.Children.Add(new System.Windows.Shapes.Ellipse { Width = 9, Height = 9, Margin = new Thickness(0, 0, 7, 0), VerticalAlignment = VerticalAlignment.Center, Fill = new SolidColorBrush((Color)ColorConverter.ConvertFromString(g.Color)) });
            label.Children.Add(new TextBlock { Text = g.Label, VerticalAlignment = VerticalAlignment.Center, Foreground = (Brush)FindResource("Text") });
            var tick = new CheckBox { Style = (Style)FindResource("Tick"), IsChecked = S.AiMapShow.Contains(g.Key), VerticalAlignment = VerticalAlignment.Center, Margin = new Thickness(0, 0, 9, 0) };
            System.Windows.Automation.AutomationProperties.SetName(tick, g.Label);
            tick.Click += (_, _) => { S.AiMapShow = S.AiMapShow.Where(k => k != group.Key).Concat(tick.IsChecked == true ? new[] { group.Key } : Array.Empty<string>()).ToList(); S.Save(); };
            label.Children.Insert(0, tick);
            label.Background = Brushes.Transparent;
            label.Cursor = System.Windows.Input.Cursors.Hand;
            label.Margin = new Thickness(0, 5, 0, 5);
            label.Width = 190;
            label.MouseLeftButtonUp += (_, _) => { tick.IsChecked = tick.IsChecked != true; tick.RaiseEvent(new RoutedEventArgs(ButtonBase.ClickEvent)); };
            kinds.Children.Add(label);
        }
        box.Children.Add(kinds);
        return box;
    }

    /// <summary>A saved game in the list: its row, how to show it again as it is now, and the bar of the map pictures while they come.</summary>
    sealed record BookLine(FrameworkElement Row, Action<GameBook> Show, Action? Maps);

    /// <summary>A bar that glides to where it is now, with the percentage beside it.</summary>
    (FrameworkElement Line, Action<double> To) Progress()
    {
        var bar = new ProgressBar { Style = (Style)FindResource("Meter"), Maximum = 1, VerticalAlignment = VerticalAlignment.Center, Foreground = (Brush)FindResource("Accent") };
        var said = new TextBlock { FontWeight = FontWeights.SemiBold, Width = 44, Margin = new Thickness(8, 0, 0, 0), TextAlignment = TextAlignment.Right, VerticalAlignment = VerticalAlignment.Center, FlowDirection = FlowDirection.LeftToRight };
        var line = new DockPanel { Margin = new Thickness(0, 6, 0, 0) };
        DockPanel.SetDock(said, Dock.Right);
        line.Children.Add(said);
        line.Children.Add(bar);
        double at = -1;
        return (line, to =>
        {
            if (to == at) return;
            bool first = at < 0;
            at = to;
            said.Text = $"{Math.Floor(to * 100):0}%";
            if (first) bar.Value = to;
            else bar.BeginAnimation(RangeBase.ValueProperty, new System.Windows.Media.Animation.DoubleAnimation(to, TimeSpan.FromMilliseconds(450)));
        });
    }

    BookLine BookRow(GameBook b, Action again)
    {
        var i = b.Info;
        bool done = BookKeeper.Done(i);
        var row = new DockPanel { Margin = new Thickness(0, 8, 0, 0) };
        Button Small(string text, Func<Task> act)
        {
            var x = new Button { Style = (Style)FindResource("Btn"), Content = text, Padding = new Thickness(12, 5, 12, 5), Margin = new Thickness(6, 0, 0, 0), VerticalAlignment = VerticalAlignment.Center };
            x.Click += async (_, _) => { x.IsEnabled = false; await act(); again(); };
            DockPanel.SetDock(x, Dock.Right);
            return x;
        }
        bool loading = BookPack.Loading?.Dir == b.Dir, maps = !loading && BookPack.MapsMissing(b.Dir).Count > 0;
        if (!loading) row.Children.Add(Small(Tr("احذف"), async () =>
        {
            if (MessageBox.Show(this, Tf($"رح تنحذف المعلومات المحفوظة عن «{i.Game}» ({SaveBackups.Size(b.Size)}). محادثاتك ما بتتأثر. كمّل؟"), "Vitrio", MessageBoxButton.YesNo, MessageBoxImage.Question) != MessageBoxResult.Yes) return;
            await BookKeeper.Delete(b.Dir);
        }));
        if (!done) row.Children.Add(i.Wanted ? Small(Tr("وقّف"), () => BookKeeper.Leave(b.Dir)) : Small(Tr("كمّل"), () => { BookKeeper.Want(b); return Task.CompletedTask; }));
        if (maps) row.Children.Add(Small(Tr("نزّل صور الخريطة"), async () =>
        {
            try { await BookPack.FetchMaps(b.Dir, i.Host); }
            catch (Exception e) when (e is System.Net.Http.HttpRequestException or OperationCanceledException or System.IO.IOException or System.IO.InvalidDataException or NotSupportedException) { App.Note(e); MessageBox.Show(this, Tr("ما زبط التنزيل. تأكد من النت وجرّب مرة تانية."), "Vitrio"); }
        }));
        TextBlock Dim(string text = "") => new() { Text = text, Style = (Style)FindResource("DimText"), TextWrapping = TextWrapping.Wrap };
        var lines = new StackPanel();
        lines.Children.Add(new TextBlock { Text = i.Game, FontWeight = FontWeights.SemiBold, TextTrimming = TextTrimming.CharacterEllipsis });
        TextBlock state = Dim(), why = Dim();
        lines.Children.Add(state);
        var (line, to) = Progress();
        if (!done) { lines.Children.Add(line); lines.Children.Add(why); }

        void Show(GameBook book)
        {
            var n = book.Info;
            if (done) { state.Text = n.Pages == 0 ? Tr("ما لقيت معلومات عن هاللعبة. تأكد من الاسم بالإنكليزي.") : Tf($"✓ جاهزة بلا نت  ·  {n.Pages} صفحة  ·  {SaveBackups.Size(book.Size)}"); return; }
            bool now = BookKeeper.Now == book.Dir;
            var (arabic, part) = BookKeeper.Step(n);
            to(part);
            string step = !GameBook.Arabic ? "" : arabic ? Tr("الخطوة 2 من 2  ·  ") : Tr("الخطوة 1 من 2  ·  ");
            if (arabic)
            {
                int left = Math.Max(0, n.Pages - n.Cards);
                state.Text = step + Tf($"الترجمة للعربي: {n.Cards} من {n.Pages} صفحة") + (now && BookKeeper.Speed > 0.5 ? Tf($"  ·  ضل حوالي {Math.Max(1, (int)Math.Ceiling(left / BookKeeper.Speed))} دقيقة") : "");
            }
            else state.Text = step + (n.WikiDone ? Tf($"تنزيل أدلة وأسئلة اللاعبين  ·  {n.Pages} صفحة لهلق") : n.Expected > 0 ? Tf($"تنزيل الصفحات: {n.Pages} من حوالي {n.Expected}") : Tf($"تنزيل الصفحات: {n.Pages}"));
            // Only what the step doesn't say already: why it stands still.
            string said = now || n.Wanted && BookKeeper.Said != "" ? BookKeeper.Said : n.Wanted ? Tr("بالدور.") : Tr("واقف. اللي تنزّل فيك تستعمله من هلق.");
            why.Text = said == Tr("عم ينزّل الصفحات…") || said == Tr("عم يترجم للعربي…") ? "" : said;
            why.Visibility = why.Text == "" ? Visibility.Collapsed : Visibility.Visible;
        }
        Show(b);

        Action? coming = null;
        if (maps) lines.Children.Add(Dim(Tr("ليأشّرلك على الخريطة بدو صورتها من الويكي مرة وحدة (حوالي 28 ميجا).")));
        if (loading)
        {
            var (bar, move) = Progress();
            var much = Dim();
            much.Margin = new Thickness(0, 4, 0, 0);
            lines.Children.Add(much);
            lines.Children.Add(bar);
            coming = () =>
            {
                if (BookPack.Loading is not { } l) return;
                double got = l.Got / 1048576.0, all = l.All / 1048576.0;
                move(l.All > 0 ? Math.Min(1, l.Got / (double)l.All) : 0);
                much.Text = l.All == 0 ? Tr("تنزيل صور الخريطة…") : l.Got >= l.All ? Tr("نزلت صور الخريطة، عم يجهّزها…") : Tf($"تنزيل صور الخريطة: {got:0.0} من {all:0.0} ميجا");
            };
            coming();
        }
        row.Children.Add(lines);
        return new(row, Show, coming);
    }
}
