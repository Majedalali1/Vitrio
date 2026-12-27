using System.Globalization;
using System.Net;
using System.Net.Http;
using System.Text;
using System.Text.Json;
using System.Text.Json.Nodes;
using System.Text.RegularExpressions;

namespace Vitrio;

/// <summary>A walkthrough the player chose for a game: a YouTube playlist, or a single video.</summary>
public sealed class AiGuide
{
    public string Link { get; set; } = "";
    public string Title { get; set; } = "";
    public List<AiVideo> Videos { get; set; } = new();
    /// <summary>Which video the last answer came from (from 1): the next question is usually near it.</summary>
    public int Last { get; set; }
}

public sealed class AiVideo
{
    public string Id { get; set; } = "";
    public string Title { get; set; } = "";
    public int Seconds { get; set; }
    /// <summary>A long video is taken in parts: which one this is (from 1), and where it starts. 0 = the whole video.</summary>
    public int Part { get; set; }
    public int From { get; set; }
    /// <summary>The chapters its maker wrote, once looked up; "" when there are none.</summary>
    public string? Chapters { get; set; }
    /// <summary>What part of the game it shows, noted the first time it's watched.</summary>
    public string? Covers { get; set; }

    /// <summary>The chapters that fall into this part.</summary>
    public string ChaptersHere() => Part == 0 || string.IsNullOrEmpty(Chapters) ? Chapters ?? "" :
        string.Join("\n", Chapters.Split('\n').Where(l => YouTube.Seconds(l.Split(' ')[0]) is var t && t > From - 600 && t < From + Seconds));
}

/// <summary>The moment in the walkthrough an answer came from.</summary>
public sealed record AiClip(string Id, string Title, int At)
{
    public string Link => $"https://www.youtube.com/watch?v={Id}&t={At}s";
    public string Time => YouTube.Clock(At);
}

/// <summary>Reads a playlist's videos from YouTube's own public pages: no key and no account.</summary>
public static class YouTube
{
    static readonly HttpClient Http = Client();
    static HttpClient Client()
    {
        var c = new HttpClient(new SocketsHttpHandler { AutomaticDecompression = DecompressionMethods.All, UseCookies = false }) { Timeout = TimeSpan.FromSeconds(40) };
        c.DefaultRequestHeaders.UserAgent.ParseAdd("Mozilla/5.0 (Windows NT 10.0; Win64; x64)");
        c.DefaultRequestHeaders.AcceptLanguage.ParseAdd("en");
        c.DefaultRequestHeaders.Add("Cookie", "SOCS=CAI"); // cookies declined: without it, Europe gets the question instead of the page
        return c;
    }

    public static string Clock(int s) => s >= 3600 ? $"{s / 3600}:{s / 60 % 60:00}:{s % 60:00}" : $"{s / 60}:{s % 60:00}";

    /// <summary>"1:02:03" or "2:03" in seconds; -1 when it isn't a time.</summary>
    public static int Seconds(string? t) =>
        t != null && Regex.IsMatch(t = t.Trim(), @"^\d{1,3}(:\d{2}){1,2}$") ? t.Split(':').Aggregate(0, (a, x) => a * 60 + int.Parse(x, CultureInfo.InvariantCulture)) : -1;

    /// <summary>The playlist and/or the video a link points to. Only YouTube's own addresses count.</summary>
    public static (string? List, string? Video) Parse(string link)
    {
        link = link.Trim();
        if (!link.Contains("://")) link = "https://" + link;
        if (!Uri.TryCreate(link, UriKind.Absolute, out var u) || u.Scheme is not ("https" or "http")) return default;
        string host = u.Host.ToLowerInvariant();
        bool small = host == "youtu.be";
        if (!small && host != "youtube.com" && !host.EndsWith(".youtube.com")) return default;
        var q = System.Web.HttpUtility.ParseQueryString(u.Query);
        string? list = q["list"], video = q["v"];
        var path = u.AbsolutePath.Split('/', StringSplitOptions.RemoveEmptyEntries);
        if (small) video = path.FirstOrDefault();
        else if (path.Length > 1 && path[0] is "live" or "shorts" or "embed") video = path[1];
        if (list == null || !Regex.IsMatch(list, @"^[\w-]{10,60}$") || Regex.IsMatch(list, "^(RD|WL|LL)")) list = null; // mixes and private lists
        if (video == null || !Regex.IsMatch(video, @"^[\w-]{11}$")) video = null;
        return (list, video);
    }

