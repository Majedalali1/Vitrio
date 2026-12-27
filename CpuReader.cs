using LibreHardwareMonitor.Hardware;

namespace GameHUD;

/// <summary>The processor's numbers. One reading that fails doesn't take its name along, and a temperature that got stuck isn't shown as if it were new.</summary>
public sealed class CpuReader
{
    const int StuckAfter = 10_000, GoneAfter = 10_000;
    static readonly int[] Waits = { 0, 10_000, 20_000, 30_000, 60_000 };
    const int NeverWorked = 300_000;
    readonly Func<long> _clock;
    readonly HashSet<string> _noted = new();
    string? _name;
    (float? Temp, float? Power) _last;
    long _moved, _good, _tried;
    int _tries;
    bool _worked;

    /// <summary>Why the last reading failed, for the log.</summary>
    public string? Error { get; private set; }

    public CpuReader(Func<long>? clock = null)
    {
        _clock = clock ?? (() => Environment.TickCount64);
        _good = _moved = _clock();
    }

    public void Read(IHardware? cpu, HwSnapshot s)
    {
        if (cpu != null) try { _name = HardwareService.ShortCpu(cpu.Name); } catch { }
        if (!string.IsNullOrEmpty(_name)) s.CpuName = _name;
        if (cpu == null) return;

        // What was read before it failed still counts; what wasn't stands still and is caught below.
        Error = null;
        try { cpu.Update(); }
        catch (Exception ex)
        {
            Error = $"{ex.GetType().Name}: {ex.Message}";
            if (_noted.Add(ex.GetType().Name)) App.Note(new Exception("processor: a reading failed", ex));
        }

        var temps = cpu.Sensors.Where(x => x.SensorType == SensorType.Temperature).ToList();
        // Not "Core Max" and "Core Average": on Intel the library leaves the old number in them when nothing could be read.
        float? temp = HardwareService.Val(cpu, SensorType.Temperature, "Core (Tctl/Tdie)", "CPU Package", "Core (Tctl)", "Package")
            ?? temps.Where(x => x.Name.Contains("Core") && !x.Name.Contains("Distance") && x.Name is not ("Core Max" or "Core Average") && x.Value is > 0).Max(x => x.Value)
            ?? temps.FirstOrDefault(x => !x.Name.Contains("Distance") && x.Name is not ("Core Max" or "Core Average") && x.Value is > 0)?.Value;
        float? power = HardwareService.Val(cpu, SensorType.Power, "Package", "CPU Package");
        // Without the PawnIO driver some sensors read 0 instead of being missing.
        if (temp <= 0) temp = null;
        if (power <= 0) power = null;

        // The power is never twice the same to the last digit: both standing still means nothing is being read any more.
        long t = _clock();
        if (power == null || (temp, power) != _last) { _last = (temp, power); _moved = t; }
        if (t - _moved < StuckAfter) (s.CpuTemp, s.CpuPower) = (temp, power);

        s.CpuLoad = HardwareService.Val(cpu, SensorType.Load, "CPU Total");
        s.CpuMaxCore = HardwareService.Val(cpu, SensorType.Load, "CPU Core Max")
            ?? cpu.Sensors.Where(x => x.SensorType == SensorType.Load && x.Name.StartsWith("CPU Core #") && x.Value.HasValue).Select(x => x.Value).DefaultIfEmpty(null).Max();
        // AMD says "Core #1", Intel "CPU Core #1", "P-Core #1" or "E-Core #1". "Effective" counts the time asleep, too.
        var clocks = cpu.Sensors.Where(x => x.SensorType == SensorType.Clock && x.Name.Contains("Core #") && !x.Name.Contains("Effective") && x.Value is > 0).Select(x => x.Value!.Value).ToList();
        if (clocks.Count > 0) s.CpuClock = clocks.Average();

        if (s.CpuTemp == null) return;
        if (_tries > 0 && t - _tried > 60_000) _tries = 0;
        _good = _moved; // a number that stands still was last good when it last moved
        _worked = true;
    }

    /// <summary>
    /// No temperature for a while although the driver is there: open the processor again, and go on until it's back. Soon every
    /// minute; every five where it never worked at all, so a PC that can't isn't kept busy for nothing.
    /// </summary>
    public bool OpenAgain()
    {
        long t = _clock();
        if (t - _good < GoneAfter) return false;
        int wait = !_worked && _tries >= Waits.Length ? NeverWorked : Waits[Math.Min(_tries, Waits.Length - 1)];
        if (_tries > 0 && t - _tried < wait) return false;
        if (_tries == 0) App.Note(new Exception($"processor: no temperature for {(t - _good) / 1000} s ({(_worked ? "it worked before" : "never worked")}), opening it again. {Error}"));
        _tries++;
        _tried = t;
        return true;
    }
}
