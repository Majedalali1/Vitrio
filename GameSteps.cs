using System.IO;
using System.Text;
using System.Text.Json;
using System.Text.RegularExpressions;

namespace Vitrio;

/// <summary>
/// The way through a game, written by hand: what to do at each part, how strong to be, what comes next, and how to beat
/// the bosses people get stuck at. What a wiki doesn't say, because it answers "what is this" and not "what now".
/// </summary>
public sealed class GameSteps
{
    public sealed record Stage(string Name, List<string> En, string Level, List<string> Do, string Next);
    public sealed record Boss(string En, List<string> Beat);
    /// <summary>What everybody asks and no single page answers: how to upgrade a weapon, more flasks, which weapon to begin with.</summary>
    public sealed record Basic(List<List<string>> Words, string Title, List<string> Say);

    /// <summary>The game shows its bars the way <see cref="FightEye"/> knows them.</summary>
    public bool Bars { get; init; }
    public List<Stage> Stages { get; init; } = new();
    /// <summary>What translations of the game call things, and their real names.</summary>
    public Dictionary<string, string> Names { get; init; } = new();
    public List<Basic> Basics { get; init; } = new();
    public List<Boss> Bosses { get; init; } = new();

    static readonly Dictionary<string, GameSteps?> _all = new();

    /// <summary>The guide for a saved game (its folder), null when nobody wrote one. In Arabic only.</summary>
    public static GameSteps? In(string dir)
    {
        if (Lang.Code == "en") return null;
        string id = Path.GetFileName(dir.TrimEnd('\\', '/'));
        lock (_all)
        {
            if (_all.TryGetValue(id, out var have)) return have;
            using var s = typeof(GameSteps).Assembly.GetManifestResourceStream("guide/" + id + ".json");
            return _all[id] = s == null ? null : JsonSerializer.Deserialize<GameSteps>(s, new JsonSerializerOptions { PropertyNameCaseInsensitive = true });
        }
    }

    /// <summary>Whether this game's bars can be followed, in any language.</summary>
    public static bool HasBars(string dir)
    {
        using var s = typeof(GameSteps).Assembly.GetManifestResourceStream("guide/" + Path.GetFileName(dir.TrimEnd('\\', '/')) + ".json");
        if (s == null) return false;
        using var doc = JsonDocument.Parse(s);
        return doc.RootElement.TryGetProperty("bars", out var b) && b.ValueKind == JsonValueKind.True;
    }

    static bool Same(string a, string b) => a.Equals(b, StringComparison.OrdinalIgnoreCase);

    /// <summary>The part of the game a place, boss or thing belongs to.</summary>
    public Stage? At(string? place, string dir)
    {
        if (string.IsNullOrWhiteSpace(place)) return null;
        if (Stages.FirstOrDefault(s => s.En.Any(e => Same(e, place))) is { } known) return known;
        // Not written down here: the region it's in says the rest.
        var spot = GamePlaces.In(dir)?.All.Where(p => Same(p.Name, place) || Same(p.Where, place) || Same(p.Near, place)).Take(40).ToList();
        if (spot is not { Count: > 0 } || spot.Select(p => p.Region).Distinct().Count() > 1) return null;
        return Stages.FirstOrDefault(s => s.En.Any(e => Same(e, spot[0].Where))) ?? Stages.FirstOrDefault(s => s.En.Any(e => Same(e, spot[0].Region)));
    }

    /// <summary>The part somebody means by "I'm at the castle".</summary>
    public Stage? Said(string question)
    {
        var words = BookWords.Of(question);
        if (words.Count == 0) return null;
        var best = Stages.Select(s => (Stage: s, Fit: s.En.Append(s.Name).Max(n => BookWords.Name(words, n)))).MaxBy(x => x.Fit);
        return best.Fit >= 0.55 ? best.Stage : null;
    }

    /// <summary>The names as this game's players say them, put right in a question.</summary>
    public string Named(string question)
    {
        string plain = BookWords.Plain(question);
        foreach (var (said, real) in Names.OrderByDescending(n => n.Key.Length))
            plain = Regex.Replace(plain, @"(?<!\p{L})(و|ب|ل|ال|بال|هال)?" + Regex.Escape(BookWords.Plain(said)) + @"(?!\p{L})", " " + real + " ");
        return plain == BookWords.Plain(question) ? question : plain.Trim();
    }