    /// <summary>The walkthrough behind a link, or an error that can be shown.</summary>
    public static async Task<AiGuide> Load(string link, CancellationToken ct)
    {
        var (list, video) = Parse(link);
        if (list == null && video == null) throw new InvalidOperationException(Tr("هاد مو رابط يوتيوب لفيديو أو بلاي ليست."));
        try
        {
            if (list != null)
            {
                var guide = await Playlist(list, ct);
                if (guide.Videos.Count > 0) return Parts(guide);
                if (video == null) throw new InvalidOperationException(Tr("ما لقيت فيديوهات بهالبلاي ليست. تأكد إنها عامة (مو خاصة)."));
            }
            return Parts(await Single(video!, ct));
        }
        catch (HttpRequestException) { throw new InvalidOperationException(Tr("ما قدرت افتح يوتيوب. تأكد من النت وجرّب كمان مرة.")); }
        catch (OperationCanceledException) when (!ct.IsCancellationRequested) { throw new InvalidOperationException(Tr("ما قدرت افتح يوتيوب. تأكد من النت وجرّب كمان مرة.")); }
    }

    /// <summary>Videos longer than this are taken in parts of about 40 minutes: a part is watched in seconds, and more wouldn't fit into one free question.</summary>
    const int Longest = 60 * 60;

    static AiGuide Parts(AiGuide guide)
    {
        guide.Videos = guide.Videos.SelectMany(v =>
        {
            if (v.Seconds <= Longest) return new[] { v };
            int n = (int)Math.Ceiling(v.Seconds / 2400.0), each = (v.Seconds + n - 1) / n;
            return Enumerable.Range(0, n).Select(i => new AiVideo { Id = v.Id, Title = v.Title, Chapters = v.Chapters, Part = i + 1, From = i * each, Seconds = Math.Min(each, v.Seconds - i * each) });
        }).ToList();
        return guide;
    }

    static async Task<AiGuide> Playlist(string id, CancellationToken ct)
    {
        string html = await Http.GetStringAsync("https://www.youtube.com/playlist?list=" + id, ct);
        var data = Data(html, "ytInitialData");
        var guide = new AiGuide { Link = "https://www.youtube.com/playlist?list=" + id, Title = Title(html) };
        string version = Regex.Match(html, "\"INNERTUBE_CLIENT_VERSION\":\"([\\d.]+)\"").Groups[1].Value;
        var tokens = new HashSet<string>();
        for (int page = 0; data != null && page < 10; page++)
        {
            int before = guide.Videos.Count;
            string? next = null;
            Collect(data, guide.Videos, ref next);
            // YouTube shows a hundred at a time.
            if (next == null || version == "" || guide.Videos.Count == before || !tokens.Add(next)) break;
            var body = new JsonObject { ["context"] = new JsonObject { ["client"] = new JsonObject { ["clientName"] = "WEB", ["clientVersion"] = version, ["hl"] = "en" } }, ["continuation"] = next };
            using var res = await Http.PostAsync("https://www.youtube.com/youtubei/v1/browse?prettyPrint=false", new StringContent(body.ToJsonString(), Encoding.UTF8, "application/json"), ct);
            if (!res.IsSuccessStatusCode) break; // the first ones are still worth having
            data = JsonNode.Parse(await res.Content.ReadAsStringAsync(ct));
        }
        return guide;
    }

