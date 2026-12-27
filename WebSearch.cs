using System.Net;
using System.Net.Http;
using System.Text;
using System.Text.RegularExpressions;

namespace Vitrio;

/// <summary>
/// Looks something up on the open web for the assistant: one search, then the parts of the best pages that are about it.
/// No key and no account; the question goes to the search page and nothing else about the player does.
/// </summary>
public static class WebSearch
{
    public sealed record Hit(string Title, string Link, string About);

    static readonly HttpClient Http = Client();
    static HttpClient Client()
    {
        var c = new HttpClient(new SocketsHttpHandler { AutomaticDecompression = DecompressionMethods.All, UseCookies = false, MaxAutomaticRedirections = 4 })
        { Timeout = TimeSpan.FromSeconds(9), MaxResponseContentBufferSize = 3_000_000 };
        c.DefaultRequestHeaders.UserAgent.ParseAdd("Mozilla/5.0 (Windows NT 10.0; Win64; x64)");
        c.DefaultRequestHeaders.AcceptLanguage.ParseAdd("en,ar;q=0.8");
        return c;
    }

    internal static string Text(string html) => Regex.Replace(WebUtility.HtmlDecode(Regex.Replace(html, "<[^>]+>", "")), @"\s+", " ").Trim();

    public static async Task<List<Hit>> Search(string query, CancellationToken ct) =>
        Hits(await Http.GetStringAsync("https://html.duckduckgo.com/html/?q=" + Uri.EscapeDataString(query), ct));

    public static List<Hit> Hits(string html)
    {
        var hits = new List<Hit>();
        foreach (var part in html.Split("class=\"result__title\"").Skip(1))
        {
            var a = Regex.Match(part, "class=\"result__a\"[^>]*href=\"([^\"]+)\"[^>]*>(.*?)</a>", RegexOptions.Singleline);
            if (!a.Success) continue;
            string link = WebUtility.HtmlDecode(a.Groups[1].Value);
            var real = Regex.Match(link, @"[?&]uddg=([^&]+)");
            if (real.Success) link = Uri.UnescapeDataString(real.Groups[1].Value);
            if (!Public(link) || hits.Any(h => h.Link == link)) continue;
            hits.Add(new Hit(Text(a.Groups[2].Value), link, Text(Regex.Match(part, "class=\"result__snippet\"[^>]*>(.*?)</a>", RegexOptions.Singleline).Groups[1].Value)));
        }
        return hits;
    }

    /// <summary>An ordinary page on the internet: never something on this PC or in the house.</summary>
    static bool Public(string link) =>
        Uri.TryCreate(link, UriKind.Absolute, out var u) && u.Scheme == "https" && u.IsDefaultPort && u.HostNameType == UriHostNameType.Dns && u.Host.Contains('.')
        && !Regex.IsMatch(u.Host, @"\.(local|lan|internal|home|localhost|test|arpa)$", RegexOptions.IgnoreCase) && !u.Host.EndsWith("duckduckgo.com");

    /// <summary>What the best pages say about the question, or null when nothing was found.</summary>
    public static async Task<(string Text, List<Hit> Used)?> Read(string game, string query, CancellationToken ct)
    {
        string full = query.Contains(game, StringComparison.OrdinalIgnoreCase) ? query : game + " " + query;
        var hits = await Search(full, ct);
        if (hits.Count == 0) return null;
        var words = Words(query);
        // Videos have their own way in.
        var pages = hits.Where(h => !Regex.IsMatch(h.Link, @"youtube\.com|youtu\.be|tiktok\.com|instagram\.com|facebook\.com|\.pdf($|\?)", RegexOptions.IgnoreCase)).Take(5).ToList();
        var texts = await Task.WhenAll(pages.Select(async h =>
        {
            try
            {
                using var res = await Http.GetAsync(h.Link, ct);
                if (!res.IsSuccessStatusCode || res.Content.Headers.ContentType?.MediaType is { } type && !type.Contains("html") || !Public(res.RequestMessage?.RequestUri?.ToString() ?? "")) return "";
                return About(await res.Content.ReadAsStringAsync(ct), words, 2200);
            }
            catch (Exception) when (!ct.IsCancellationRequested) { return ""; }
        }));
        var sb = new StringBuilder();
        var used = new List<Hit>();
        int whole = 0;
        for (int i = 0; i < pages.Count; i++)
        {
            string text = texts[i].Length > 200 && whole < 3 ? texts[i] : "";
            if (text != "") whole++;
            if (text == "" && pages[i].About == "") continue;
            sb.Append("### ").Append(pages[i].Title).Append(" (").Append(new Uri(pages[i].Link).Host).AppendLine(")").AppendLine(text != "" ? text : pages[i].About).AppendLine();
            used.Add(pages[i]);
        }
        return sb.Length == 0 ? null : (sb.ToString(), used);
    }