    /// <summary>The answer to one of the questions everybody has.</summary>
    public string? Known(string question)
    {
        // About a certain boss it's his page that helps.
        var own = BookWords.Of(question);
        if (own.Count > 0 && Bosses.Any(b => BookWords.Name(own, b.En) >= 0.4)) return null;
        var words = Regex.Matches(BookWords.Plain(question), @"[\p{L}\p{N}]+").Select(m => m.Value).ToList();
        // Every idea of it has to be there, in whatever words; the one that needs most of them fits best.
        var best = Basics.Where(b => b.Words.All(g => g.Any(k => words.Any(w => Loose.Means(w, k))))).OrderByDescending(b => b.Words.Count).FirstOrDefault();
        return best == null ? null : "**" + best.Title + "**\n\n- " + string.Join("\n- ", best.Say);
    }

    public Boss? Of(IEnumerable<string> names) => Bosses.FirstOrDefault(b => names.Any(n => Same(n, b.En)));

    public Stage? After(Stage s) => Stages.IndexOf(s) is >= 0 and var i && i + 1 < Stages.Count ? Stages[i + 1] : null;

    public string Say(Stage s)
    {
        var sb = new StringBuilder("**").Append(s.Name).Append("**\n");
        sb.Append(Tr("ليفل مناسب: ")).Append(s.Level).Append("\n\n");
        foreach (var d in s.Do) sb.Append("- ").Append(d).Append('\n');
        return sb.Append("\n**").Append(Tr("بعدها:")).Append("** ").Append(s.Next).ToString();
    }

    /// <summary>One sentence for the companion to say when the player arrives somewhere; "" when there's nothing worth it.</summary>
    public string Hint(string place, string dir, IReadOnlyCollection<string> said)
    {
        var tips = Bosses.FirstOrDefault(b => Same(b.En, place))?.Beat ?? At(place, dir)?.Do;
        return tips?.FirstOrDefault(t => !said.Contains(t)) ?? "";
    }
}

/// <summary>What a question means, however it's written: typing mistakes, missing letters, words run together.</summary>
public static class Loose
{
    // Letters people swap because they sound alike, look alike, or lie next to each other.
    static readonly string[] Near = { "غجقكگ", "تطةثه", "دذضظ", "سصزظث", "حهخ", "اويىءئؤ", "عغ", "فقڤ", "بينتث", "gjq", "ckq", "szx", "aeiouy", "bpv", "dt", "fv", "mn" };
    static bool Soft(char c) => "اويىءئؤهعaeiouyh".Contains(c);
    static double Swap(char a, char b) => a == b ? 0 : Near.Any(n => n.Contains(a) && n.Contains(b)) ? 0.45 : 1;

    /// <summary>How far apart two words are: 0 = the same, about 1 = one wrong letter.</summary>
    public static double Apart(string a, string b, double most = 3)
    {
        if (a == b) return 0;
        if (Math.Abs(a.Length - b.Length) > 2) return 9;
        var d = new double[a.Length + 1, b.Length + 1];
        double Gone(string w, int i) => i > 0 && w[i] == w[i - 1] ? 0.25 : Soft(w[i]) ? 0.45 : 1;
        for (int i = 1; i <= a.Length; i++) d[i, 0] = d[i - 1, 0] + Gone(a, i - 1);
        for (int j = 1; j <= b.Length; j++) d[0, j] = d[0, j - 1] + Gone(b, j - 1);
        for (int i = 1; i <= a.Length; i++)
        {
            double least = 9;
            for (int j = 1; j <= b.Length; j++)
            {
                double v = Math.Min(Math.Min(d[i - 1, j] + Gone(a, i - 1), d[i, j - 1] + Gone(b, j - 1)), d[i - 1, j - 1] + Swap(a[i - 1], b[j - 1]));
                if (i > 1 && j > 1 && a[i - 1] == b[j - 2] && a[i - 2] == b[j - 1]) v = Math.Min(v, d[i - 2, j - 2] + 0.6);
                d[i, j] = v;
                least = Math.Min(least, v);
            }
            if (least > most) return 9;
        }
        return d[a.Length, b.Length] + (Swap(a[0], b[0]) >= 1 ? 0.6 : 0);
    }