    static async Task<AiGuide> Single(string id, CancellationToken ct)
    {
        string html = await Http.GetStringAsync("https://www.youtube.com/watch?v=" + id, ct);
        var about = Data(html, "ytInitialPlayerResponse")?["videoDetails"];
        string title = about?["title"]?.ToString() ?? Title(html);
        if (title == "") throw new InvalidOperationException(Tr("ما لقيت هالفيديو. تأكد إنه عام (مو خاص)."));
        int.TryParse(about?["lengthSeconds"]?.ToString(), out int seconds);
        return new AiGuide
        {
            Link = "https://www.youtube.com/watch?v=" + id, Title = title,
            Videos = { new AiVideo { Id = id, Title = title, Seconds = seconds, Chapters = Chapters(about?["shortDescription"]?.ToString()) } },
        };
    }

    /// <summary>Videos for a search, best first.</summary>
    public static async Task<List<AiVideo>> Search(string query, CancellationToken ct)
    {
        string html = await Http.GetStringAsync("https://www.youtube.com/results?sp=EgIQAQ%253D%253D&search_query=" + Uri.EscapeDataString(query), ct); // sp: videos only
        var found = new List<AiVideo>();
        string? next = null;
        if (Data(html, "ytInitialData") is { } data) Collect(data, found, ref next);
        return found;
    }

    /// <summary>Looks up a video's chapters the first time they're needed. Never a reason to fail.</summary>
    public static async Task NeedChapters(AiVideo v, CancellationToken ct)
    {
        if (v.Chapters != null) return;
        try
        {
            string html = await Http.GetStringAsync("https://www.youtube.com/watch?v=" + v.Id, ct);
            if (Data(html, "ytInitialPlayerResponse")?["videoDetails"] is not { } about) return;
            v.Chapters = Chapters(about["shortDescription"]?.ToString());
            if (v.Seconds == 0 && int.TryParse(about["lengthSeconds"]?.ToString(), out int s)) v.Seconds = s;
        }
        catch (Exception) when (!ct.IsCancellationRequested) { }
    }

    /// <summary>The lines of a description that start (or end) with a time; at least three, or it isn't a list of chapters.</summary>
    public static string Chapters(string? description)
    {
        var found = new List<string>();
        foreach (var line in (description ?? "").Split('\n'))
        {
            var m = Regex.Match(line, @"^\W*((?:\d{1,2}:)?\d{1,2}:\d{2})\b[\s)\]\-–—:|]*(\S.{0,79})");
            if (!m.Success)
            {
                var end = Regex.Match(line, @"^(\S.{1,79}?)[\s(\[\-–—:|]*\b((?:\d{1,2}:)?\d{1,2}:\d{2})\W*$");
                if (end.Success) found.Add(end.Groups[2].Value + " " + end.Groups[1].Value.Trim());
                continue;
            }
            found.Add(m.Groups[1].Value + " " + m.Groups[2].Value.Trim());
        }
        return found.Count < 3 ? "" : string.Join("\n", found.Take(120));
    }

    static string Title(string html)
    {
        string t = WebUtility.HtmlDecode(Regex.Match(html, "<meta property=\"og:title\" content=\"([^\"]*)\"").Groups[1].Value);
        if (t == "") t = Regex.Replace(WebUtility.HtmlDecode(Regex.Match(html, "<title>([^<]*)</title>").Groups[1].Value), @"\s*-\s*YouTube$", "");
        return t.Trim();
    }

    /// <summary>The page's own data: the object after "name = ", found by letting the reader stop where it ends.</summary>
    static JsonNode? Data(string html, string name)
    {
        var m = Regex.Match(html, name + @"\s*=\s*\{");
        if (!m.Success) return null;
        var bytes = Encoding.UTF8.GetBytes(html[(m.Index + m.Length - 1)..]);
        try
        {
            var reader = new Utf8JsonReader(bytes, new JsonReaderOptions { AllowMultipleValues = true });
            return JsonNode.Parse(ref reader);
        }
        catch (JsonException) { return null; }
    }

