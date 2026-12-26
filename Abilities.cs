using System.Management;
using System.Text.RegularExpressions;

namespace GameHUD;

/// <summary>A device as Windows lists it: what kind, its PCI/USB name, and what's wrong with it (Windows' own code, 28 = no driver).</summary>
public sealed record DeviceState(string Name, string Class, string Id, int Code, bool BasicDisplay = false);

/// <summary>A device that needs a driver, in words, and the page that has it.</summary>
public sealed record DriverNeed(string Id, string Text, string Site);

/// <summary>Every device in the PC without a driver, or with one that doesn't work. Only looks; a click opens the page that has it.</summary>
public static class Drivers
{
    public const string PawnIo = "https://pawnio.eu", OpenRgb = "https://openrgb.org", Windows = "ms-settings:windowsupdate-optionalupdates";
    const string Nvidia = "https://www.nvidia.com/en-us/drivers/", Amd = "https://www.amd.com/en/support/download/drivers.html",
        Intel = "https://www.intel.com/content/www/us/en/support/detect.html";

    public static string CardSite(string card) => card.Contains("NVIDIA", StringComparison.OrdinalIgnoreCase) ? Nvidia : card.Contains("Radeon", StringComparison.OrdinalIgnoreCase) ? Amd : Intel;

    static volatile IReadOnlyList<DriverNeed> _missing = Array.Empty<DriverNeed>();
    public static IReadOnlyList<DriverNeed> Missing => _missing;
    /// <summary>A PC whose fans and power limits belong to its own firmware.</summary>
    public static bool Laptop { get; private set; }
    /// <summary>Replaced in --drivertest.</summary>
    public static Func<(List<DeviceState> Devices, bool Laptop)> Ask = AskWindows;
    static int _busy;
    static long _next;

    /// <summary>Looks again, in the background: every quarter minute while something is missing (it goes away by itself once installed), else every five.</summary>
    public static void Look(bool now = false)
    {
        if (!now && Environment.TickCount64 < _next || Interlocked.Exchange(ref _busy, 1) == 1) return;
        _ = Task.Run(() =>
        {
            try
            {
                var (devices, laptop) = Ask();
                Laptop = laptop;
                _missing = From(devices);
            }
            catch (Exception ex) when (ex is ManagementException or System.Runtime.InteropServices.COMException or UnauthorizedAccessException) { }
            finally { _next = Environment.TickCount64 + (_missing.Count > 0 ? 15_000 : 300_000); Volatile.Write(ref _busy, 0); }
        });
    }

    // No driver / a driver that is broken, blocked or didn't start. Not: switched off by the user (22), unplugged (24, 45), waiting for a restart (14).
    static readonly int[] None = { 1, 18, 28 }, Broken = { 3, 10, 19, 31, 32, 37, 39, 40, 41, 43, 48, 52 };

    public static List<DriverNeed> From(IEnumerable<DeviceState> devices)
    {
        var list = new List<DriverNeed>();
        foreach (var d in devices)
        {
            // Not hardware, or a paired Bluetooth thing that's simply away.
            if (Regex.IsMatch(d.Id, @"^(ROOT|SWD|SW|BTH\w*)\\", RegexOptions.IgnoreCase)) continue;
            bool none = None.Contains(d.Code) || d.BasicDisplay;
            if (!none && !Broken.Contains(d.Code)) continue;
            bool card = d.BasicDisplay || d.Class.Equals("Display", StringComparison.OrdinalIgnoreCase);
            string ven = Regex.Match(d.Id, @"VEN_([0-9A-F]{4})", RegexOptions.IgnoreCase).Groups[1].Value.ToUpperInvariant();
            string? maker = ven switch { "10DE" => "NVIDIA", "1002" or "1022" => "AMD", "8086" => "Intel", _ => null };
            string site = maker switch { "NVIDIA" => Nvidia, "AMD" => Amd, "Intel" => Intel, _ => Windows };
            string what = card ? maker == null ? Tr("كرت الشاشة") : Tf($"كرت الشاشة {maker}") : d.Name.Trim() is { Length: > 0 } n ? $"«{n}»" : maker == null ? Tr("قطعة ما عرفها ويندوز") : Tf($"قطعة من {maker}");
            if (list.Any(x => x.Id == d.Id)) continue;
            list.Add(new DriverNeed(d.Id, none ? Tf($"{what}: تعريفه مو مثبّت") : Tf($"{what}: تعريفه مو شغّال متل لازم (رمز {d.Code})"), site));
        }
        return list;
    }

