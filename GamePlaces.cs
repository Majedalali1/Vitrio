using System.IO;
using System.Text;
using System.Text.Json;
using System.Text.RegularExpressions;

namespace Vitrio;

/// <summary>One thing somewhere in a game's world. Layer: s = the land, u = under it, d = the expansion. X and Y are the game map's own; -1 = not on it.</summary>
public sealed record GamePlace(string Kind, string Name, string Where, string From, char Layer, int X, int Y, bool Inside, string Region, string Near);

/// <summary>
/// Where everything in a game is: bosses, weapons, chests, resting places. A list saved with the game's book
/// ("places.jsonl", one line each), so questions like "where is…", "how many bosses…" have exact answers without the internet.
/// </summary>
public sealed class GamePlaces
{
    public sealed record Group(string Key, Func<string> Name, Regex Asked, Func<GamePlace, bool> Has, string Color) { public string Label => Name(); }

    static Group G(string key, Func<string> label, string asked, string color, params string[] kinds) =>
        new(key, label, new Regex(asked, RegexOptions.IgnoreCase), p => kinds.Contains(p.Kind) || kinds.Contains("=" + p.Name), color);

    /// <summary>What can be shown on the map and asked for by kind. The narrow ones first: "golden seeds" are also "things".</summary>
    public static readonly Group[] Groups =
    {
        G("seeds", () => Tr("بذور ذهبية"), @"بذر|بذور|golden seed", "#FFD54A", "=Golden Seed"),
        G("tears", () => Tr("دموع مقدسة"), @"دموع|دمعة|sacred tear", "#FFF3B0", "=Sacred Tear"),
        G("scadu", () => Tr("شظايا الشجرة الظل"), @"scadu(tree)?( fragment)?s?\b|شظايا الشجرة|revered", "#E8B8FF", "KeyScadutreeFragments", "KeyReveredSpiritAshes"),
        G("maps", () => Tr("قطع الخريطة"), @"قطع(ة)? (ال)?خريطة|قطع (ال)?خرائط|map fragment", "#C9F0A0", "WorldMaps"),
        G("bosses", () => Tr("زعماء"), @"زعماء|زعيم|بوس|bosses|\bboss\b", "#FF5A5A", "WorldBosses"),
        G("graces", () => Tr("جريس"), @"جريس|نقاط? (ال)?نعمة|\bgraces?\b", "#FFE9A0", "WorldGraces"),
        G("merchants", () => Tr("تجار"), @"تاجر|تجار|بياع|merchant", "#8FE3FF", "Merchant"),
        G("weapons", () => Tr("أسلحة"), @"أسلح|اسلح|سلاح|سيوف|سيف|\bweapons?\b", "#FF9A3D", "EquipArmaments"),
        G("armour", () => Tr("دروع"), @"دروع|درع|ملابس|\barmou?rs?\b", "#B0BEC5", "EquipArmour"),
        G("talismans", () => Tr("تعويذات (Talisman)"), @"تالسمان|تعويذ|تمائم|\btalismans?\b", "#7CE0B8", "EquipTalismans"),
        G("ashes", () => Tr("آش أوف وور"), @"آش أوف|اش اوف|\bash(es)? of war\b", "#D58CFF", "EquipAshesOfWar"),
        G("spirits", () => Tr("أرواح"), @"أرواح|ارواح|سبيريت|spirit ash", "#9CC4FF", "EquipSpirits"),
        G("magic", () => Tr("سحر وأدعية"), @"سحر|أدعية|ادعية|sorcer|incantation|spells?\b", "#6EA8FF", "MagicSorceries", "MagicIncantations", "MagicPrayerbooks", "MagicMemoryStones"),
        G("runes", () => Tr("جواهر ورونات كبيرة"), @"جواهر|جوهرة|great rune|crystal tear|whetblade|larval|رونات كبيرة", "#FFB3D9", "KeyGreatRunes", "KeyCrystalTears", "KeyWhetblades", "KeyLarvalTears", "KeyCelestialDew", "KeyImbuedSwordKeys", "KeyLostAshes", "KeyPotsNPerfumes", "KeyCookbooks", "LootStatBoosts", "LootDragonHearts"),
        G("stones", () => Tr("أحجار تطوير"), @"أحجار|احجار|حجر (ال)?تطوير|smithing stone", "#9FB4C0", "LootSmithingStonesRare", "LootSmithingStones", "LootSmithingStonesLow", "LootMaterialNodesSmithing", "LootGreatGloveworts", "LootGloveworts", "LootBellBearings", "LootMerchantBellBearings"),
        G("keys", () => Tr("مفاتيح ومهمات"), @"مفتاح|مفاتيح|stonesword|quest item", "#F4F4F4", "LootStoneswordKeys", "QuestProgression", "QuestDeathroot", "QuestSeedbedCurses"),
        G("rest", () => Tr("صناديق وأغراض تانية"), @"صناديق|صندوق|أغراض|اغراض|chests?\b|\bloot\b", "#A8A29A", "LootGoldenRunes", "LootGoldenRunesLow", "LootRuneArcs", "LootConsumables", "LootReusables", "LootThrowables", "LootGreases", "LootAmmo", "LootUtilities", "LootCraftingMaterials", "LootMPFingers", "LootPrattlingPates", "LootGestures"),
    };
    /// <summary>What the map shows until the player chooses otherwise.</summary>
    public static readonly string[] Usual = { "seeds", "tears", "scadu", "maps", "bosses", "graces", "weapons", "talismans", "ashes", "runes" };

