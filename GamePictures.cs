using System.IO;
using System.Net.Http;
using System.Text.Json;
using System.Text.RegularExpressions;

namespace Vitrio;

/// <summary>
/// Large pictures of a Steam game for the home page. The one Steam keeps on the PC is 1920 × 620 and goes soft in a large window;
/// its store has the same in twice the size, and pictures out of the game, up to 4K. Fetched once for the game that's shown, and
/// only the last few games' are kept.
/// </summary>
public static class GamePictures
{
    const int Shots = 4, Games = 4, Most = 12 << 20;
    /// <summary>Tests don't fetch anything into the user's own folder.</summary>
    internal static bool Off;
    static string Root => Environment.GetEnvironmentVariable("VITRIO_ART") ?? Path.Combine(Settings.Dir, "game-pictures");
    static string Folder(string id) => Path.Combine(Root, id);
    static readonly HashSet<string> _asked = new(); // at most once each time the program runs

    /// <summary>What can be shown behind a game, the best first. A picture the user chose stays alone.</summary>
    public static List<string> Of(LibraryGame g, bool own)
    {
        if (own || g.Source != "Steam" || !Known(g.Id)) return Only(g);
        try
        {
            string dir = Folder(g.Id), hero = Path.Combine(dir, "hero.jpg");
            if (!Directory.Exists(dir)) return Only(g);
            var all = Directory.GetFiles(dir, "shot*.jpg").Order(StringComparer.Ordinal).ToList();
            if (File.Exists(hero)) all.Insert(0, hero);
            else if (g.Hero != null && File.Exists(g.Hero)) all.Insert(0, g.Hero);
            return all.Count > 0 ? all : Only(g);
        }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException) { return Only(g); }
    }

    static List<string> Only(LibraryGame g) => new[] { g.Hero, g.Cover }.Where(f => f != null && File.Exists(f)).Take(1).ToList()!;
    static bool Known(string id) => Regex.IsMatch(id, @"^\d{1,10}$");

    /// <summary>Fetches what isn't there yet, one after the other. True: there's something new. Stops as soon as a game runs.</summary>
    public static async Task<bool> Fetch(LibraryGame g, Func<bool> stop)
    {
        if (Off || g.Source != "Steam" || !Known(g.Id) || Environment.GetEnvironmentVariable("VITRIO_NONET") != null) return false;
        string dir = Folder(g.Id), done = Path.Combine(dir, "done");
        lock (_asked) if (File.Exists(done) || !_asked.Add(g.Id)) return false;
        bool any = false, all = true;
        try
        {
            using var http = new HttpClient { Timeout = TimeSpan.FromMinutes(3), MaxResponseContentBufferSize = Most };
            async Task<bool> Get(string url, string name)
            {
                string to = Path.Combine(dir, name);
                if (File.Exists(to)) return true;
                using var r = await http.GetAsync(url).ConfigureAwait(false);
                if (!r.IsSuccessStatusCode) return false;
                var bytes = await r.Content.ReadAsByteArrayAsync().ConfigureAwait(false);
                if (bytes.Length < 1000 || bytes[0] != 0xFF || bytes[1] != 0xD8) return false; // not a JPEG
                Directory.CreateDirectory(dir);
                await File.WriteAllBytesAsync(to + ".part", bytes).ConfigureAwait(false);
                File.Move(to + ".part", to, true);
                return any = true;
            }

            // Newer games have their pictures in a folder of their own, named as in Steam's cache.
            string sub = Path.GetFileName(Path.GetDirectoryName(g.Hero ?? "") ?? "");
            sub = Regex.IsMatch(sub, "^[0-9a-f]{40}$") ? sub + "/" : "";
            if (stop()) all = false;
            else await Get($"https://shared.steamstatic.com/store_item_assets/steam/apps/{g.Id}/{sub}library_hero_2x.jpg", "hero.jpg").ConfigureAwait(false);

            using var doc = JsonDocument.Parse(await http.GetStringAsync($"https://store.steampowered.com/api/appdetails?appids={g.Id}&filters=screenshots").ConfigureAwait(false));
            int n = 0;
            foreach (var url in Urls(doc.RootElement, g.Id).Take(Shots))
            {
                if (stop()) { all = false; break; }
                all &= await Get(url, $"shot{++n}.jpg").ConfigureAwait(false);
            }
            if (all) { Directory.CreateDirectory(dir); File.WriteAllText(done, ""); }
        }
        catch (Exception e) when (e is HttpRequestException or TaskCanceledException or JsonException or IOException or UnauthorizedAccessException) { all = false; }
        if (!all) lock (_asked) _asked.Remove(g.Id); // again the next time the home page opens
        if (any) Tidy(g.Id);
        return any;
    }

    /// <summary>The store's pictures in their own size: the address without the smaller size in it.</summary>
    internal static List<string> Urls(JsonElement root, string id)
    {
        var list = new List<string>();
        if (root.ValueKind != JsonValueKind.Object || !root.TryGetProperty(id, out var app) || !app.TryGetProperty("data", out var data) || data.ValueKind != JsonValueKind.Object
            || !data.TryGetProperty("screenshots", out var shots) || shots.ValueKind != JsonValueKind.Array) return list;
        foreach (var s in shots.EnumerateArray())
            if (s.TryGetProperty("path_full", out var p) && Uri.TryCreate(p.GetString(), UriKind.Absolute, out var u) && u.Scheme == "https"
                && u.Host.EndsWith(".steamstatic.com", StringComparison.OrdinalIgnoreCase) && u.AbsolutePath.EndsWith(".jpg", StringComparison.OrdinalIgnoreCase))
                list.Add($"https://{u.Host}{Regex.Replace(u.AbsolutePath, @"\.\d+x\d+\.jpg$", ".jpg")}");
        return list;
    }

    /// <summary>Only this program's own folder, only folders named like a game's number.</summary>
    static void Tidy(string keep)
    {
        try
        {
            foreach (var d in new DirectoryInfo(Root).GetDirectories().Where(d => Known(d.Name) && d.Name != keep).OrderByDescending(d => d.LastWriteTimeUtc).Skip(Games - 1)) d.Delete(true);
        }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException) { } // one is being shown: the next time
    }
}