    /// <summary>Every video in the page's data, in order (YouTube has two shapes for them), and what asks for the next hundred.</summary>
    static void Collect(JsonNode? n, List<AiVideo> into, ref string? next)
    {
        if (n is JsonArray a) { foreach (var x in a) Collect(x, into, ref next); return; }
        if (n is not JsonObject o) return;
        foreach (var (name, value) in o)
        {
            if (value is not JsonObject v) { Collect(value, into, ref next); continue; }
            switch (name)
            {
                case "playlistVideoRenderer":
                    int.TryParse(v["lengthSeconds"]?.ToString(), out int secs);
                    Add(v["videoId"]?.ToString(), string.Concat((v["title"]?["runs"] as JsonArray)?.Select(r => r?["text"]?.ToString()) ?? new[] { v["title"]?["simpleText"]?.ToString() }), secs);
                    break;
                case "videoRenderer":
                    Add(v["videoId"]?.ToString(), string.Concat((v["title"]?["runs"] as JsonArray)?.Select(r => r?["text"]?.ToString()) ?? Array.Empty<string?>()), Seconds(v["lengthText"]?["simpleText"]?.ToString()));
                    break;
                case "lockupViewModel" when v["contentType"]?.ToString() is null or "LOCKUP_CONTENT_TYPE_VIDEO":
                    int length = 0;
                    Length(v["contentImage"], ref length);
                    Add(v["contentId"]?.ToString(), v["metadata"]?["lockupMetadataViewModel"]?["title"]?["content"]?.ToString(), length);
                    break;
                case "continuationItemRenderer" or "continuationItemViewModel":
                    Token(v, ref next);
                    break;
                default: Collect(v, into, ref next); break;
            }
        }
        void Add(string? id, string? title, int seconds)
        {
            // No length: private, deleted or not out yet.
            if (id is { Length: 11 } && !string.IsNullOrWhiteSpace(title) && seconds > 0 && into.All(x => x.Id != id)) into.Add(new AiVideo { Id = id, Title = title.Trim(), Seconds = seconds });
        }
    }

    static void Length(JsonNode? n, ref int seconds)
    {
        if (n is JsonArray a) foreach (var x in a) Length(x, ref seconds);
        if (n is not JsonObject o) return;
        foreach (var (name, value) in o)
            if (name == "text" && value?.GetValueKind() == JsonValueKind.String) { if (Seconds(value.ToString()) is > 0 and var s) seconds = s; }
            else Length(value, ref seconds);
    }

    static void Token(JsonNode? n, ref string? token)
    {
        if (n is JsonArray a) foreach (var x in a) Token(x, ref token);
        if (n is not JsonObject o) return;
        foreach (var (name, value) in o)
            if (name == "continuationCommand" && value?["token"]?.ToString() is { Length: > 0 } t) token ??= t; // the first one is the list's, the next the page's
            else Token(value, ref token);
    }
}

public static partial class GameAssistant
{
    // ---------- the walkthrough: finds the right video of the playlist and the right moment in it ----------

    const int MaxWatched = 3;

    /// <summary>The quick models, for the work behind an answer: choosing, watching, keeping an eye on the game.</summary>
    static readonly string[] QuickModels = { "gemini-3.5-flash-lite", "gemini-3.1-flash-lite", "gemini-3.6-flash", "gemini-3.8-flash" };
    static readonly System.Collections.Concurrent.ConcurrentDictionary<string, DateTime> _quickResting = new();

    /// <summary>One answer in one piece from the first quick model that gives it.</summary>
    static async Task<string> Quick(string key, JsonObject body, TimeSpan each, bool all, CancellationToken ct, string work = "text")
    {
        GeminiError? last = null;
        // A model can be out of its quota for videos and still answer text.
        string Id(string m) => work + m;
        foreach (var model in (all ? QuickModels : QuickModels.Take(2)).OrderBy(m => _quickResting.TryGetValue(Id(m), out var until) && until > DateTime.UtcNow ? 1 : 0))
        {
            using var limit = CancellationTokenSource.CreateLinkedTokenSource(ct);
            limit.CancelAfter(each);
            var clock = System.Diagnostics.Stopwatch.StartNew();
            try
            {
                string text = Said(await Post(key, $"models/{model}:generateContent", (JsonObject)body.DeepClone(), limit.Token));
                Trace?.Invoke($"  {work} by {model} in {clock.Elapsed.TotalSeconds:0.0} s");
                if (text != "") return text;
                last = new GeminiError(500, "empty answer");
            }
            catch (OperationCanceledException) when (!ct.IsCancellationRequested) { last = new GeminiError(TimedOut, "no answer in time"); }
            catch (GeminiError e)
            {
                if (e.Status == 401 || e.Status == 400 && e.Message.Contains("API key", StringComparison.OrdinalIgnoreCase)) throw;
                last = last is { Status: 429 } ? last : e;
            }
            Trace?.Invoke($"  {work}: {model} failed after {clock.Elapsed.TotalSeconds:0.0} s: {last.Status} {Short(last.Message)}");
            _quickResting[Id(model)] = DateTime.UtcNow.AddMinutes(last.Status == 429 ? 15 : 3);
        }
        throw last ?? new GeminiError(500, "no model");
    }