    static readonly string[] Common = { "the", "and", "how", "for", "what", "where", "with", "best", "guide", "reddit", "you", "are", "does", "can", "game", "get", "tips", "find" };

    public static string[] Words(string query) => Regex.Matches(query.ToLowerInvariant(), @"[\p{L}\p{N}']{3,}").Select(m => m.Value).Except(Common).Distinct().ToArray();

    static readonly TimeSpan Patience = TimeSpan.FromSeconds(2); // for a page that's broken in just the wrong way

    /// <summary>The kind of line a stuck player is after.</summary>
    static readonly Regex Useful = new(@"weak|resist|immun|strateg|dodge|parry|locat|found (in|at|on|by)|reward|obtain|unlock|defeat|behind|puzzle|solution", RegexOptions.IgnoreCase | RegexOptions.Compiled);

    /// <summary>The lines of a page that are about these words, with what's around them, in their order. A wiki's info box comes first, as "name: value".</summary>
    public static string About(string html, string[] words, int most, bool wiki = false)
    {
        html = Regex.Replace(html, @"<!--.*?-->", "", RegexOptions.Singleline, Patience);
        string box = !wiki ? "" : string.Join("; ", Regex.Matches(html, @"pi-data-label[^>]*>(.*?)</h3>\s*<div[^>]*pi-data-value[^>]*>(.*?)</div>", RegexOptions.Singleline, Patience)
            .Select(m => Text(m.Groups[1].Value) + ": " + Text(Regex.Replace(m.Groups[2].Value, @"<br\s*/?>|</li>", ", "))).Where(l => l.Length < 200).Take(25));
        html = Regex.Replace(html, @"<(script|style|noscript|svg|nav|header|footer|aside|form|button|select|iframe|template)\b.*?</\1>", " ", RegexOptions.Singleline | RegexOptions.IgnoreCase, Patience);
        html = Regex.Replace(html, @"</?(p|div|li|ul|ol|h[1-6]|br|tr|table|section|article|blockquote|dd|dt|dl)\b[^>]*>", "\n", RegexOptions.IgnoreCase);
        html = Regex.Replace(html, @"</t[dh]>", " | ", RegexOptions.IgnoreCase);
        var lines = html.Split('\n').Select(Text).Where(l => wiki ? l.Length >= 14 && l.Count(char.IsLetter) >= 8 : l.Length >= 25 && l.Count(char.IsLetter) > l.Length / 2).Distinct().ToList();
        if (box.Length > 900) box = box[..900] + "…";
        return lines.Count == 0 ? box : (box != "" ? box + "\n" : "") + Best(lines, words, most - box.Length);
    }

    /// <summary>The same for text that's plain already, a fact a line.</summary>
    public static string Best(string text, string[] words, int most) => text.Length <= most ? text : Best(text.Split('\n').ToList(), words, most);

    static string Best(List<string> lines, string[] words, int most)
    {
        var low = lines.Select(l => l.ToLowerInvariant()).ToArray();
        // A word that's in nearly every line (the page's own subject) says little about one of them.
        var weight = words.Select(w => 10 - 7.0 * low.Count(l => l.Contains(w)) / low.Length).ToArray();
        var worth = low.Select(l => words.Select((w, i) => l.Contains(w) ? weight[i] : 0).Sum() + Math.Min(l.Length, 300) / 100.0 + (Useful.IsMatch(l) ? 4 : 0) - (l != "" && l[0] is '"' or '“' or '«' ? 8 : 0)).ToArray();
        // A line counts more next to others that are about it.
        var near = worth.Select((w, i) => w + (i > 0 ? worth[i - 1] * 0.5 : 0) + (i + 1 < worth.Length ? worth[i + 1] * 0.5 : 0)).ToArray();
        var take = new SortedSet<int>();
        int size = 0;
        foreach (int i in Enumerable.Range(0, lines.Count).OrderByDescending(i => near[i]))
        {
            if (near[i] < 5) break;
            int len = Math.Min(lines[i].Length, 700);
            if (size + len > most) continue;
            take.Add(i);
            size += len + 1;
        }
        return string.Join("\n", take.Select(i => lines[i].Length > 700 ? lines[i][..700] + "…" : lines[i]));
    }
}