    /// <summary>The same word in another form or with a mistake in it: "طور" in "بطوّره", "اطور", "نطورو".</summary>
    public static bool Means(string said, string word)
    {
        if (said == word) return true;
        if (word.Length < 3) return false;
        var forms = new HashSet<string> { said };
        foreach (var head in new[] { "وال", "بال", "عال", "هال", "لل", "ال", "عم", "ا", "ب", "ن", "ت", "ي", "م", "و", "ل" })
            if (said.StartsWith(head) && said.Length - head.Length >= 3) { forms.Add(said[head.Length..]); if (head == "ب" && said.Length > 4 && said[1] is 'ي' or 'ت' or 'ن') forms.Add(said[2..]); }
        foreach (var f in forms.ToList())
            foreach (var tail in new[] { "هن", "ها", "ني", "لي", "ات", "ين", "ه", "و", "ي", "ت", "ك" })
                if (f.EndsWith(tail) && f.Length - tail.Length >= 3) forms.Add(f[..^tail.Length]);
        double slack = word.Length >= 6 ? 0.95 : word.Length >= 5 ? 0.5 : word.Length == 4 ? 0.45 : 0;
        return forms.Any(f => f == word || slack > 0 && f.Length >= 4 && Apart(f, word, slack) <= slack);
    }

    /// <summary>Words for a kind of place or thing, not for a certain one: "the castle", "a cave".</summary>
    static readonly HashSet<string> Any = new("قلعه كهف برج نفق كنيسه مقبره سرداب زعيم بوس مدينه قريه طريق باب مكان منطقه مرحله خريطه castle cave tower church boss way road area".Split(' '));
    public static bool General(string plain) => BookWords.Of(plain) is { Count: > 0 } all && all.All(w => Any.Contains(w.Plain) || Asking.Contains(w.Plain) || Onward.IsMatch(w.Plain));

    /// <summary>How much may be wrong in a word: hardly anything in a short one.</summary>
    public static double Slack(string w) => w.Length <= 3 ? 0.5 : w.Length <= 5 ? 1 : 1.5;

    /// <summary>The words that say what somebody wants. Whole ones: they're also what the other rules look for.</summary>
    public static readonly HashSet<string> Asking = new((
        "وين فين كيف ليش شو كم عدد لازم اعمل اروح روح هلق هون نقاط نقطه ضعف ضعفه ضعفها اغلب اغلبه بغلبه بغلب اهزم اهزمه اقتل اقتله مكان مكانه موقع احصل جيب اجيب بلاقي الاقي بيعمل فايده استعمل "
        + "زعيم زعماء بوس بوسات هالبوس جريس جريسات سلاح اسلحه درع دروع سيف سيوف سحر تعويذه تعويذات تاجر تجار بذور دموع خريطه الخريطه مفتاح مهمه لغز احجار تطوير رونات ارواح توسعه قلعه كنيسه وصلت بعدين خلصت بلش ابدا علقت ضايع مقدسه ذهبيه "
        + "where weakness weak beat defeat boss bosses location find get weapon armor talisman grace merchant quest next map").Split(' ', StringSplitOptions.RemoveEmptyEntries));

    static readonly Regex Token = new(@"[\p{L}\p{M}\p{N}]+", RegexOptions.Compiled);