    /// <summary>
    /// What the player's walkthrough does at this very place. Null when the question isn't one for it, or when it isn't
    /// in there (the run's note then says so).
    /// </summary>
    static async Task<string?> AskGuide(string key, string game, AiGuide guide, List<AiTurn> chat, AiRun run, Action<string> onStatus, CancellationToken ct)
    {
        var missed = new List<string>();
        var seen = new HashSet<int>();
        try
        {
            for (int round = 0; round < MaxWatched; round++)
            {
                int n = guide.Videos.Count == 1 && round > 0 ? 0 : await PickVideo(key, game, guide, chat, missed, run.Memory, onStatus, ct);
                if (n == 0 && round == 0) return null; // not a question for the walkthrough
                if (n == 0 || !seen.Add(n)) break;
                var video = guide.Videos[n - 1];
                await YouTube.NeedChapters(video, ct);
                var (text, at, miss, covers) = SplitGuide(await Watch(key, game, video, $"It is number {n} of {guide.Videos.Count} in a walkthrough the player follows.", chat, onStatus, ct));
                if (covers != "") video.Covers = covers;
                Trace?.Invoke($"  video {n} «{video.Title}» miss={miss ?? "-"} at={at} covers={covers}");
                if (miss == null && text != "")
                {
                    guide.Last = n;
                    run.Clip = Clip(video, at);
                    return $"[من ختمة اللاعب على يوتيوب، «{video.Title}» عند {run.Clip.Time}. هذا ما يفعله صاحبها في هذا المكان، فاعتمد عليه أولاً:]\n{text}";
                }
                missed.Add($"- Number {n}: watched, it is not in there." + miss switch { "earlier" => " It comes before that one.", "later" => " It comes after that one.", _ => "" });
            }
            run.Note(Tr("ما لقيت هالمكان بالختمة، فدوّرت برّاها."));
        }
        catch (GeminiError e) { run.Note(Tr("ما زبط يحضر الختمة هلق، فدوّرت برّاها. السبب: ") + GuideTrouble(e)); }
        catch (HttpRequestException) { run.Note(Tr("ما زبط يحضر الختمة هلق، فدوّرت برّاها. السبب: ") + Tr("انقطع الاتصال مع Google. تأكد من النت وجرّب كمان مرة.")); }
        return null;
    }

    static AiClip Clip(AiVideo v, int at) => new(v.Id, v.Title, at >= v.From && (v.Seconds == 0 || at < v.From + v.Seconds) ? at : v.From);

    static string GuideTrouble(GeminiError e) => e.Status switch
    {
        400 or 403 => Tr("جيميناي ما قدر يفتح الفيديو (لازم يكون عام وبلا قيد عمر)."),
        429 => Tr("خلص الحد المجاني للفيديوهات لهلق. جرّب كمان شوي أو بكرا."),
        _ => Friendly(e),
    };