    public List<GamePlace> All { get; }
    readonly string _dir;
    readonly Dictionary<string, List<GamePlace>> _byName;

    GamePlaces(List<GamePlace> all, string dir)
    {
        _dir = dir;
        All = all;
        _byName = all.GroupBy(p => p.Name).ToDictionary(g => g.Key, g => g.ToList());
    }

    public static string FileIn(string dir) => Path.Combine(dir, "places.jsonl");

    static (string File, DateTime At, WeakReference<GamePlaces> Places)? _kept;

    /// <summary>The list of a game, null when there's none. Read again only when nobody holds it any more (a few MB).</summary>
    public static GamePlaces? In(string dir)
    {
        string file = FileIn(dir);
        if (!File.Exists(file)) return null;
        var at = File.GetLastWriteTimeUtc(file);
        if (_kept is { } k && k.File == file && k.At == at && k.Places.TryGetTarget(out var have)) return have;
        try
        {
            var shared = new Dictionary<string, string>();
            string Once(JsonElement e) { string s = e.GetString() ?? ""; if (shared.TryGetValue(s, out var t)) return t; return shared[s] = s; }
            var all = new List<GamePlace>();
            foreach (var line in File.ReadLines(file))
            {
                if (line.Length < 5) continue;
                using var doc = JsonDocument.Parse(line);
                var r = doc.RootElement;
                all.Add(new GamePlace(Once(r[0]), Once(r[1]), Once(r[2]), Once(r[3]), (r[4].GetString() + "s")[0], r[5].GetInt32(), r[6].GetInt32(), r[7].GetInt32() != 0, Once(r[8]), Once(r[9])));
            }
            var places = new GamePlaces(all, dir);
            _kept = (file, at, new WeakReference<GamePlaces>(places));
            return places;
        }
        catch (Exception e) when (e is IOException or JsonException or InvalidOperationException or IndexOutOfRangeException or UnauthorizedAccessException) { App.Note(e); return null; }
    }

