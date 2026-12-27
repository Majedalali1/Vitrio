using System.IO;
using System.IO.Compression;
using System.Net.Http;
using System.Reflection;
using System.Text.Json;
using System.Text.Json.Nodes;
using System.Windows;
using System.Windows.Media;
using System.Windows.Media.Imaging;

namespace Vitrio;

/// <summary>
/// Games whose book comes with the program: put in its place once, unless the player threw it away. A newer one adds
/// what's missing and leaves everything else alone.
/// </summary>
public static class BookPack
{
    static readonly object Gate = new();
    static volatile bool _done;
    static DateTime _again;
    static readonly string[] Plain = { "places.jsonl", "maps.json", "map-s.jpg", "map-d.jpg", "map-u.jpg", "SOURCES.txt" };

    static string Gone(string id) => Path.Combine(GameBook.Root, id + ".removed");
    public static void Removed(string dir) { if (Names().Any(n => IdOf(n) == Path.GetFileName(dir))) File.WriteAllText(Gone(Path.GetFileName(dir)), ""); }

    static IEnumerable<string> Names() => Assembly.GetExecutingAssembly().GetManifestResourceNames().Where(n => n.StartsWith("book/"));
    static string IdOf(string name) => Path.GetFileNameWithoutExtension(name["book/".Length..]);

    /// <summary>The first time the books are needed.</summary>
    public static void Ready()
    {
        if (_done) return;
        lock (Gate)
        {
            if (_done || DateTime.UtcNow < _again) return;
            bool all = true;
            foreach (var name in Names())
                try { using var from = Assembly.GetExecutingAssembly().GetManifestResourceStream(name)!; Unpack(from, IdOf(name)); }
                catch (Exception e) when (e is IOException or UnauthorizedAccessException or InvalidDataException or JsonException) { App.Note(e); all = false; }
            // A virus scanner or a full disk can be in the way: it tries again the next time a book is asked for.
            (_done, _again) = (all, DateTime.UtcNow.AddSeconds(5));
        }
    }

    internal static void Unpack(Stream from, string id)
    {
        if (File.Exists(Gone(id))) return;
        using var zip = new ZipArchive(from, ZipArchiveMode.Read);
        string dir = Path.Combine(GameBook.Root, id), stamp = Path.Combine(dir, "pack.txt");
        using var r = new StreamReader(zip.GetEntry("pack.txt")!.Open());
        string version = r.ReadToEnd().Trim();
        if (File.Exists(stamp) && string.CompareOrdinal(File.ReadAllText(stamp).Trim(), version) >= 0) return;
        Directory.CreateDirectory(dir);
        void Put(string name)
        {
            if (zip.GetEntry(name) is not { } e) return;
            string to = Path.Combine(dir, name);
            // New files are often held for a moment by whatever scans them.
            for (int left = 12; ; left--)
                try { e.ExtractToFile(to + ".new", true); File.Move(to + ".new", to, true); return; }
                catch (Exception x) when (left > 0 && (x is IOException or UnauthorizedAccessException)) { Thread.Sleep(250); }
        }
        foreach (var name in Plain) Put(name);
        if (File.Exists(Path.Combine(dir, "book.json")))
        {
            // The player's own is there already: only the pages it doesn't have come along.
            foreach (var name in new[] { "pages.jsonl", "arabic.jsonl" })
            {
                string file = Path.Combine(dir, name);
                static string Link(string line) { using var d = JsonDocument.Parse(line); return d.RootElement.TryGetProperty("U", out var u) ? u.GetString() ?? "" : ""; }
                var have = File.Exists(file) ? File.ReadLines(file).Where(l => l.Length > 2).Select(l => { try { return Link(l); } catch (JsonException) { return ""; } }).ToHashSet() : new HashSet<string>();
                if (zip.GetEntry(name) is not { } e) continue;
                using var lines = new StreamReader(e.Open());
                var more = new List<string>();
                while (lines.ReadLine() is { } line) if (line.Length > 2 && !have.Contains(Link(line))) more.Add(line);
                if (more.Count > 0) File.AppendAllText(file, "\n" + string.Join('\n', more) + "\n");
            }
            GameBook.Open(dir)?.Recount();
        }
        else foreach (var name in new[] { "pages.jsonl", "arabic.jsonl", "book.json" }) Put(name); // the last one makes it count
        File.WriteAllText(stamp, version);
    }

    /// <summary>Which of the map's pictures are still missing (they belong to the game, so they don't come with the program).</summary>
    public static List<MapSheet> MapsMissing(string dir) => MapInfo.In(dir)?.Sheets.Where(s => !File.Exists(Path.Combine(dir, Path.GetFileName(s.File)))).ToList() ?? new();

    /// <summary>The line under an answer about a place: the map can only be pointed at once its pictures are here.</summary>
    public static string MapLine(string dir) => MapsMissing(dir).Count == 0
        ? Tr("🗺 افتح خريطة اللعبة وبأشّرلك.")
        : Tr("🗺 لأشّرلك على خريطة اللعبة، اكبس أول «نزّل صور الخريطة» بإعدادات المساعد. مرة وحدة بس.");