    /// <summary>
    /// Which video most likely shows this part, from the titles and what's known about them; 0 = none. A very long
    /// list is asked in two steps: which video, then which part of it.
    /// </summary>
    static async Task<int> PickVideo(string key, string game, AiGuide guide, List<AiTurn> chat, List<string> missed, AiChat? memory, Action<string> onStatus, CancellationToken ct)
    {
        onStatus(Tr("🎬 عم دوّر بالختمة عالفيديو المناسب…"));
        var all = Enumerable.Range(1, guide.Videos.Count).ToList();
        if (all.Count <= 200) return await PickFrom(all, false);
        int first = await PickFrom(all.Where(n => guide.Videos[n - 1].Part <= 1).Take(1200).ToList(), true);
        if (first == 0 || guide.Videos[first - 1].Part == 0) return first;
        string id = guide.Videos[first - 1].Id;
        await YouTube.NeedChapters(guide.Videos[first - 1], ct);
        foreach (var part in guide.Videos.Where(v => v.Id == id)) part.Chapters = guide.Videos[first - 1].Chapters;
        return await PickFrom(all.Where(n => guide.Videos[n - 1].Id == id).ToList(), false) is > 0 and var n ? n : first;

        async Task<int> PickFrom(List<int> numbers, bool whole)
        {
            var list = new StringBuilder();
            foreach (int n in numbers)
            {
                var v = guide.Videos[n - 1];
                list.Append(n).Append(". ").Append(v.Title);
                if (!whole) list.Append(v.Part == 0 ? $" [{YouTube.Clock(v.Seconds)}]" : $" [{YouTube.Clock(v.From)}-{YouTube.Clock(v.From + v.Seconds)}]");
                if (v.Covers is { Length: > 0 }) list.Append(" - ").Append(v.Covers);
                else if (!whole && v.ChaptersHere() is { Length: > 0 } ch) list.Append(" - ").Append(string.Join(" / ", ch.Split('\n').Take(numbers.Count > 60 ? 12 : 40)));
                list.AppendLine();
            }
            string system = $"""
                A player is playing "{game}" and follows a walkthrough on YouTube, "{guide.Title}". Its videos, in order:
                {list}
                Your only job is to say which one most likely shows the place or situation the player asks about now, from the screenshot, the question, and what you know about the order of events in this game.
                If the titles are only numbers, estimate how far into the game the player is and take the number that fits.
                {(guide.Last > 0 ? $"The last answer came from number {guide.Last}, so the player is most likely in it or a little after it, unless the screenshot says otherwise." : "")}
                {string.Join("\n", missed)}
                {Seen(memory, 8)}
                Write one line only, no explanation:
                VIDEO: <number>
                or, when the question has nothing to do with progress in the game (settings, performance, general talk, something about an earlier answer) and doesn't ask for the walkthrough:
                NONE
                """;
            string answer = await Quick(key, Body(system, chat.TakeLast(3).ToList(), true), TimeSpan.FromSeconds(15), true, ct, "pick");
            Trace?.Invoke("  pick: " + answer.Trim());
            var m = Regex.Match(answer, @"VIDEO\s*:\s*\D{0,3}(\d+)", RegexOptions.IgnoreCase);
            return m.Success && int.TryParse(m.Groups[1].Value, out int found) && numbers.Contains(found) ? found : 0;
        }
    }

    /// <summary>Watches a video (or its part) for what the player asks. The words are for the model that answers, not for the player.</summary>
    static async Task<string> Watch(string key, string game, AiVideo video, string about, List<AiTurn> chat, Action<string> onStatus, CancellationToken ct)
    {
        var shot = chat.LastOrDefault(t => t.Image != null)?.Image;
        string system = $"""
            You watch a YouTube video about the game "{game}" for a player who is stuck: "{video.Title}". {about}
            {(video.ChaptersHere() is { Length: > 0 } ch ? "Its chapters, as its maker wrote them:\n" + ch : "")}
            {(shot != null ? "The picture is the player's own screen right now." : "")}
            Find the same place, enemy or situation in the video and report exactly what is done there, from what you see and hear and not from memory:
            the way to go with landmarks and directions, what to use or hit and when, the order of the steps. At most 150 words, in English, plain text.
            Then these two lines, exactly in this form (the time is where that part begins in the video):
            AT: <M:SS or H:MM:SS>
            COVERS: <at most 25 words: which part of the game this video covers, from its start to its end>
            If that place or situation is not in the video, don't answer the question. Write only:
            MISS: <earlier if it comes before this video in the game, later if after, unknown if you can't tell>
            COVERS: <as above>
            """;
        var ask = new StringBuilder();
        foreach (var t in chat.TakeLast(5).SkipLast(1)) ask.Append(t.User ? "Player, earlier: " : "You, earlier: ").AppendLine(t.Text.Length > 400 ? t.Text[..400] + "…" : t.Text);
        ask.Append("The player asks: ").Append(chat[^1].Text);

        string name = video.Title.Length > 46 ? video.Title[..46] + "…" : video.Title;
        var clock = System.Diagnostics.Stopwatch.StartNew();
        using var tick = new System.Threading.Timer(_ => onStatus(Tf($"🎬 عم يحضر «{name}»… {clock.Elapsed.TotalSeconds:0} ث")), null, 0, 1000);
        return await Quick(key, WatchBody(system, video, shot, ask.ToString()), TimeSpan.FromSeconds(80), true, ct, "video");
    }

