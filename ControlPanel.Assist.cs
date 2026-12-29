using System.Diagnostics;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Controls.Primitives;
using System.Windows.Media;

namespace Vitrio;

/// <summary>The assistant's page: the Gemini key, how to get one, and how it behaves.</summary>
public partial class ControlPanel
{
    void BuildAssist()
    {
        AssistPage.Children.Clear();
        bool was = _loading;
        _loading = true;

        // V itself
        bool has = GameAssistant.HasKey(S);
        var vRow = new DockPanel();
        var fig = new Buddy(120) { Margin = new Thickness(0, 0, 18, 0), VerticalAlignment = VerticalAlignment.Top, Mood = S.AiBuddy && has ? BuddyMood.Watch : BuddyMood.Idle };
        DockPanel.SetDock(fig, Dock.Left);
        vRow.Children.Add(fig);
        var vBox = new StackPanel();
        vBox.Children.Add(H2(Tr("V، رفيقك باللعب")));
        vBox.Children.Add(new TextBlock { Text = Tr("بيقعد بزاوية الشاشة وبيتفرج معك. بيتذكر وين وصلت، ولما تعلق أو تخسر كذا مرة بيدوّر لحاله بالويكي والنت ويوتيوب وبيعطيك الحل."), TextWrapping = TextWrapping.Wrap, Margin = new Thickness(0, -4, 0, 10) });
        var on = new CheckBox { Style = (Style)FindResource("Switch"), IsChecked = S.AiBuddy && has, IsEnabled = has };
        on.Content = new TextBlock { Text = has ? Tr("خليه يتفرج معي") : Tr("خليه يتفرج معي (بدو مفتاح جيميناي، تحت)"), FontWeight = FontWeights.SemiBold };
        vBox.Children.Add(on);
        var how2 = new StackPanel { Margin = new Thickness(0, 12, 0, 0), IsEnabled = has };
        how2.Children.Add(new TextBlock { Text = Tr("قديش يحكي لحاله:"), Margin = new Thickness(0, 0, 0, 6) });
        var talk = new UniformGrid { Columns = 3, Width = 420, HorizontalAlignment = HorizontalAlignment.Left };
        foreach (var (id, name) in new[] { ("quiet", Tr("ساكت")), ("help", Tr("بس لما يفيدني")), ("chat", Tr("بيضل يحكي معي")) })
        {
            var level = id;
            talk.Children.Add(new Border { Background = (Brush)FindResource("Card2"), CornerRadius = (CornerRadius)FindResource("RoundGroup"), Margin = new Thickness(2), Child = SegButton(name, "aitalk", S.AiTalk == id, () => { S.AiTalk = level; S.Save(); }) });
        }
        how2.Children.Add(talk);
        how2.Children.Add(new TextBlock { Text = Tr("حجمه عالشاشة:"), Margin = new Thickness(0, 12, 0, 6) });
        var sizes = new UniformGrid { Columns = 3, Width = 420, HorizontalAlignment = HorizontalAlignment.Left };
        foreach (var (w, name) in new[] { (64, Tr("صغير")), (84, Tr("وسط")), (104, Tr("كبير")) })
        {
            int width = w;
            sizes.Children.Add(new Border { Background = (Brush)FindResource("Card2"), CornerRadius = (CornerRadius)FindResource("RoundGroup"), Margin = new Thickness(2), Child = SegButton(name, "aisize", S.AiBuddySize == w, () => { S.AiBuddySize = width; S.Save(); _host.CompanionChanged(); }) });
        }
        how2.Children.Add(sizes);
        var roam = new CheckBox { Style = (Style)FindResource("Switch"), IsChecked = S.AiBuddyRoam, Margin = new Thickness(0, 14, 0, 0) };
        roam.Content = new TextBlock { Text = Tr("يتحرك ويلعب: بيغيّر مكانه عالشاشة، بيطل من الأطراف وبيعمل حركات من وقت لوقت (مو بالمعارك)"), TextWrapping = TextWrapping.Wrap };
        roam.Click += (_, _) => { S.AiBuddyRoam = roam.IsChecked == true; S.Save(); };
        how2.Children.Add(roam);
        var fight = new CheckBox { Style = (Style)FindResource("Switch"), IsChecked = S.AiFight, Margin = new Thickness(0, 10, 0, 0) };
        fight.Content = new TextBlock { Text = Tr("يعيش المعركة معي: «عبّي دمك!»، «الستامينا خلصت!» (هلق بـ ELDEN RING بس، ومن شاشتك بلا نت)"), TextWrapping = TextWrapping.Wrap };
        fight.Click += (_, _) => { S.AiFight = fight.IsChecked == true; S.Save(); };
        how2.Children.Add(fight);
        var tease = new CheckBox { Style = (Style)FindResource("Switch"), IsChecked = S.AiTease, Margin = new Thickness(0, 10, 0, 0) };
        tease.Content = new TextBlock { Text = Tr("يمزح ويبهدلني: بيتمسخر عالعدو، بيضحك وبيبكي، وبيعصّب بالمزح إذا متت مرتين أو صفنت"), TextWrapping = TextWrapping.Wrap };
        tease.Click += (_, _) => { S.AiTease = tease.IsChecked == true; S.Save(); };
        how2.Children.Add(tease);
        vBox.Children.Add(how2);
        vBox.Children.Add(new TextBlock
        {
            Text = Tr("شو بينبعت: صورة صغيرة للعبة لـ Google كل دقيقة تقريباً، بس واللعبة قدامك. لما ياخد صورة بيصير الضو فوق راسه أبيض. بالخطة المجانية Google بتستعمل الصور لتحسين خدماتها، فإذا في شي خاص عالشاشة وقّفه.\nاسحبه بالماوس لتغيّر مكانه، واكبس عليه لتسأله، وبالزر اليمين بيوقف أو بيختفي. إذا خليته بأسفل الشاشة بينزل وبيضل راسه بس. بالماتشات ضد ناس حقيقيين ما بيعطي معلومات."),
            Style = (Style)FindResource("DimText"), TextWrapping = TextWrapping.Wrap, Margin = new Thickness(0, 12, 0, 0),
        });
        on.Click += (_, _) => { S.AiBuddy = on.IsChecked == true; S.Save(); _host.CompanionChanged(); fig.Mood = S.AiBuddy ? BuddyMood.Happy : BuddyMood.Idle; };
        vRow.Children.Add(vBox);
        AssistPage.Children.Add(Card(vRow));

        // Which key opens it
        var askBox = new DockPanel();
        var change = new Button { Style = (Style)FindResource("Btn"), Padding = new Thickness(16, 7, 16, 7), MinWidth = 120, VerticalAlignment = VerticalAlignment.Center, FontWeight = FontWeights.SemiBold, Content = App.AskName(S), FlowDirection = FlowDirection.LeftToRight };
        DockPanel.SetDock(change, Dock.Right);
        askBox.Children.Add(change);
        var askText = new StackPanel { Margin = new Thickness(0, 0, 14, 0) };
        askText.Children.Add(new TextBlock { Text = Tr("زر المساعد"), FontWeight = FontWeights.SemiBold });
        var askHint = new TextBlock { Text = Tr("بيفتح المساعد جوا اللعبة، والماوس بتطلع معه. اكبس على الزر لتغيّره."), Style = (Style)FindResource("DimText"), TextWrapping = TextWrapping.Wrap };
        askText.Children.Add(askHint);
        askBox.Children.Add(askText);
        bool waiting = false;
        void Settled() { waiting = false; change.Content = App.AskName(S); }
        change.Click += (_, _) => { waiting = true; change.Content = "…"; askHint.Text = Tr("اكبس هلق الزر اللي بدك ياه (Esc بيلغي)."); change.Focus(); };
        change.LostKeyboardFocus += (_, _) => { if (waiting) Settled(); };
        change.PreviewKeyDown += (_, e) =>
        {
            if (!waiting) return;
            e.Handled = true;
            var key = e.Key == System.Windows.Input.Key.System ? e.SystemKey : e.Key;
            if (key == System.Windows.Input.Key.Escape) { Settled(); return; }
            if (key is System.Windows.Input.Key.LeftCtrl or System.Windows.Input.Key.RightCtrl or System.Windows.Input.Key.LeftShift or System.Windows.Input.Key.RightShift
                or System.Windows.Input.Key.LeftAlt or System.Windows.Input.Key.RightAlt or System.Windows.Input.Key.LWin or System.Windows.Input.Key.RWin) return; // the rest is still to come
            var held = System.Windows.Input.Keyboard.Modifiers;
            int mods = (held.HasFlag(System.Windows.Input.ModifierKeys.Control) ? 2 : 0) | (held.HasFlag(System.Windows.Input.ModifierKeys.Shift) ? 4 : 0) | (held.HasFlag(System.Windows.Input.ModifierKeys.Alt) ? 1 : 0);
            // Alone only a key that writes nothing: a letter would be gone from every chat in the game.
            bool alone = key is >= System.Windows.Input.Key.F1 and <= System.Windows.Input.Key.F24 or System.Windows.Input.Key.Insert or System.Windows.Input.Key.Home or System.Windows.Input.Key.End
                or System.Windows.Input.Key.PageUp or System.Windows.Input.Key.PageDown or System.Windows.Input.Key.Pause or System.Windows.Input.Key.Scroll;
            if (mods is 0 or 4 && !alone) { askHint.Text = Tr("هالزر بينكتب فيه. اختار F1 لـ F12، أو كبسة مع Ctrl أو Alt."); return; }
            (S.AskKey, S.AskMods) = (System.Windows.Input.KeyInterop.VirtualKeyFromKey(key), mods);
            S.Save();
            _host.AskShortcut();
            askHint.Text = Tr("تمام، صار هاد زر المساعد.");
            Settled();
            change.Content = App.AskName(S);
        };
        AssistPage.Children.Add(Card(askBox));

        // The key
        var keyBox = new StackPanel();
        keyBox.Children.Add(H2(Tr("مفتاح جيميناي")));
        var state = new TextBlock
        {
            Text = has ? Tr("✓ في مفتاح محفوظ (مشفّر على هالجهاز، ما بيطلع لأي مكان غير Google).") : Tr("ما في مفتاح لسا."),
            Foreground = has ? (Brush)FindResource("Accent") : (Brush)FindResource("Warn"), TextWrapping = TextWrapping.Wrap, Margin = new Thickness(0, -4, 0, 10),
        };
        keyBox.Children.Add(state);
        var pass = new PasswordBox { Height = 34, VerticalContentAlignment = VerticalAlignment.Center, FlowDirection = FlowDirection.LeftToRight, Padding = new Thickness(8, 0, 8, 0),
            Background = (Brush)FindResource("Card2"), Foreground = (Brush)FindResource("Text"), BorderBrush = (Brush)FindResource("Stroke") };
        var result = new TextBlock { TextWrapping = TextWrapping.Wrap, Margin = new Thickness(0, 8, 0, 0), Visibility = Visibility.Collapsed };
        var save = new Button { Style = (Style)FindResource("Primary"), Content = Tr("احفظ وجرّب"), Margin = new Thickness(8, 0, 0, 0), Padding = new Thickness(14, 6, 14, 6) };
        var row = new DockPanel();
        DockPanel.SetDock(save, Dock.Right);
        row.Children.Add(save);
        row.Children.Add(pass);
        keyBox.Children.Add(row);
        var btns = new WrapPanel { Margin = new Thickness(0, 8, 0, 0) };
        var test = new Button { Style = (Style)FindResource("Btn"), Content = Tr("جرّب المفتاح المحفوظ"), Margin = new Thickness(0, 0, 8, 0), IsEnabled = has };
        var remove = new Button { Style = (Style)FindResource("Btn"), Content = Tr("امسح المفتاح"), IsEnabled = has };
        btns.Children.Add(test);
        btns.Children.Add(remove);
        keyBox.Children.Add(btns);
        keyBox.Children.Add(result);

        async void RunTest()
        {
            result.Visibility = Visibility.Visible;
            result.Foreground = (Brush)FindResource("Text");
            result.Text = Tr("عم يجرّب…");
            try
            {
                using var cts = new CancellationTokenSource(TimeSpan.FromSeconds(40));
                string r = await Task.Run(() => GameAssistant.Test(S, cts.Token));
                result.Text = r;
                result.Foreground = (Brush)FindResource("Accent");
            }
            catch (Exception ex)
            {
                result.Text = "✗ " + ex.Message;
                result.Foreground = (Brush)FindResource("Danger");
            }
        }
        save.Click += (_, _) =>
        {
            if (pass.Password.Trim().Length < 20) { result.Visibility = Visibility.Visible; result.Text = Tr("الصق المفتاح كامل (بيبلش عادة بـ AIza)."); result.Foreground = (Brush)FindResource("Warn"); return; }
            GameAssistant.SetKey(S, pass.Password);
            pass.Clear();
            state.Text = Tr("✓ في مفتاح محفوظ (مشفّر على هالجهاز، ما بيطلع لأي مكان غير Google).");
            state.Foreground = (Brush)FindResource("Accent");
            test.IsEnabled = remove.IsEnabled = true;
            RunTest();
        };
        test.Click += (_, _) => RunTest();
        remove.Click += (_, _) => { GameAssistant.SetKey(S, ""); BuildAssist(); };
        AssistPage.Children.Add(Card(keyBox));

        // How to get one
        var how = new StackPanel();
        how.Children.Add(H2(Tr("كيف بجيب مفتاح؟ (مجاني، دقيقتين)")));
        foreach (var step in new[]
        {
            Tr("1. افتح aistudio.google.com وفوت بحسابك على Google."),
            Tr("2. اكبس «Get API key» ← «Create API key»."),
            Tr("3. انسخ المفتاح (بيبلش بـ AIza…) والصقه فوق واكبس «احفظ وجرّب»."),
        })
            how.Children.Add(new TextBlock { Text = step, TextWrapping = TextWrapping.Wrap, Margin = new Thickness(0, 2, 0, 2) });
        var open = new Button { Style = (Style)FindResource("Btn"), Content = Tr("افتح AI Studio"), HorizontalAlignment = HorizontalAlignment.Left, Margin = new Thickness(0, 10, 0, 0) };
        open.Click += (_, _) => { try { Process.Start(new ProcessStartInfo("https://aistudio.google.com/apikey") { UseShellExecute = true })?.Dispose(); } catch { } };
        how.Children.Add(open);
        how.Children.Add(new TextBlock
        {
            Text = Tr("كل واحد بيحط مفتاحه: إذا عطيت البرنامج لحدا، أسئلته بتنحسب على حده المجاني هو. بالخطة المجانية Google بتستعمل اللي بينبعت لتحسين خدماتها، فالبرنامج بيبعت صورة نافذة اللعبة بس."),
            Style = (Style)FindResource("DimText"), TextWrapping = TextWrapping.Wrap, Margin = new Thickness(0, 10, 0, 0),
        });
        AssistPage.Children.Add(Card(how));

        // Behaviour
        var beh = new StackPanel();
        beh.Children.Add(H2(Tr("كيف يجاوب")));
        beh.Children.Add(new TextBlock { Text = Tr("قديش يحرقلك:"), Margin = new Thickness(0, 0, 0, 6) });
        var spoil = new UniformGrid { Columns = 3, Width = 420, HorizontalAlignment = HorizontalAlignment.Left };
        foreach (var (id, name) in new[] { ("hint", Tr("تلميح بس")), ("explain", Tr("شرح")), ("full", Tr("الحل كامل")) })
        {
            var level = id;
            var rb = SegButton(name, "aispoilp", S.AiSpoiler == id, () => { S.AiSpoiler = level; S.Save(); });
            spoil.Children.Add(new Border { Background = (Brush)FindResource("Card2"), CornerRadius = (CornerRadius)FindResource("RoundGroup"), Margin = new Thickness(2), Child = rb });
        }
        beh.Children.Add(spoil);
        var auto = new CheckBox { Style = (Style)FindResource("Switch"), IsChecked = S.AiAutoAsk, Margin = new Thickness(0, 14, 0, 0) };
        var al = new StackPanel();
        al.Children.Add(new TextBlock { Text = Tr("اسأل لحاله «شو لازم اعمل هون؟» لما اكبس الاختصار"), FontWeight = FontWeights.SemiBold });
        al.Children.Add(new TextBlock { Text = Tr("بلا ما تحتاج الماوس بنص اللعب. طفيه إذا بدك تختار السؤال بنفسك."), Style = (Style)FindResource("DimText"), TextWrapping = TextWrapping.Wrap });
        auto.Content = al;
        auto.Click += (_, _) => { S.AiAutoAsk = auto.IsChecked == true; S.Save(); };
        beh.Children.Add(auto);

        var guide = new StackPanel { Margin = new Thickness(0, 14, 0, 0) };
        guide.Children.Add(new TextBlock { Text = Tr("🎬 جاوبني من ختمة على يوتيوب"), FontWeight = FontWeights.SemiBold });
        guide.Children.Add(new TextBlock { Text = Tr("افتح المساعد جوا اللعبة، واكبس «🎬 الختمة» والصق رابط البلاي ليست. لكل لعبة ختمتها. بعدها لما تسأل بيلاقي الفيديو والمقطع اللي فيه نفس المكان وبيجاوبك منه."), Style = (Style)FindResource("DimText"), TextWrapping = TextWrapping.Wrap });
        beh.Children.Add(guide);

        var voice = new StackPanel { Margin = new Thickness(0, 14, 0, 0) };
        voice.Children.Add(new TextBlock { Text = Tr("🎤 اسأل بصوتك (بدها سماعات)"), FontWeight = FontWeights.SemiBold });
        voice.Children.Add(new TextBlock { Text = Tr("مطفي بالأول، لأن صوت اللعبة من السبيكر بيدخل عالمايك. إذا شغّلته: ضل كابس زر المساعد واحكي سؤالك، واترك لما تخلص. المايك ما بيشتغل إلا وانت كابس (أو لما تكبس زر المايك)، والصوت بينبعت لـ Google ليصير كتابة، وما بينحفظ على جهازك."), Style = (Style)FindResource("DimText"), TextWrapping = TextWrapping.Wrap });
        var speak = new CheckBox { Style = (Style)FindResource("Switch"), IsChecked = S.AiMic, Margin = new Thickness(0, 14, 0, 0), Content = voice };
        voice.Margin = new Thickness(0);
        speak.Click += (_, _) => { S.AiMic = speak.IsChecked == true; S.Save(); };
        beh.Children.Add(speak);

        var model = AssistantWindow.ModelPicker(S);
        model.Margin = new Thickness(0, 14, 0, 0);
        beh.Children.Add(model);
        AssistPage.Children.Add(Card(beh));

        var rings = new CheckBox { Style = (Style)FindResource("Switch"), IsChecked = S.AiMarkGame, Margin = new Thickness(0, 14, 0, 0) };
        var rl = new StackPanel();
        rl.Children.Add(new TextBlock { Text = Tr("ارسم الدائرة فوق اللعبة نفسها"), FontWeight = FontWeights.SemiBold });
        rl.Children.Add(new TextBlock { Text = Tr("لما يدلّك على مكان، بتطلع الدائرة 7 ثواني فوق اللعبة كمان، مو بس بالشات. مضبوطة طالما ما حرّكت الكاميرا أو الخريطة."), Style = (Style)FindResource("DimText"), TextWrapping = TextWrapping.Wrap });
        rings.Content = rl;
        rings.Click += (_, _) => { S.AiMarkGame = rings.IsChecked == true; S.Save(); };
        beh.Children.Insert(beh.Children.IndexOf(guide), rings);

        var chats = new StackPanel();
        AssistPage.Children.Insert(has ? 1 : AssistPage.Children.Count, Card(chats)); // right after V, once it's set up
        AssistPage.Children.Insert(has ? 1 : AssistPage.Children.Count, Card(BooksBox()));
        _ = FillChats(chats);

        // Performance / how it works
        var perf = new StackPanel();
        perf.Children.Add(H2(Tr("على الأداء")));
        perf.Children.Add(new TextBlock
        {
            Text = Tr("ما في موديل عم يشتغل على كرتك: التفكير كله على سيرفرات Google. إذا V مطفي، ما في شي بالخلفية، وبتنأخد صورة وحدة بس لما تكبس الاختصار. إذا V شغال، بياخد صورة صغيرة كل دقيقة تقريباً بأقل أولوية، وإذا ما تغيّر شي عالشاشة ما بيبعتها.\n\nلما يحتاج معلومة بيدوّر لحاله: ويكي اللعبة، ومواقع النت، وفيديوهات يوتيوب، وبيعرضلك المصادر تحت الجواب.\n\nإذا اللعبة على Fullscreen حصري الصورة بتطلع سودا: خليها Borderless."),
            Style = (Style)FindResource("DimText"), TextWrapping = TextWrapping.Wrap,
        });
        if (S.AiWikis.Count > 0)
            perf.Children.Add(new TextBlock { Text = Tr("الويكيات اللي لقاها: ") + string.Join(Tr("، "), S.AiWikis.Values.Distinct()), Style = (Style)FindResource("DimText"), TextWrapping = TextWrapping.Wrap, Margin = new Thickness(0, 8, 0, 0), FlowDirection = FlowDirection.LeftToRight });
        AssistPage.Children.Add(Card(perf));

        _loading = was;
    }

