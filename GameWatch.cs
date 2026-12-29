using System.Text;
using System.Text.Json.Nodes;
using System.Text.RegularExpressions;

namespace Vitrio;

/// <summary>What the companion made of one look at the game.</summary>
public sealed record Glance(string State, string Place, string Note, bool Retry, bool Stuck, string Say, BuddyMood? Face = null)
{
    public static Glance Read(string answer)
    {
        string Line(string name) => Regex.Match(answer, $@"^[\s*`\-]*{name}[*`]*\s*:[\s*`]*(.*?)[\s*`]*$", RegexOptions.Multiline | RegexOptions.IgnoreCase).Groups[1].Value.Trim();
        static string Cut(string s, int n) => s.Length > n ? s[..n].TrimEnd() + "…" : s;
        bool Yes(string name) => Line(name).StartsWith("yes", StringComparison.OrdinalIgnoreCase);
        string say = Line("SAY").Trim('"', '«', '»', ' '), place = Line("PLACE").Trim('"', '.', ' ');
        if (Regex.IsMatch(say, @"^(none|no|-|\.)?$", RegexOptions.IgnoreCase)) say = "";
        if (Regex.IsMatch(place, @"^(unknown|none|n/a|-)?$", RegexOptions.IgnoreCase)) place = "";
        string state = Regex.Match(Line("STATE").ToLowerInvariant(), "playing|fight|dead|win|menu|cutscene|loading|pvp").Value;
        return new Glance(state == "" ? "other" : state, Cut(place, 60), Cut(Line("NOTE"), 200), Yes("RETRY"), Yes("STUCK"), Cut(say, 220), Mood(Line("FACE")));
    }

    /// <summary>The face that goes with a line: laugh, cry, angry…</summary>
    public static BuddyMood? Mood(string name) => name.Trim().TrimEnd('.').ToLowerInvariant() switch
    {
        "laugh" => BuddyMood.Laugh, "cry" => BuddyMood.Cry, "angry" => BuddyMood.Angry, "scared" => BuddyMood.Fear, "fire" => BuddyMood.Fire,
        "happy" => BuddyMood.Happy, "silly" => BuddyMood.Silly, "bored" => BuddyMood.Bored, "talk" => BuddyMood.Talk, _ => null,
    };
}

/// <summary>
/// Decides what to do about what was seen: mostly nothing. Counts tries at the same place, notices when it goes
/// nowhere, and keeps the companion from talking too much. No clock of its own, so any evening can be played through in a test.
/// </summary>
public sealed class Watcher
{
    public string Place { get; private set; } = "";
    public int Tries { get; private set; }
    DateTime _since, _lastSay = DateTime.MinValue, _lastHelp = DateTime.MinValue;
    string _state = "";
    int _helpedAt;
    bool _helpedStuck, _new;
    /// <summary>Places left behind a moment ago: between two tries at a boss lies the way back to it, and that mustn't start the count again.</summary>
    readonly List<(string Place, int Tries, DateTime Since, int HelpedAt, bool HelpedStuck, DateTime Left)> _before = new();
    readonly List<string> _said = new();
    public IReadOnlyList<string> Said => _said;

    /// <summary>Help = look for a way out by itself; Say = just this sentence; both empty = keep watching.</summary>
    public sealed record Move(bool Help, string Say, bool Cheer);
    static readonly Move Nothing = new(false, "", false);

    static string Plain(string s) => Regex.Replace(s.ToLowerInvariant(), @"[^\p{L}\p{N}]", "");
    static bool Same(string a, string b) => Plain(a) is var x && Plain(b) is var y && x != "" && y != "" && (x.Contains(y) || y.Contains(x));