    static readonly Regex Where = new(@"وين|فين|(^|\s)(أين|اين)|مكان|موقع|دلني|دلّني|أشر|اشر|أقرب|اقرب|دنجن|دنجون|دانجن|بأي|باي |كيف (أ|ا|ب)?(جيب|حصل|خد|خذ|وصل|لاقي)|من وين|where|location|find|\bget\b|obtain|dungeon", RegexOptions.IgnoreCase);
    static readonly Regex HowMany = new(@"(^|\s)كم(\s|$)|عدد|how many|count", RegexOptions.IgnoreCase);
    /// <summary>"Where do I go next": about the way, not about a thing.</summary>
    static readonly Regex Onward = new(@"لازم (أ|ا)?روح|(أ|ا)روح هل?ق|شو (أ|ا)?عمل|بعد ما|بعدها|بعدين|التالي|\bnext\b|\bafter\b", RegexOptions.IgnoreCase);
    static readonly Regex Inside = new(@"في|بـ|جوا|موجود|\b(in|inside)\b", RegexOptions.IgnoreCase);
    static readonly Regex Which = new(@"شو في|ايش في|إيش في|شو هن|مين هن|كل |اسماء|أسماء|قائمة|\blist\b|\ball\b|what", RegexOptions.IgnoreCase);

    /// <summary>What Arabs call a region when it isn't its English name.</summary>
    static readonly (Regex Said, string Region)[] Called =
    {
        (new(@"قمم|جبال? العمالقة|العمالقة"), "Mountaintops of the Giants"), (new(@"العاصمة|ليندل|لينديل"), "Leyndell, Royal Capital"), (new(@"البحيرات|ليورنيا|لورنيا"), "Liurnia of the Lakes"),
        (new(@"الأكاديمية|الاكاديمية|رايا"), "Raya Lucaria Academy"), (new(@"هاليغ|هاليج|هيليج"), "Miquella's Haligtree"), (new(@"فارم|فاروم|أزولا|ازولا"), "Crumbling Farum Azula"),
        (new(@"قصر البركان|البركان"), "Volcano Manor"), (new(@"شبه الجزيرة|ويبنغ|ويبينج|الباكية"), "Weeping Peninsula"), (new(@"ستورمفيل|ستورم فيل"), "Stormveil Castle"), (new(@"الثلج|الثلجي"), "Consecrated Snowfield"),
        (new(@"ألتوس|التوس"), "Altus Plateau"), (new(@"كايليد|كيليد|كاليد|كيلد"), "Caelid"), (new(@"ليمغ|ليمج|ليمق"), "Limgrave"), (new(@"موغوين|موجوين"), "Mohgwyn Palace"),
    };

    static List<BookWords.Word> WordsOf(string question)
    {
        // "بكايليد", "لمارغيت": the short words Arabic glues to the front of a name.
        var words = BookWords.Of(question);
        foreach (var w in words.ToList())
            if (w.Plain.Length > 4 && w.Plain[0] is 'ب' or 'ل' or 'و' or 'ف' && w.Plain[1] >= '\u0600') words.Add(new BookWords.Word(w.Plain[1..], BookWords.Bones(w.Plain[1..])));
        return words;
    }

    public sealed record Found(List<GamePlace> Places, Group? Kind, string? Area, string? Name);