    /// <summary>
    /// The question with its mistakes put right: words nobody knows become the nearest word of asking or the nearest name in
    /// this game. <paramref name="known"/>: is it a word the saved pages use? Then it stays as it is.
    /// </summary>
    public static string Right(string question, ICollection<string> names, ISet<string> main, Func<string, bool> known)
    {
        var bones = new HashSet<string>(names.Select(BookWords.Bones).Where(b => b.Length >= 3));
        bool Fine(string p) => BookWords.IsSmall(p) || Asking.Contains(p) || names.Contains(p) || BookWords.Of(p) is var o && (o.Count == 0 || names.Contains(o[0].Plain) || Asking.Contains(o[0].Plain)) || BookWords.Bare(p) is { } r && (names.Contains(r) || Asking.Contains(r));
        return Token.Replace(question, m =>
        {
            string p = BookWords.Plain(m.Value);
            if (p.Length < 3 || p.Any(char.IsDigit) || Fine(p)) return m.Value;
            // "شونقاط", "وينمارغيت": the space is missing.
            foreach (var head in new[] { "شو", "وين", "كيف", "ليش", "ايش", "مين" })
                if (p.StartsWith(head) && p.Length - head.Length >= 3 && p[head.Length..] is var tail && (Fine(tail) || bones.Contains(BookWords.Bones(tail)))) return head + " " + tail;
            string stem = BookWords.Of(p) is { Count: > 0 } s ? s[0].Plain : p;
            string b = BookWords.Bones(stem);
            (string Word, double Off) best = ("", 9);
            void Try(string w, double extra)
            {
                double off = Apart(stem, w, 2) + extra;
                if (stem != p) off = Math.Min(off, Apart(p, w, 2) + extra);
                if (BookWords.Bare(stem) is { } bare) off = Math.Min(off, Apart(bare, w, 2) + extra + 0.2);
                if (off < best.Off) best = (w, off);
            }
            foreach (var w in Asking) if (w.Length >= 3) Try(w, 0);
            if (best.Off <= 0.5) return best.Word;
            // A boss's name with a letter that only sounds alike is that boss, whatever else it may resemble.
            var boss = main.Where(w => w.Length >= 5 && w[0] >= '\u0600' == stem[0] >= '\u0600').Select(w => (Word: w, Off: Apart(stem, w, 1))).OrderBy(x => x.Off).FirstOrDefault(("", 9));
            if (stem.Length >= 5 && boss.Off <= 0.6) return boss.Word;
            // Sounds exactly like a name in the game: the search finds it as it is.
            if (b.Length >= 3 && bones.Contains(b)) return m.Value;
            foreach (var w in names) if (w.Length >= 4) Try(w, main.Contains(w) ? 0 : 0.25);
            return best.Off <= Slack(stem) && !known(p) ? best.Word : m.Value;
        });
    }

    /// <summary>"What now", "where next", "I'm lost": wants the way on, not a page.</summary>
    public static readonly Regex Onward = new(@"شو (لازم )?(اعمل|بعمل|ساوي|اساوي|اسوي|سوي|نعمل)|(وين|لوين) (لازم )?(اروح|روح|بروح|نروح|اكمل|كمل|اتجه)|(شو|وين) (هلق|هلا|هسع|هسا|بعد|بعدها|بعدين|كمان)|من وين (ابدا|ابلش|بلش)|كيف (ابدا|ابلش|بلش|اكمل)|(الخطوه|المرحله|المنطقه) (الجايه|التاليه|اللي بعد)|ضايع|ضعت|تهت|تايه|علقت|عالق|امشي|كفي|what (now|next|should i do)|where (now|next|should i go)|\b(lost|stuck)\b", RegexOptions.IgnoreCase | RegexOptions.Compiled);
    /// <summary>"I beat him, what now."</summary>
    public static readonly Regex Done = new(@"(^|\s)(خلصت|خلصنا|قتلت|قتلتو|غلبت|غلبتو|هزمت|هزمتو|موتت|ذبحت|كملت|دعست)(\s|$)|\b(beat|killed|finished|done with)\b", RegexOptions.IgnoreCase | RegexOptions.Compiled);

    /// <summary>Nothing but "I'm lost", "what now": no name of anything in it.</summary>
    public static bool Lost(string plain) => Onward.IsMatch(plain) && BookWords.Of(Onward.Replace(plain, " ")).Count == 0;

    /// <summary>"I'm at the castle now."</summary>
    public static readonly Regex Arrived = new(@"(^|\s)(انا |هلق )*(وصلت|صرت|موجود|واصل|خلصت)(\s|$)|(^|\s)انا (هلق )?(ب|في|عند)|\bi'?m (at|in)\b", RegexOptions.IgnoreCase | RegexOptions.Compiled);
    /// <summary>"What is this thing in the picture."</summary>
    public static readonly Regex Thing = new(@"(شو|ايش) (هاد|هادا|هذا|هاي|هي|هالشي|هالغرض)|بشو بيفيد", RegexOptions.Compiled);
}