    static (List<DeviceState>, bool) AskWindows()
    {
        var list = new List<DeviceState>();
        using (var q = new ManagementObjectSearcher("SELECT Name, PNPClass, PNPDeviceID, ConfigManagerErrorCode, Present FROM Win32_PnPEntity WHERE ConfigManagerErrorCode <> 0"))
            foreach (ManagementObject o in q.Get())
                using (o)
                    if (o["Present"] is not false)
                        list.Add(new(o["Name"] as string ?? "", o["PNPClass"] as string ?? "", o["PNPDeviceID"] as string ?? "", Convert.ToInt32(o["ConfigManagerErrorCode"] ?? 0)));
        // Windows' own plain picture driver: the card shows something, but nothing of what it can do.
        using (var q = new ManagementObjectSearcher("SELECT Name, PNPDeviceID, InfFilename FROM Win32_VideoController"))
            foreach (ManagementObject o in q.Get())
                using (o)
                    if (o["PNPDeviceID"] is string id && id.StartsWith(@"PCI\", StringComparison.OrdinalIgnoreCase) && "display.inf".Equals(o["InfFilename"] as string, StringComparison.OrdinalIgnoreCase))
                    {
                        list.RemoveAll(x => x.Id == id);
                        list.Add(new(o["Name"] as string ?? "", "Display", id, 28, true));
                    }
        return (list, SystemCheck.IsLaptop());
    }
}

/// <summary>What this PC lets Vitrio do. Null: not known (yet).</summary>
public sealed record Abilities(string Card, bool CardTunes, bool Power, bool Clocks, bool CardFans, bool Driver, bool Laptop, int? BoardFans, bool LightServer, int Lights)
{
    /// <summary>Why there's nothing to set on the board's page, or null when there is.</summary>
    public static string? NoBoardFans(bool driver, bool laptop, int? fans) =>
        fans > 0 ? null
        : laptop ? Tr("هاد لابتوب: مراوحه بيتحكم فيها الجهاز نفسه، فما في شي ينضبط من هون.")
        : !driver ? Tr("لازم تعريف PawnIO المجاني ليقدر البرنامج يقرأ البورد.")
        : fans == null ? Tr("عم نقرأ شريحة البورد…")
        : Tr("لوحة هالجهاز ما بتخلي البرامج تتحكم بمراوحها، أو البرنامج مو شغّال كأدمن. مراوحك بتضل على إعدادات البيوس.");

    /// <summary>Why the card can't be set, or null when at least something can.</summary>
    public static string? NoCard(string card, bool tunes, bool any) =>
        tunes && any ? null
        : tunes ? Tr("كرتك ما بيسمح للبرامج تغيّر إعداداته، وهاد طبيعي باللابتوبات. الحرارة والاستهلاك بينقروا عادي.")
        : card is "" or "GPU" ? Tr("التحكم بالكرت لكروت NVIDIA بس.")
        : Tf($"{card}: الحرارة والاستهلاك بينقروا، بس التحكم لكروت NVIDIA.");

    public List<CheckResult> Rows()
    {
        var list = new List<CheckResult>();
        void Row(string title, string? no, string yes, Func<string>? fix = null) => list.Add(new CheckResult
        {
            Level = no == null ? CheckLevel.Ok : CheckLevel.Info, Title = title, Detail = no ?? yes, Fix = no == null ? null : fix, FixLabel = Tr("إصلاح"),
        });
        var parts = new List<string>();
        if (Power) parts.Add(Tr("حد الاستهلاك"));
        if (Clocks) parts.Add(Tr("الترددات"));
        if (CardFans) parts.Add(Tr("مراوح الكرت"));
        Row(Tr("التحكم بالكرت"), NoCard(Card, CardTunes, parts.Count > 0), Tr("بيقدر يغيّر: ") + string.Join(Tr("، "), parts) + ".");
        Row(Tr("مراوح الكيس والمضخة"), NoBoardFans(Driver, Laptop, BoardFans), Tf($"بيقدر يتحكم بـ{BoardFans ?? 0} منها."), Driver || Laptop ? null : SystemCheck.Open(Drivers.PawnIo));
        Row(Tr("الإضاءة"), Lights > 0 ? null : LightServer || Laptop ? Tr("ما في إضاءة ARGB بيقدر يتحكم فيها على هالجهاز.") : Tr("OpenRGB مو شغّال. إذا عندك إضاءة ARGB نزّله، وإذا ما عندك ما في داعي."),
            Tf($"بيقدر يتحكم بـ{Lights} قطع إضاءة."), LightServer || Laptop ? null : SystemCheck.Open(Drivers.OpenRgb));
        return list;
    }
}