    /// <summary>What a question is after: a thing by its name, or all of a kind, maybe in one region. Null when it isn't about places.</summary>
    public Found? Find(string question, Func<string, IEnumerable<string>>? otherNames = null, Func<string, (string Said, List<string> Names)?>? whole = null)
    {
        bool where = Where.IsMatch(question), many = HowMany.IsMatch(question), which = Which.IsMatch(question);
        if (!where && !many && !which || Onward.IsMatch(question)) return null;
        string? area = Called.FirstOrDefault(c => c.Said.IsMatch(question)).Region;
        var kind = Groups.FirstOrDefault(g => g.Asked.IsMatch(question));
        // What's left when the words of asking are gone is the name.
        string rest = HowMany.Replace(Where.Replace(question, " "), " ");
        if (kind != null) rest = kind.Asked.Replace(rest, " ");
        var words = WordsOf(rest);

        // A thing by its name.
        (string Name, double Fit) best = ("", 0);
        if (words.Count > 0)
            foreach (var n in _byName.Keys)
            {
                double fit = Math.Max(BookWords.Name(words.Take(8).ToList(), n), question.Contains(n, StringComparison.OrdinalIgnoreCase) && n.Length > 4 ? 1 : 0);
                if (fit > best.Fit || fit == best.Fit && fit > 0 && n.Length < best.Name.Length) best = (n, fit);
            }
        if (area == null && words.Count > 0)
        {
            // A place by its name: "what's in Stormveil Castle".
            var spot = All.Select(p => p.Where).Concat(All.Select(p => p.Region)).Where(w => w != "").Distinct().Select(w => (Name: w, Fit: BookWords.Name(words, w))).MaxBy(w => w.Fit);
            if (spot.Fit >= 0.45 && (kind != null || which && spot.Fit >= best.Fit)) area = spot.Name;
        }
        // Said by its whole name, that's what is meant, also when the name has a word like "sword" or "key" in it.
        if (whole?.Invoke(question) is { } it && (kind == null || WordsOf(kind.Asked.Replace(it.Said, " ")).Count > 0))
        {
            if (it.Names.Where(_byName.ContainsKey).OrderByDescending(n => _byName[n].Any(p => p.Kind == "WorldBosses")).FirstOrDefault() is { } known)
            {
                // "Golden Seeds in Limgrave": only those there.
                var there = area == null || Called.Any(c => c.Said.IsMatch(it.Said)) ? new() : Of(known).Where(p => p.Region == area || p.Where == area).ToList();
                return new Found(there.Count > 0 ? there : Of(known), null, null, known);
            }
            // It has a page but no spot of its own: the page answers.
            if (best.Fit < 1 && (area == null || kind == null && !(which && Inside.IsMatch(question)))) return null;
        }
        if (best.Fit < 0.7 && otherNames != null && kind == null)
            foreach (var n in otherNames(question))
                if (_byName.ContainsKey(n)) { best = (n, 1); break; }
        // Written in the game's own words, every one of them has to be in the name: "Blasphemous Blade" isn't "Blade of Mercy".
        if (best.Fit is > 0 and < 1 && words.Where(w => w.Plain.Length > 3 && w.Plain[0] < '\u0600').Any(w => !BookWords.Plain(best.Name).Contains(w.Plain))) best = ("", 0);
        bool named = best.Fit >= 0.7 || best.Fit >= 0.62 && kind == null && area == null;
        if (named && (area == null || best.Fit > 0.9)) return new Found(Of(best.Name), null, null, best.Name);
        if (kind == null && !(which && area != null && Inside.IsMatch(question))) return null;
        bool In(GamePlace p) => area == null || p.Region == area || p.Where == area;
        var hits = All.Where(p => (kind?.Has(p) ?? Usual.Any(u => Groups.First(g => g.Key == u).Has(p))) && In(p)).ToList();
        return hits.Count == 0 ? null : new Found(hits, kind, area, null);
    }

    /// <summary>Where a thing is. The grace that appears after a boss carries the boss's name: it isn't a second place.</summary>
    List<GamePlace> Of(string name)
    {
        var all = _byName[name];
        return all.Any(p => p.Kind == "WorldBosses") ? all.Where(p => p.Kind != "WorldGraces").ToList() : all;
    }

    static string Ltr(string s) => "\u2068" + s + "\u2069";

    static string At(GamePlace p, bool full)
    {
        var parts = new List<string>();
        if (p.Inside) parts.Add(Tf($"جوا {Ltr("**" + p.Where + "**")}"));
        else if (p.Where != "" && p.Where != p.Region) parts.Add(Tf($"بـ {Ltr("**" + p.Where + "**")}"));
        if (p.Region != "" && p.Region != p.Name) parts.Add(parts.Count > 0 ? Ltr(p.Region) : Tf($"بمنطقة {Ltr("**" + p.Region + "**")}"));
        if (p.Layer == 'u') parts.Add(Tr("تحت الأرض"));
        if (p.Layer == 'd') parts.Add(Tr("بالتوسعة"));
        string s = string.Join(Tr("، "), parts);
        if (p.From != "" && p.From != p.Name) s += Tf($"، من {Ltr(p.From)}");
        if (full && p.Near != "" && p.Near != p.Name) s += Tf($"، أقرب جريس: {Ltr(p.Near)}");
        return s;
    }

