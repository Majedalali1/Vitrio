using System.IO;
using LibreHardwareMonitor.Hardware;

namespace GameHUD;

public static partial class FanTest
{
    /// <summary>A processor made up of the library's own sensor names. "Broken" stops it the way the library does on each make.</summary>
    sealed class FakeCpu : IHardware
    {
        public bool Broken, Throws;
        readonly bool _intel;
        int _n;
        public FakeCpu(bool intel)
        {
            _intel = intel;
            Name = intel ? "Intel Core i5-13400F" : "AMD Ryzen 5 9600X";
            var made = intel
                ? new[] { (SensorType.Temperature, "Core Max"), (SensorType.Temperature, "Core Average"), (SensorType.Temperature, "P-Core #1"), (SensorType.Temperature, "P-Core #1 Distance to TjMax"), (SensorType.Temperature, "CPU Package"),
                    (SensorType.Power, "CPU Package"), (SensorType.Clock, "P-Core #1"), (SensorType.Clock, "E-Core #1"), (SensorType.Clock, "Bus Speed"), (SensorType.Load, "CPU Total") }
                : new[] { (SensorType.Temperature, "Core (Tctl/Tdie)"), (SensorType.Power, "Package"), (SensorType.Clock, "Core #1"), (SensorType.Clock, "Core #1 (Effective)"), (SensorType.Load, "CPU Total") };
            Sensors = made.Select((x, i) => (ISensor)new FakeSensor(this, x.Item1, i, x.Item2)).ToArray();
        }

        void Set(SensorType type, string name, float? v) => ((FakeSensor)Sensors.First(x => x.SensorType == type && x.Name == name)).Value = v;

        public void Update()
        {
            _n++;
            Set(SensorType.Load, "CPU Total", 20 + _n % 7);
            if (Throws) throw new TimeoutException("Timeout waiting for PCI bus mutex");
            if (_intel)
            {
                if (!Broken) { Set(SensorType.Temperature, "Core Max", 61); Set(SensorType.Temperature, "Core Average", 58); }
                Set(SensorType.Temperature, "P-Core #1", Broken ? null : 60); Set(SensorType.Temperature, "P-Core #1 Distance to TjMax", Broken ? null : 40);
                Set(SensorType.Temperature, "CPU Package", Broken ? null : 62); Set(SensorType.Power, "CPU Package", Broken ? 0 : 45 + _n * .01f);
                Set(SensorType.Clock, "P-Core #1", 4600); Set(SensorType.Clock, "E-Core #1", 3400); Set(SensorType.Clock, "Bus Speed", 100);
            }
            else if (!Broken) { Set(SensorType.Temperature, "Core (Tctl/Tdie)", 55); Set(SensorType.Power, "Package", 60 + _n * .01f); Set(SensorType.Clock, "Core #1", 5400); Set(SensorType.Clock, "Core #1 (Effective)", 900); }
        }

        public ISensor[] Sensors { get; }
        public HardwareType HardwareType => HardwareType.Cpu;
        public Identifier Identifier { get; } = new("cpu", "fake", "0");
        public string Name { get; set; }
        public IHardware Parent => null!;
        public IHardware[] SubHardware => Array.Empty<IHardware>();
        public string GetReport() => "";
        public IDictionary<string, string> Properties { get; } = new Dictionary<string, string>();
        public event SensorEventHandler? SensorAdded { add { } remove { } }
        public event SensorEventHandler? SensorRemoved { add { } remove { } }
        public void Accept(IVisitor visitor) { }
        public void Traverse(IVisitor visitor) { }
    }

    /// <summary>--cputest folder: an AMD and an Intel processor whose readings fail and come back. The clock is made up, so it takes no time.</summary>
    public static int Cpu(string dir)
    {
        Directory.CreateDirectory(dir);
        var log = new List<string>();
        void Is(string what, bool ok, object? more = null) => log.Add($"{(ok ? "ok  " : "FAIL")} {what}  {more}");
        foreach (bool intel in new[] { false, true })
        {
            string who = intel ? "Intel" : "AMD", name = intel ? "i5-13400F" : "Ryzen 5 9600X";
            long now = 1000;
            int opened = 0;
            var cpu = new FakeCpu(intel);
            var r = new CpuReader(() => now);
            HwSnapshot Go(int seconds) { HwSnapshot s = new(); for (int i = 0; i < seconds; i++) { now += 1000; s = new(); r.Read(cpu, s); if (r.OpenAgain()) opened++; } return s; }

            var a = Go(1);
            Is($"{who}: everything there from the first second", a.CpuName == name && a.CpuTemp == (intel ? 62 : 55) && a.CpuPower > 0, $"{a.CpuName} {a.CpuTemp}° {a.CpuPower}W");
            Is($"{who}: the clock is the cores' own", a.CpuClock == (intel ? 4000 : 5400), a.CpuClock);
            a = Go(300);
            Is($"{who}: the same temperature for five minutes isn't taken for a stuck one", a.CpuTemp != null && opened == 0);
            cpu.Throws = true; a = Go(3);
            Is($"{who}: a failed reading keeps the name, the load and the temperature", a.CpuName == name && a.CpuTemp != null && a.CpuLoad != null, $"{a.CpuName} {a.CpuTemp}°");
            a = Go(15);
            Is($"{who}: after ten seconds it's unknown, not old", a.CpuTemp == null && a.CpuPower == null && a.CpuName == name, a.CpuTemp);
            cpu.Throws = false; cpu.Broken = false; a = Go(1);
            Is($"{who}: it comes back by itself", a.CpuTemp != null, a.CpuTemp);
            Go(120); opened = 0;
            cpu.Broken = true; a = Go(15);
            Is($"{who}: read for a while, then nothing any more: no old number, opened again once", a.CpuTemp == null && opened == 1 && a.CpuName == name, $"{a.CpuTemp} {opened}");
            Go(3600);
            Is($"{who}: it never gives up, about once a minute", opened is >= 58 and <= 66, $"{opened} in an hour");
            opened = 0; Go(36000);
            Is($"{who}: still at it ten hours later", opened is >= 590 and <= 601, opened);
            cpu.Broken = false; a = Go(1);
            Is($"{who}: back again", a.CpuTemp != null);
            opened = 0; now = 1000; r = new CpuReader(() => now); cpu = new FakeCpu(intel) { Broken = true }; Go(7200);
            Is($"{who}: where it never worked it goes on, too, every five minutes", opened is >= 26 and <= 30, $"{opened} in two hours");
            cpu.Broken = false; a = Go(1);
            Is($"{who}: and the first number that comes is shown at once", a.CpuTemp != null, a.CpuTemp);
        }
        File.WriteAllLines(Path.Combine(dir, "log.txt"), log);
        return log.Any(x => x.StartsWith("FAIL")) ? 1 : 0;
    }
}