    /// <summary>The map pictures being fetched now: which game's, and how many bytes of how many.</summary>
    public sealed record MapLoad(string Dir, long Got, long All);
    public static MapLoad? Loading { get; internal set; }

    /// <summary>Fetches the map's pictures from the game's wiki and keeps them small and grey: only good for recognising the map again.</summary>
    public static async Task FetchMaps(string dir, string host, CancellationToken ct = default)
    {
        if (!System.Text.RegularExpressions.Regex.IsMatch(host, @"^[a-z0-9-]+\.fandom\.com$")) return;
        lock (Gate) { if (Loading != null) return; Loading = new(dir, 0, 0); }
        try { await Fetch(dir, host, ct); }
        finally { Loading = null; }
    }

    static async Task Fetch(string dir, string host, CancellationToken ct)
    {
        using var http = new HttpClient { Timeout = TimeSpan.FromMinutes(1) };
        http.DefaultRequestHeaders.UserAgent.ParseAdd("Vitrio/3 (game helper)");
        // First where they are and how big, so the bar knows the whole way.
        var all = new List<(MapSheet Sheet, Uri At, long Size)>();
        foreach (var s in MapsMissing(dir))
        {
            var j = JsonNode.Parse(await http.GetStringAsync($"https://{host}/api.php?action=query&prop=imageinfo&iiprop=url%7Csize&format=json&titles=File:{Uri.EscapeDataString(s.From)}", ct));
            var info = (j?["query"]?["pages"] as JsonObject)?.First().Value?["imageinfo"]?[0];
            string url = info?["url"]?.GetValue<string>() ?? "";
            if (!Uri.TryCreate(url, UriKind.Absolute, out var u) || u.Scheme != "https" || !u.Host.EndsWith(".nocookie.net")) throw new HttpRequestException("no picture: " + s.From);
            all.Add((s, new Uri(url + (url.Contains('?') ? "&" : "?") + "format=original"), info?["size"]?.GetValue<long>() ?? 0));
        }
        long whole0 = all.Sum(a => a.Size), before = 0;
        foreach (var (s, at, size) in all)
        {
            var bytes = await Load(http, at, got => Loading = new(dir, before + Math.Min(got, size), whole0), ct);
            before += size;
            await Task.Run(() =>
            {
                double x = s.Part[0], y = s.Part[1], w = s.Part[2], h = s.Part[3], tw = s.Part[4], th = s.Part[5], k = tw / w;
                var whole = BitmapDecoder.Create(new MemoryStream(bytes), BitmapCreateOptions.DelayCreation | BitmapCreateOptions.IgnoreColorProfile, BitmapCacheOption.None).Frames[0];
                if (whole.PixelWidth < x + w || whole.PixelHeight < y + h) throw new InvalidDataException("another picture: " + s.From);
                // Made small while it's read: whole it would take half a gigabyte.
                var small = new BitmapImage();
                small.BeginInit();
                small.CreateOptions = BitmapCreateOptions.IgnoreColorProfile;
                small.CacheOption = BitmapCacheOption.OnLoad;
                small.DecodePixelWidth = (int)Math.Round(whole.PixelWidth * k);
                small.DecodePixelHeight = (int)Math.Round(whole.PixelHeight * k);
                small.StreamSource = new MemoryStream(bytes);
                small.EndInit();
                int left = (int)Math.Round(x * k), top = (int)Math.Round(y * k);
                var part = new CroppedBitmap(small, new Int32Rect(left, top, Math.Min((int)tw, small.PixelWidth - left), Math.Min((int)th, small.PixelHeight - top)));
                var jpg = new JpegBitmapEncoder { QualityLevel = 82 };
                jpg.Frames.Add(BitmapFrame.Create(new FormatConvertedBitmap(part, PixelFormats.Gray8, null, 0)));
                string to = Path.Combine(dir, Path.GetFileName(s.File));
                using (var file = File.Create(to + ".new")) jpg.Save(file);
                File.Move(to + ".new", to, true);
            }, ct);
        }
    }

    /// <summary>However slow the connection is, it goes on as long as something still arrives.</summary>
    static async Task<byte[]> Load(HttpClient http, Uri at, Action<long> got, CancellationToken ct)
    {
        using var r = await http.GetAsync(at, HttpCompletionOption.ResponseHeadersRead, ct);
        r.EnsureSuccessStatusCode();
        using var quiet = CancellationTokenSource.CreateLinkedTokenSource(ct);
        using var from = await r.Content.ReadAsStreamAsync(ct);
        var to = new MemoryStream();
        var part = new byte[81920];
        while (true)
        {
            quiet.CancelAfter(TimeSpan.FromSeconds(60));
            int n = await from.ReadAsync(part, quiet.Token);
            if (n == 0) break;
            to.Write(part, 0, n);
            got(to.Length);
        }
        if (r.Content.Headers.ContentLength is { } want && want != to.Length) throw new HttpRequestException("the picture came only in part");
        return to.ToArray();
    }
}