    /// <summary>The answer in words.</summary>
    public string Say(Found f)
    {
        var sb = new StringBuilder();
        if (f.Name != null)
        {
            sb.Append("**").Append(f.Name).Append("**\n\n");
            var on = f.Places;
            if (on.Count == 1) sb.Append("- ").Append(At(on[0], true)).Append('\n');
            else
            {
                sb.Append(on.Count == 2 ? Tr("موجود بمكانين:") : on.Count <= 10 ? Tf($"موجود بـ {on.Count} أماكن:") : Tf($"موجود بـ {on.Count} مكان:")).Append('\n');
                foreach (var p in on.OrderBy(p => p.Inside).Take(7)) sb.Append("- ").Append(At(p, on.Count <= 4 || !p.Inside && (p.Where == "" || p.Where == p.Region))).Append('\n');
                if (on.Count > 7) sb.Append(Tf($"- و{on.Count - 7} غيرهن")).Append('\n');
            }
        }
        else
        {
            string what = f.Kind?.Label ?? Tr("أهم الأغراض");
            sb.Append("**").Append(what);
            if (f.Area != null) sb.Append(": ").Append(Ltr(f.Area));
            sb.Append("**\n\n");
            bool boss = f.Kind?.Key == "bosses";
            int kinds = f.Places.Select(p => p.Name).Distinct().Count();
            sb.Append(boss ? Tf($"{f.Places.Count} معركة زعيم، {kinds} زعيم مختلف (في زعماء بيتكرروا بأكتر من مكان).") : Tf($"{f.Places.Count} بالمجموع.")).Append("\n\n");
            if (f.Area == null && f.Places.Count > 25)
                foreach (var g in f.Places.GroupBy(p => p.Region == "" ? p.Where : p.Region).Where(g => g.Key != "").OrderByDescending(g => g.Count()).Take(40)) sb.Append("- ").Append(Ltr(g.Key)).Append(": ").Append(g.Count()).Append('\n');
            else
            {
                // In one region the place in it says enough; all over the world the region belongs to it.
                foreach (var g in f.Places.GroupBy(p => (p.Name, Where: f.Area != null ? p.Where : p.Where == "" || p.Where == p.Region ? p.Region : p.Where + ", " + p.Region)).OrderBy(g => f.Area == null ? g.Key.Where : "").Take(40))
                    sb.Append("- **").Append(g.Key.Name).Append("**").Append(g.Count() > 1 ? $" ×{g.Count()}" : "").Append(g.Key.Where != "" && g.Key.Where != f.Area ? Tr("، ") + Ltr(g.Key.Where) : g.First().Near is { Length: > 0 } n && f.Area != null ? Tf($"، قرب {Ltr(n)}") : "").Append('\n');
                if (f.Places.GroupBy(p => (p.Name, p.Where)).Count() > 40) sb.Append("- …\n");
            }
        }
        if (f.Places.Any(p => p.X >= 0)) sb.Append('\n').Append(BookPack.MapLine(_dir));
        return sb.ToString().Trim();
    }

    /// <summary>The same for the model that answers online: exact places instead of what it remembers.</summary>
    public string Facts(Found f) => "### Exact locations from the game's own data\n" + string.Join('\n', f.Places.Take(30).Select(p => $"{p.Name}: {(p.Inside ? "inside " : "")}{p.Where} ({p.Region}){(p.From != "" ? ", dropped by " + p.From : "")}, nearest grace: {p.Near}")) + (f.Places.Count > 30 ? $"\n… {f.Places.Count} in total" : "") + "\n";
}