    public Move Take(Glance g, DateTime now, string talk)
    {
        string before = _state;
        _state = g.State;
        // Against other people it only watches: a hint there would be cheating.
        if (g.State == "pvp") { Tries = 0; return Nothing; }
        if (g.State is not ("menu" or "loading") && g.Place != "" && !Same(g.Place, Place)) GoTo(g.Place, now);
        if (g.State == "dead" && before != "dead" || g.Retry && before != "dead") Tries++;

        if (talk == "quiet") return Nothing;
        if (g.State == "win")
        {
            bool hard = Tries >= 2;
            Tries = 0;
            return before != "win" && g.Say != "" && (hard || Rested(now, talk == "chat" ? 0.5 : 3)) ? Speak(g.Say, now, true) : Nothing;
        }
        bool often = Tries >= 3 && Tries >= _helpedAt * 2 && Tries > _helpedAt, lost = g.Stuck && !_helpedStuck && _since != default && now - _since > TimeSpan.FromMinutes(10);
        if (Place != "" && (often || lost) && now - _lastHelp > TimeSpan.FromMinutes(8) && g.State is not ("menu" or "loading" or "cutscene"))
        {
            (_lastHelp, _lastSay, _helpedAt, _helpedStuck) = (now, now, Tries, true);
            return new Move(true, "", false);
        }
        if (g.Say == "" || g.State is "cutscene" or "loading" or "menu" || _said.Any(x => Plain(x) == Plain(g.Say))) return Nothing;
        // Somewhere new is when a word helps most.
        return Rested(now, _new && talk != "chat" ? 1.5 : talk == "chat" ? 0.75 : 4) ? Speak(g.Say, now, false) : Nothing;
    }

    void GoTo(string place, DateTime now)
    {
        if (Place != "") _before.Add((Place, Tries, _since, _helpedAt, _helpedStuck, now));
        _before.RemoveAll(b => now - b.Left > TimeSpan.FromMinutes(45));
        int i = _before.FindLastIndex(b => Same(b.Place, place));
        if (i < 0) { _new = true; (Place, Tries, _since, _helpedAt, _helpedStuck) = (place, 0, now, 0, false); return; }
        (Place, Tries, _since, _helpedAt, _helpedStuck, _) = _before[i];
        _before.RemoveAt(i);
    }

    bool Rested(DateTime now, double minutes) => now - _lastSay >= TimeSpan.FromMinutes(minutes);

    Move Speak(string say, DateTime now, bool cheer)
    {
        (_lastSay, _new) = (now, false);
        _said.Add(say);
        if (_said.Count > 12) _said.RemoveAt(0);
        return new Move(false, say, cheer);
    }
}

public static partial class GameAssistant
{
    /// <summary>One look at the game: a small picture and a short question to a quick model. Throws a readable reason when it can't.</summary>
    public static async Task<Glance> Look(Settings s, string game, byte[] picture, AiChat memory, Watcher watcher, CancellationToken ct)
    {
        string key = Key(s) ?? throw new InvalidOperationException(Tr("ما في مفتاح جيميناي. حطه من الإعدادات ← المساعد."));
        string talk = s.AiTalk switch
        {
            "quiet" => "Always NONE.",
            "chat" => "one short sentence, as a close friend with strong feelings would shout or say it from the sofa: thrilled when a hit lands, scared when their health is low, sad when they die, proud when they win, impatient when they dawdle. React to exactly what is in this picture (their health and stamina, this enemy, this place) and, whenever you can, say what to do about it. Your own words, natural and different every time, never a stock phrase. The player wants to hear from you every time, so NONE only when you see nothing at all of the game.",
            _ => "one short, concrete piece of advice when there is something worth knowing: they have just come to a new place (what to pick up or do there first, what to look out for), a fight is about to start or going badly (what works against this enemy and why), a danger they don't seem to see, something useful they walked past, a mistake they repeat; or a word when they beat something hard. Say what to do, not what they see. NONE if your last advice still covers it.",
        };
        string fun = s.AiTalk == "chat" && s.AiTease ? "Be really funny, a comedian with huge feelings: make fun of the enemy, burst out laughing, weep over a loss like in a bad play. When they die again at the same place, stand around or do something careless, blow up at them in mock anger, the way close friends tease each other, about what they just did in this picture. Always good-natured: no swear words, no oaths, no insults, nothing about religion, looks, family, sex or where somebody is from; and when it matters the useful advice is still inside the joke." : "";
        string system = $"""
            You are "V", a small companion who sits in the corner of the screen and watches the player play "{game}". The little robot in the picture is you; ignore it.
            You get one screenshot about every minute. Your notes so far, oldest first:
            {(memory.Notes is { Count: > 0 } n ? string.Join("\n", n.TakeLast(12).Select(x => $"{x.When:HH:mm} {x.Text}")) : "(none yet)")}
            {(watcher.Tries > 0 ? $"Tries counted at {watcher.Place}: {watcher.Tries}." : "")}
            {(watcher.Said.Count > 0 ? "You already said, so don't repeat it: " + string.Join(" / ", watcher.Said.TakeLast(6)) : "")}

            Answer in exactly these lines and nothing else:
            STATE: playing, fight, dead, win, menu, cutscene, loading, pvp (a match against real people) or other
            PLACE: the name of the boss, area or quest in English, the exact same name as in your notes if it is still the same; unknown if you can't tell, and always unknown in menus and on the map screen
            NOTE: at most 18 words in English: what they are doing, how far along (health bars, objective), what changed since the last note
            RETRY: yes if they died and are trying the same thing again since the last note (for example the boss has full health again), else no
            STUCK: yes if several notes in a row show no progress and they seem not to know what to do, else no
            SAY: {talk} {fun} Always NONE in menus, on the map screen, while loading and in cutscenes. {(s.AiSpoiler == "hint" ? "Only a small hint, never the solution." : "")} Never reveal story or anything ahead. Never guess: only what you're sure of. Language of SAY: {Speak}
            FACE: how you say it, one word: laugh, cry, angry, scared, fire, happy, silly, bored or talk
            """;
        try { return Glance.Read(await Quick(key, Body(system, new List<AiTurn> { new() { User = true, Text = "Now:", Image = picture } }, true), TimeSpan.FromSeconds(25), false, ct, "look")); }
        catch (GeminiError e) { throw new WatchPause(e.Status == 429 ? TimeSpan.FromMinutes(20) : TimeSpan.FromMinutes(3), e.Status == 429, Friendly(e)); }
    }