    /// <summary>The saved conversations, one row per game. This is the only place they can be deleted.</summary>
    async Task FillChats(StackPanel box)
    {
        List<AiChatInfo> all;
        try { all = await Task.Run(AiChats.List); } catch { all = new(); }
        box.Children.Clear();
        box.Children.Add(H2(Tr("المحادثات المحفوظة")));
        box.Children.Add(new TextBlock
        {
            Text = all.Count == 0 ? Tr("لسا ما في محادثات. أول ما تسأل المساعد بلعبة، بتنحفظ هون باسمها.")
                : Tf($"كل لعبة إلها محادثتها، وبيتذكرها لما ترجع. ما بتنحذف إلا إذا حذفتها من هون. المجموع {SaveBackups.Size(all.Sum(c => c.Size))}."),
            Style = (Style)FindResource("DimText"), TextWrapping = TextWrapping.Wrap, Margin = new Thickness(0, -4, 0, 8),
        });
        foreach (var c in all)
        {
            var info = c;
            var row = new DockPanel { Margin = new Thickness(0, 6, 0, 0) };
            var del = new Button { Style = (Style)FindResource("Btn"), Content = Tr("احذف"), Padding = new Thickness(12, 5, 12, 5), Margin = new Thickness(6, 0, 0, 0), VerticalAlignment = VerticalAlignment.Center };
            var see = new Button { Style = (Style)FindResource("Btn"), Content = Tr("افتح"), Padding = new Thickness(12, 5, 12, 5), VerticalAlignment = VerticalAlignment.Center };
            DockPanel.SetDock(del, Dock.Right);
            DockPanel.SetDock(see, Dock.Right);
            row.Children.Add(del);
            row.Children.Add(see);
            var text = new StackPanel();
            text.Children.Add(new TextBlock { Text = info.Game, FontWeight = FontWeights.SemiBold, TextTrimming = TextTrimming.CharacterEllipsis });
            text.Children.Add(new TextBlock { Text = info.Questions == 0 ? Tr("رابط ختمة بس، لسا ما في أسئلة") : Tf($"{info.Questions} سؤال  ·  آخر مرة {info.Last:yyyy/MM/dd}  ·  {SaveBackups.Size(info.Size)}"), Style = (Style)FindResource("DimText") });
            row.Children.Add(text);
            see.Click += (_, _) => _host.OpenAssistantChat(info.Dir);
            del.Click += async (_, _) =>
            {
                if (MessageBox.Show(this, Tf($"رح تنحذف كل محادثة «{info.Game}» مع صورها نهائياً، وما بترجع. كمّل؟"), "Vitrio", MessageBoxButton.YesNo, MessageBoxImage.Warning) != MessageBoxResult.Yes) return;
                try { _host.DeleteAssistantChat(info.Dir); }
                catch (Exception ex) { MessageBox.Show(this, Tr("ما زبط الحذف: ") + ex.Message, "Vitrio"); }
                await FillChats(box);
            };
            box.Children.Add(row);
        }
    }
}