    /// <summary>The request with the video in it: few enough frames to stay inside the free tier's limit per minute, more for short ones.</summary>
    static JsonObject WatchBody(string system, AiVideo video, byte[]? shot, string ask)
    {
        double fps = Math.Clamp((120_000.0 / Math.Max(60, video.Seconds) - 32) / 70, 0.1, 1);
        var look = new JsonObject { ["fps"] = Math.Round(fps, 2) };
        if (video.Part > 0) { look["start_offset"] = video.From + "s"; look["end_offset"] = video.From + video.Seconds + "s"; }
        var parts = new JsonArray(new JsonObject { ["file_data"] = new JsonObject { ["file_uri"] = "https://www.youtube.com/watch?v=" + video.Id }, ["video_metadata"] = look });
        if (shot != null) parts.Add(new JsonObject { ["inline_data"] = new JsonObject { ["mime_type"] = "image/jpeg", ["data"] = Convert.ToBase64String(shot) } });
        parts.Add(new JsonObject { ["text"] = ask });
        return new JsonObject
        {
            ["system_instruction"] = new JsonObject { ["parts"] = new JsonArray(new JsonObject { ["text"] = system }) },
            ["contents"] = new JsonArray(new JsonObject { ["role"] = "user", ["parts"] = parts }),
            ["generationConfig"] = new JsonObject { ["maxOutputTokens"] = 2048, ["mediaResolution"] = "MEDIA_RESOLUTION_LOW" },
        };
    }

    /// <summary>Test runs only: watches one video, or a part of it, and says what came back and how long it took.</summary>
    public static async Task TryWatching(Settings s, AiVideo video, string game, string ask, Action<string> log, CancellationToken ct)
    {
        var clock = System.Diagnostics.Stopwatch.StartNew();
        string r;
        try { r = await Watch(Key(s)!, game, video, "", new List<AiTurn> { new() { User = true, Text = ask } }, _ => { }, ct); } catch (Exception e) { r = "✗ " + e.Message; }
        log($"{YouTube.Clock(video.From)}+{YouTube.Clock(video.Seconds)}: {clock.Elapsed.TotalSeconds:0.0} s\n{r}");
    }

    /// <summary>Takes the lines meant for the program out of an answer from the walkthrough.</summary>
    public static (string Text, int At, string? Miss, string Covers) SplitGuide(string raw)
    {
        int at = -1;
        string? miss = null;
        string covers = "";
        var text = new List<string>();
        foreach (var line in raw.Replace("\r", "").Split('\n'))
        {
            var m = Regex.Match(line, @"^[\s*`\-•]*(AT|MISS|COVERS)[*`]*\s*:[\s*`]*(.*?)[\s*`]*$");
            if (!m.Success) { text.Add(line); continue; }
            string value = m.Groups[2].Value;
            switch (m.Groups[1].Value)
            {
                case "AT": at = YouTube.Seconds(Regex.Match(value, @"\d{1,3}(:\d{2}){1,2}").Value); break;
                case "MISS": miss = Regex.Match(value, "earlier|later", RegexOptions.IgnoreCase) is { Success: true } w ? w.Value.ToLowerInvariant() : "unknown"; break;
                default: covers = value.Length > 260 ? value[..260] : value; break;
            }
        }
        return (string.Join("\n", text).Trim(), at, miss, covers);
    }
}