    /// <summary>What the player said, written down in their own words; "" when there was nothing to hear.</summary>
    public static async Task<string> Hear(Settings s, string game, byte[] wav, CancellationToken ct)
    {
        string key = Key(s) ?? throw new InvalidOperationException(Tr("ما في مفتاح جيميناي. حطه من الإعدادات ← المساعد."));
        string system = $"""
            Write down what the person says, word for word, in the language and dialect they speak. They are playing "{game}" and ask about it: names from the game are written in English, as in the game.
            Only their words: no quotation marks, no answer, no remarks. If nobody says anything, write only NONE.
            """;
        var body = Body(system, new List<AiTurn> { new() { User = true, Text = "Write it down:" } }, true);
        ((JsonArray)body["contents"]![0]!["parts"]!).Add(new JsonObject { ["inline_data"] = new JsonObject { ["mime_type"] = "audio/wav", ["data"] = Convert.ToBase64String(wav) } });
        try
        {
            string said = (await Quick(key, body, TimeSpan.FromSeconds(12), false, ct, "hear")).Trim().Trim('"', '«', '»');
            return Regex.IsMatch(said, @"^\W*NONE\W*$", RegexOptions.IgnoreCase) ? "" : said.Length > 600 ? said[..600] : said;
        }
        catch (GeminiError e) { throw new InvalidOperationException(Friendly(e)); }
        catch (System.Net.Http.HttpRequestException) { throw new InvalidOperationException(Tr("انقطع الاتصال مع Google. تأكد من النت وجرّب كمان مرة.")); }
    }

    /// <summary>The companion can't look for a while.</summary>
    public sealed class WatchPause(TimeSpan rest, bool quota, string why) : Exception(why)
    {
        public TimeSpan Rest => rest;
        public bool Quota => quota;
    }

    /// <summary>A tiny grey version of a picture, to notice cheaply that nothing changed.</summary>
    public static byte[] Sketch(byte[] picture)
    {
        using var full = System.Drawing.Image.FromStream(new System.IO.MemoryStream(picture));
        using var small = new System.Drawing.Bitmap(32, 18);
        using (var g = System.Drawing.Graphics.FromImage(small)) g.DrawImage(full, 0, 0, 32, 18);
        var grey = new byte[32 * 18];
        for (int i = 0; i < grey.Length; i++) { var c = small.GetPixel(i % 32, i / 32); grey[i] = (byte)((c.R * 3 + c.G * 6 + c.B) / 10); }
        return grey;
    }

    public static double Apart(byte[]? a, byte[] b) => a == null ? 255 : a.Zip(b, (x, y) => Math.Abs(x - y)).Average();
}
