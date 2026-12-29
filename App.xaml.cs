using System.Diagnostics;
using System.IO;
using System.Runtime.InteropServices;
using System.Text;
using System.Windows;
using System.Windows.Interop;
using System.Windows.Media;
using System.Windows.Threading;
using Forms = System.Windows.Forms;
using Drawing = System.Drawing;

namespace Vitrio;

public partial class App : Application, IHudHost
{
    Mutex? _mutex;
    Mutex? _mutexBefore;
    Settings _settings = new();
    HardwareService? _hw;
    NetworkService? _net;
    EtwService _etw = new();
    OverlayWindow? _overlay;
    ControlPanel? _panel;
    Forms.NotifyIcon? _tray;
    DispatcherTimer? _timer;

    readonly Queue<Dictionary<int, (long Rx, long Tx)>> _netHistory = new();
    ForegroundInfo? _fg;
    string? _pingWarn, _fpsWarn;
    DateTime _pingWarnUntil, _fpsWarnUntil;
    int _lowFpsTicks;
    string? _status;
    DateTime _statusUntil;
    int _ticks;
    GameBoost? _boost;
    SessionTracker? _sessions;
    readonly SettingsLab _lab = new();
    string? _stutterWarn;
    DateTime _stutterWarnUntil;
    string? _lastWarning;
    DualNet? _dual;
    PhoneServer? _phone;
    RemoteTunnel? _tunnel;
    PlayLog? _play;
    DownloadWatcher? _downloads;
    readonly BatteryService _batteries = new();
    readonly HashSet<string> _batteryWarned = new();
    ReleaseInfo? _update;

    // Game server detection: which internet server the game exchanges the most packets with.
    readonly Queue<Dictionary<(System.Net.IPAddress Ip, bool Udp), long>> _endpointHistory = new();
    int _gamePid;
    GpuTuner? _gpu;
    /// <summary>Profile that was on before the game profile took over (-2 = the game profile isn't on).</summary>
    int _gpuBeforeGame = -2;
    DateTime _gpuOnCardCheck;
    DateTime _gpuPendingCheck;
    DateTime _gameSeen;
    System.Net.IPAddress? _gameServer;

    const int HK_MODE = 1, HK_DETAILS = 2, HK_GAME = 3, HK_LAYOUT = 4, HK_PANEL = 5, HK_LAB = 6, HK_AI = 7, HK_WALL = 8, HK_WALLNEXT = 9;

    // ---------- IHudHost ----------

    public Settings Settings => _settings;
    public HwSnapshot Hw => _docHw ?? _hw?.Latest ?? new HwSnapshot();
    public bool PawnIoInstalled => _hw?.PawnIoInstalled ?? true;
    public bool BoardSeen => _hw?.BoardSeen ?? false;
    public IReadOnlyList<BoardFan> BoardFans => _hw?.BoardFans ?? Array.Empty<BoardFan>();
    public string? BoardFanError => _hw?.FanError;
    public void IdentifyFan(string key) { if (!_testRun) _hw?.Identify(key); }
    public void BoardFansChanged() { if (!_testRun) _hw?.SetFanPlan(_settings.BoardFanControl, _settings.BoardFans); }
    readonly StressTest _stress = new();
    public StressTest Stress => _stress;
    Wallpapers? _walls;
    public Wallpapers Walls => _walls!;
    bool _wallKeys;
    public NetSnapshot Net => _docNet ?? _net?.Latest ?? new NetSnapshot();
    /// <summary>The last ten minutes, for the little lines on the home page.</summary>
    public Trend Trend { get; } = new();
    public GameBoost Boost => _boost!;
    public SessionTracker Sessions => _sessions!;
    public bool GameRunning => _gamePid != 0;
    public SettingsLab Lab => _lab;
    public DualNet Dual => _dual!;
    public PhoneServer Phone => _phone!;
    public RemoteTunnel Tunnel => _tunnel!;
    public PlayLog Play => _play!;
    public DownloadWatcher Downloads => _downloads!;
    public BatteryService Batteries => _batteries;
    public GpuTuner Gpu => _gpu ??= new GpuTuner { Watched = !_testRun };
    public ReleaseInfo? AvailableUpdate => _update;

    public bool SetDualNet(bool on)
    {
        bool ok = true;
        if (on) ok = _dual!.Start();
        else _dual!.Stop();
        _settings.DualNetEnabled = on && ok;
        _settings.Save();
        return ok;
    }

    public bool SetPhone(bool on)
    {
        bool ok = true;
        if (on) ok = _phone!.Start();
        else _phone!.Stop();
        _settings.PhoneEnabled = on && ok;
        _settings.Save();
        if (_settings.PhoneEnabled && _settings.PhoneRemote) StartTunnel();
        else _tunnel!.Stop();
        return ok;
    }

    bool _shutdownPending;
    bool _testRun;

    static void RunHidden(string exe, string args)
    {
        try { using var p = Process.Start(new ProcessStartInfo(exe, args) { CreateNoWindow = true, UseShellExecute = false }); p?.WaitForExit(5000); } catch { }
    }

    /// <summary>"Shut down when the downloads finish": on/off. Turning it off also cancels a shutdown already counting down.</summary>
    public string SetShutdownWhenDone(bool on)
    {
        _settings.ShutdownWhenDone = on;
        _settings.Save();
        if (!on && _shutdownPending) { RunHidden("shutdown", "/a"); _shutdownPending = false; return Tr("لغيت الإطفاء."); }
        return on ? Tr("تمام، الكمبيوتر رح ينطفي لما يخلص التحميل.") : Tr("ما رح ينطفي.");
    }

    public string? PauseDownload(string store) => _downloads!.Pause(store);
    public void ResumeDownload(string store) => _downloads!.Resume(store);

    /// <summary>Commands from the phone page (already PIN-checked). Called on the web server's thread.</summary>
    (bool, string) PhoneControl(string action, string? store) => Dispatcher.Invoke(() =>
    {
        switch (action)
        {
            case "pause" when store != null:
                return PauseDownload(store) is string err ? (false, err) : (true, Tf($"⏸ وقّفت تحميل {store} مؤقتاً."));
            case "resume" when store != null:
                ResumeDownload(store);
                return (true, Tf($"▶ رجع تحميل {store} يكمّل."));
            case "shutdownOn": return (true, SetShutdownWhenDone(true));
            case "shutdownOff": return (true, SetShutdownWhenDone(false));
            default: return (false, Tr("أمر مش معروف."));
        }
    });

    /// <summary>Reach the phone screen from outside the home (Cloudflare quick tunnel).</summary>
    public void SetPhoneRemote(bool on)
    {
        _settings.PhoneRemote = on;
        _settings.Save();
        if (on && _settings.PhoneEnabled) StartTunnel();
        else _tunnel!.Stop();
    }

    void StartTunnel()
    {
        // The link becomes reachable from the internet: make sure its secret part is long enough.
        if (_settings.PhoneToken.Length < 24) NewPhoneLink();
        _tunnel!.Start();
    }

    /// <summary>New secret token: every link handed out so far stops working.</summary>
    public void NewPhoneLink()
    {
        _settings.PhoneToken = Settings.NewToken();
        _settings.PhonePin = Settings.NewPin();
        _settings.Save();
        if (_phone!.Running) { _phone.Stop(); _phone.Start(); }
    }

    public async Task<ReleaseInfo?> CheckForUpdate()
    {
        try { _update = await Updater.Check(); }
        catch (Exception ex) { Log(ex); }
        return _update;
    }

    public async Task<string?> InstallUpdate(IProgress<double> progress)
    {
        if (_update == null) return Tr("ما في تحديث.");
        string? err;
        try { err = await Updater.Install(_update, progress); }
        catch (Exception ex) { Log(ex); return Updater.Say(ex); }
        if (err == null) ExitApp();
        return err;
    }

    /// <summary>What the phone page shows (called from the web server's thread; only reads immutable snapshots).</summary>
    object PhoneSnapshot()
    {
        var hw = Hw;
        var net = Net;
        var fg = _fg;
        bool game = fg is { IsGame: true };
        var fps = game ? _etw.GetFps(fg!.Pid) : default;
        var ping = net.Active(_settings);
        return new
        {
            game = game ? (string.IsNullOrWhiteSpace(fg!.Title) ? fg.ProcName : fg.Title) : null,
            fps = fps.Fps, frameMs = fps.FrameTimeMs, low1 = fps.Low1,
            fpsLow = fps.Fps is double f && _settings.FpsWarn > 0 && f < _settings.FpsWarn,
            gpuName = hw.GpuName, gpuTemp = hw.GpuTemp, gpuLoad = hw.GpuLoad, gpuPower = hw.GpuPower,
            cpuName = hw.CpuName, cpuTemp = hw.CpuTemp, cpuLoad = hw.CpuLoad, cpuPower = hw.CpuPower,
            ping = ping.Ms, pingApprox = ping.Approx, pingGame = ping.Game, pingHost = net.PingHost, pingWarn = _settings.PingWarnMs,
            jitter = ping.Jitter, loss = ping.LossPct, down = net.DownBps, up = net.UpBps, wifi = net.Wifi, vpn = net.Vpn != null,
            vramUsed = hw.VramUsedMB, vramTotal = hw.VramTotalMB, ramUsed = hw.RamUsedGB, ramTotal = hw.RamTotalGB,
            warning = _settings.AlertsOff ? null : _lastWarning,
            control = _settings.PhoneControl,
            shutdownWhenDone = _settings.ShutdownWhenDone || _shutdownPending,
            batteries = _settings.ShowBattery ? _batteries.Current.Select(b => new { name = b.Name, icon = b.Icon, text = b.Text, approx = b.Approx, charging = b.Charging, asleep = b.Asleep }) : null,
            downloads = _downloads?.Current.Select(d => new
            {
                store = d.Store, title = d.Title, pct = d.Pct, done = d.Done, total = d.Total, bps = d.Bps, state = d.State, paused = d.Paused,
                eta = d.Eta is TimeSpan t ? DownloadWatcher.Eta(t) : null,
            }),
            play = _play?.Summarize() is { } pl ? new
            {
                buckets = pl.Buckets.Select(b => new { label = b.Label, minutes = Math.Round(b.Minutes, 1), top = b.TopGame }),
                session = Math.Round(pl.SessionMinutes, 1), live = pl.SessionLive, sessionGame = pl.SessionGame,
            } : null,
        };
    }

    /// <summary>Start A / start B / cancel — from the hotkey or the Lab page.</summary>
    public string LabToggle()
    {
        string game = _fg is { IsGame: true } fg ? (string.IsNullOrWhiteSpace(fg.Title) ? fg.ProcName : fg.Title) : "";
        var msg = _lab.Toggle(_gamePid, game);
        _panel?.RefreshLab();
        return msg;
    }
    public List<CheckResult> RunSystemCheck() => SystemCheck.Run(_settings, Net, PawnIoInstalled, Can());

    Abilities Can()
    {
        var (server, lights) = (ControlPanel.TestLights ?? WelcomeLight.Look)();
        return new(Hw.GpuName, Gpu.Available, Gpu.CanPower, Gpu.CanCore || Gpu.CanMem, Gpu.Fans > 0, PawnIoInstalled, Drivers.Ask().Laptop, BoardSeen ? BoardFans.Count(x => x.Controllable) : null, server, lights.Count);
    }

    public void ShowReport(SessionStats s)
    {
        var w = new SessionReportWindow(s, _sessions?.Previous(s), _settings);
        w.Show();
        w.Activate();
    }

    public void SettingsChanged(bool rebuildLook)
    {
        _settings.Save();
        if (rebuildLook) _overlay?.ApplyLook(_settings);
        Tick();
    }

    // ---------- Startup ----------

    protected override void OnStartup(StartupEventArgs e)
    {
        base.OnStartup(e);
        // Dates and numbers are always shown in the formats written in the code (Gregorian, "1.5"), whatever
        // regional settings Windows has (an Arabic region could otherwise switch dates to the Hijri calendar).
        System.Globalization.CultureInfo.DefaultThreadCurrentCulture = System.Globalization.CultureInfo.InvariantCulture;
        System.Globalization.CultureInfo.CurrentCulture = System.Globalization.CultureInfo.InvariantCulture;
        int wp = Array.IndexOf(e.Args, "--wait-pid");
        if (wp >= 0 && wp + 1 < e.Args.Length && int.TryParse(e.Args[wp + 1], out int oldPid))
            try { using var old = Process.GetProcessById(oldPid); old.WaitForExit(15000); } catch { }

        string[] testModes = { "--eyetest", "--handtest", "--drivertest", "--behindtest", "--smoothtest", "--shots", "--nettest", "--boosttest", "--dualtest", "--phonetest", "--updatetest", "--dltest", "--remotetest", "--ctltest", "--battest", "--welcometest", "--widgetshots", "--panelshots", "--stresstest", "--scantest", "--aitest", "--chattest", "--themetest", "--backuptest", "--wallbench", "--walltest", "--walllive", "--walljobs", "--wallmake", "--greettest", "--greetlive", "--filmtest", "--wallfilm", "--glasstest", "--docshots", "--praytest", "--reporttest", "--buddytest", "--booktest", "--maptest" };
        string? testMode = e.Args.FirstOrDefault(testModes.Contains);
        bool testRun = testMode != null;
        _testRun = testRun;
        if (testRun) GlassBehind.Only = new(); // a test never looks at the user's windows
        else Pace.Set(false);
        if (testRun) EtwService.SessionName = "Vitrio-Test" + testMode + Environment.GetEnvironmentVariable("VITRIO_SIDE");   // different tests may run side by side
        _mutex = new Mutex(true, testRun ? @"Global\Vitrio_Test" + testMode + Environment.GetEnvironmentVariable("VITRIO_SIDE") : @"Global\Vitrio_SingleInstance", out bool first);
        if (!testRun && first) _mutexBefore = new Mutex(true, Renamed.SingleBefore, out first); // a copy up to 3.3 counts, too
        if (!first)
        {
            // Already running: ask the running copy to open its window.
            foreach (var name in new[] { @"Global\Vitrio_Show", Renamed.ShowBefore })
                try { using var ev = EventWaitHandle.OpenExisting(name); ev.Set(); } catch { }
            Shutdown();
            return;
        }

        DispatcherUnhandledException += (_, ex) => { Log(ex.Exception); ex.Handled = true; };
        AppDomain.CurrentDomain.UnhandledException += (_, ex) => Log(ex.ExceptionObject as Exception);

        // Updates are installed by renaming the running exe aside; clean those copies up.
        foreach (var leftover in new[] { "Vitrio.old.exe", Renamed.Was + ".old.exe", Renamed.Was + ".prev.exe" })
            try { File.Delete(Path.Combine(AppContext.BaseDirectory, leftover)); } catch { }

        if (!testRun) Renamed.MoveFolders();
        if (!testRun) RestoreNote = Backup.ApplyPending(Settings.Dir); // before anything reads those files
        _settings = testMode == "--docshots" ? DocSettings() : Settings.Load();
        if (!testRun && Renamed.Follow(_settings)) _settings.Save();
        PrayerTimes.Use(_settings.Prayer ??= new());
        ApplyTheme();
        if (!testRun)
        {
            FanGuard.Begin();                   // fans a crash left as we had set them, before we touch any
            GameBoost.ResumeLeftovers();        // in case we were closed while apps were frozen
            DownloadWatcher.ResumeLeftovers();  // …or while a store download was paused
            if (_settings.WelcomeLight) StartWelcomeLight();
            StartGpuProfile();
        }
        _boost = new GameBoost(_settings);
        if (testMode == "--drivertest") HardwareService.DriverThere = () => false;
        _hw = new HardwareService();
        BoardFansChanged();
        _net = new NetworkService(_settings);
        _etw.Start();
        _sessions = new SessionTracker(_settings, _etw);
        DualNet.RestoreSaved(_settings); // if we didn't exit cleanly, put Windows' proxy settings back first
        _dual = new DualNet(_settings);
        _phone = new PhoneServer(_settings, PhoneSnapshot, PhoneControl);
        _tunnel = new RemoteTunnel(_settings);
        _tunnel.Changed += () => Dispatcher.BeginInvoke(() => _panel?.UpdatePhone());
        _play = new PlayLog(_settings, _sessions.History);
        _downloads = new DownloadWatcher(_settings);
        _downloads.Finished += (store, title) =>
        {
            if (_settings.ShutdownWhenDone && !_downloads.Current.Any(d => d.Store != store && !d.Paused))
            {
                // Everything is down: shut the PC off (2 minutes' notice, "shutdown /a" or the phone cancels it).
                _settings.ShutdownWhenDone = false;
                _settings.Save();
                _shutdownPending = true;
                RunHidden("shutdown", Tr("/s /t 120 /c \"Vitrio: خلص التحميل، الجهاز رح ينطفي بعد دقيقتين. للإلغاء: shutdown /a\""));
                Balloon(Tr("⏻ خلص التحميل"), Tr("الجهاز رح ينطفي بعد دقيقتين."), () => OpenPanel());
                return;
            }
            if (_settings.AlertsOff || !_settings.DownloadDoneAlert) return;
            Balloon(Tr("⬇ خلص التحميل"), title != null ? Tf($"{title} خلص تحميلها على {store}.") : Tf($"التحميل على {store} خلص (أو وقف)."), () => OpenPanel());
        };

        _walls = new Wallpapers(_settings, a => Dispatcher.BeginInvoke(a)) { Quiet = testRun };

        _overlay = new OverlayWindow();
        _overlay.ApplyLook(_settings);
        HwndSource.FromHwnd(_overlay.Handle).AddHook(WndProc);
        uint mods = Native.MOD_CONTROL | Native.MOD_SHIFT | Native.MOD_NOREPEAT;
        Native.RegisterHotKey(_overlay.Handle, HK_MODE, mods, 0x4F);    // O
        Native.RegisterHotKey(_overlay.Handle, HK_DETAILS, mods, 0x44); // D
        Native.RegisterHotKey(_overlay.Handle, HK_GAME, mods, 0x47);    // G
        Native.RegisterHotKey(_overlay.Handle, HK_LAYOUT, mods, 0x4C);  // L
        Native.RegisterHotKey(_overlay.Handle, HK_PANEL, mods, 0x48);   // H
        Native.RegisterHotKey(_overlay.Handle, HK_LAB, mods, 0x42);     // B — settings lab
        AskShortcut();

        SetupTray();
        if (!testRun) ListenForShowRequests();
        if (!testRun)
        {
            RegisterPowerSettingNotification(_overlay.Handle, DisplayState, 0);
            Microsoft.Win32.SystemEvents.SessionSwitch += (_, x) =>
            {
                if (x.Reason == Microsoft.Win32.SessionSwitchReason.SessionLock) _walls.Locked(true);
                else if (x.Reason == Microsoft.Win32.SessionSwitchReason.SessionUnlock) _walls.Locked(false);
            };
            _walls.Begin();
        }

        // Normal priority: at Background priority a busy dispatcher can starve the timer and freeze the HUD.
        _timer = new DispatcherTimer(DispatcherPriority.Normal) { Interval = TimeSpan.FromSeconds(1) };
        StartWatchdog();
        _timer.Tick += (_, _) => Tick();
        _timer.Start();

        int pt = Array.IndexOf(e.Args, "--phonetest");
        if (pt >= 0 && pt + 1 < e.Args.Length && int.TryParse(e.Args[pt + 1], out int phoneSecs))
        {
            // Serve the phone page for a while (to check it in a browser), then exit.
            _settings.PhoneToken = Settings.NewToken(); // in memory only: the installed copy may be serving the real one
            _phone!.Start();
            File.WriteAllText(Path.Combine(Path.GetTempPath(), "vitrio-phone-url.txt"), $"http://localhost:{_settings.PhonePort}/{_settings.PhoneToken}/");
            var stop = new DispatcherTimer { Interval = TimeSpan.FromSeconds(phoneSecs) };
            stop.Tick += (_, _) => { stop.Stop(); ExitApp(); };
            stop.Start();
            return;
        }

        int bat = Array.IndexOf(e.Args, "--battest");
        if (bat >= 0 && bat + 1 < e.Args.Length)
        {
            string dir = e.Args[bat + 1];
            Directory.CreateDirectory(dir);
            _ = Task.Run(async () =>
            {
                var log = new StringBuilder();
                for (int i = 0; i < 15; i++)
                {
                    await Task.Delay(1000);
                    log.AppendLine($"{DateTime.Now:HH:mm:ss} " + string.Join(" | ", _batteries.Current.Select(b => $"{b.Icon} {b.Name} [{b.Kind}/{b.Source}] {b.Text} approx={b.Approx} asleep={b.Asleep}")));
                }
                File.WriteAllText(Path.Combine(dir, "battest.txt"), log.ToString());
                await Dispatcher.InvokeAsync(ExitApp);
            });
            return;
        }
        int wl = Array.IndexOf(e.Args, "--welcometest");
        if (wl >= 0 && wl + 1 < e.Args.Length)
        {
            string file = e.Args[wl + 1];
            _ = Task.Run(async () =>
            {
                File.WriteAllText(file, WelcomeLight.Play(false));
                await Dispatcher.InvokeAsync(ExitApp);
            });
            return;
        }
        int st = Array.IndexOf(e.Args, "--stresstest");
        if (st >= 0 && st + 2 < e.Args.Length && int.TryParse(e.Args[st + 1], out int stressSecs))
        {
            string file = e.Args[st + 2];
            _ = Task.Run(async () =>
            {
                var log = new StringBuilder();
                using var test = new StressTest();
                test.Start(TimeSpan.FromSeconds(stressSecs), true, e.Args.Contains("--cpu"), e.Args.Contains("--heavy"));
                while (test.Running)
                {
                    await Task.Delay(1000);
                    var h = _hw!.Latest;
                    log.AppendLine($"{DateTime.Now:HH:mm:ss} {test.Status} passes={test.Passes} errors={test.Errors} cpu={test.CpuLoops} gpuLoad={h.GpuLoad} gpuTemp={h.GpuTemp} gpuW={h.GpuPower} clock={h.GpuClock} mem={h.GpuMemClock} cpuLoad={h.CpuLoad}");
                }
                log.AppendLine("adapter=" + test.AdapterName);
                log.AppendLine("final: " + test.Status);
                File.WriteAllText(file, log.ToString());
                await Dispatcher.InvokeAsync(ExitApp);
            });
            return;
        }
        int sc = Array.IndexOf(e.Args, "--scantest");
        if (sc >= 0 && sc + 1 < e.Args.Length)
        {
            string file = e.Args[sc + 1];
            _ = Task.Run(async () =>
            {
                var log = new StringBuilder();
                try
                {
                    foreach (var g in GameLibrary.Scan(_settings)) log.AppendLine($"{g.Source} | {g.Name} | {g.Id} | exe={g.Exe} | dir={g.Dir} | cover={g.Cover} | icon={g.Icon}");
                    log.AppendLine("--- startup");
                    foreach (var it in StartupApps.List()) log.AppendLine($"{it.Where} | {it.Name} | on={it.Enabled} | broken={it.Broken} | {it.Command}");
                    await Task.Delay(4000);
                    log.AppendLine("--- board fans");
                    foreach (var f in _hw!.BoardFans) log.AppendLine($"{f.Key} | {f.Name} | rpm={f.Rpm} | pct={f.Pct} | ctl={f.Controllable}");
                    log.AppendLine("board=" + _hw.BoardName + " sio=" + _hw.SuperIoName + " fanErr=" + _hw.FanError);
                }
                catch (Exception ex) { log.AppendLine(ex.ToString()); }
                File.WriteAllText(file, log.ToString());
                await Dispatcher.InvokeAsync(ExitApp);
            });
            return;
        }
        int ps = Array.IndexOf(e.Args, "--panelshots");
        if (ps >= 0 && ps + 2 < e.Args.Length)
        {
            // Just the panel pages, off screen; no HUD, nothing changed on the PC.
            _timer.Stop();
            string dir = e.Args[ps + 1];
            Directory.CreateDirectory(dir);
            Settings.NoSave = true;
            if (e.Args.Contains("--light")) { _settings.Theme = "light"; ApplyTheme(); }
            if (e.Args.Contains("--cpu")) RenderOptions.ProcessRenderMode = RenderMode.SoftwareOnly;
            if (Environment.GetEnvironmentVariable("VITRIO_DEMOWALL") is { Length: > 0 } dw) _settings.Wall = System.Text.Json.JsonSerializer.Deserialize<WallSettings>(File.ReadAllText(dw))!.Clean();
            if (Array.IndexOf(e.Args, "--theme") is > 0 and var th && th + 1 < e.Args.Length)
            {
                // Accent=#22C55E,Bg=#101010 — or "tint" at the end, for the rest to follow the main colour
                MyColors.Clear();
                foreach (var kv in e.Args[th + 1].Split(',')) { if (kv == "tint") TintFromAccent(); else if (kv == "demo") { _settings.MyThemes = new() { new() { Name = "أخضر الليل", Dark = Tint("#22C55E", true) }, new() { Name = "ثيم أبو مجد", Dark = Tint("#E11D48", true), Light = Tint("#BE123C", false) } }; _settings.ThemeUndo = new() { Dark = new() { ["Bg"] = "#101820" } }; } else SetThemeColor(kv.Split('=')[0], kv.Split('=')[1], false); }
                ApplyTheme();
            }
            var panel = new ControlPanel(this) { Left = -4000, Top = 40, ShowActivated = false };
            if (Environment.GetEnvironmentVariable("VITRIO_DEMOLOAD") is { Length: > 0 } dl) BookPack.Loading = new(Path.Combine(GameBook.Root, dl), 12_400_000, 28_900_000);
            if (Environment.GetEnvironmentVariable("VITRIO_LIVEPIC")?.Split('|') is { Length: 2 } lp) panel.LiveDemo(lp[0], lp[1]);
            if (e.Args.Contains("--engine")) _ = panel.EngineDemo();
            panel.Show();
            if (e.Args.Contains("--update")) _ = CheckForUpdate().ContinueWith(_ => Dispatcher.Invoke(panel.RefreshUpdate));
            var pages = e.Args[ps + 2].Split(',');
            if (pages.Contains("assistwin"))
            {
                byte[]? shot = null; // no real screen in screenshots
                var aw = new AssistantWindow(_settings, () => { }, IntPtr.Zero, "ELDEN RING NIGHTREIGN", "nightreign.exe", AiChats.Load(Environment.GetEnvironmentVariable("VITRIO_DEMOGAME") ?? "", ""), shot, false, () => { }) { Left = -3000 };
                aw.Show();
                List<FrameworkElement> extra = new();
                if (Environment.GetEnvironmentVariable("VITRIO_DEMOIMG") is { Length: > 0 } demo)
                    extra = aw.DemoMarks(File.ReadAllBytes(demo), "روح على العلامة الصفرا المضيئة:\n- امشِ شرقاً عالجسر الخشبي.\nMARK: [462, 565, 513, 600] مؤشر المهمة الرئيسية\nMARK?: [572, 349, 610, 366] باب مقفل\nMAR");
                else if (Environment.GetEnvironmentVariable("VITRIO_DEMOGAME") == null) aw.Demo();
                var at2 = new DispatcherTimer { Interval = TimeSpan.FromSeconds(2) };
                at2.Tick += (_, _) => { at2.Stop(); SaveElementPng((FrameworkElement)aw.Content, Path.Combine(dir, "assistwin.png")); for (int k = 0; k < extra.Count; k++) SaveElementPng(extra[k], Path.Combine(dir, $"assist-extra{k}.png")); aw.Close(); if (pages.Length == 1) { panel.Close(); ExitApp(); } };
                at2.Start();
                if (pages.Length == 1) return;
                pages = pages.Where(x => x != "assistwin").ToArray();
            }
            int i = 0;
            var t = new DispatcherTimer { Interval = TimeSpan.FromSeconds(2.5) };
            t.Tick += (_, _) =>
            {
                try
                {
                    if (i > 0) SaveElementPng(pages[i - 1] switch { "gpu" or "gpu0" => panel.PageGpu, "widgets" => panel.PageWidgets, "library" => panel.PageLibrary, "board" => panel.PageBoard, "tools" => panel.PageTools,
                        "home" => panel, "assist" => panel, "saves" => panel, "clean" => panel, "light" => panel, "general" => panel, "wall" => panel, "boost" => panel, "full" => panel,
                        var p when p.EndsWith("-all") => (FrameworkElement)panel.FindName("Page" + char.ToUpper(p[0]) + p[1..^4]), _ => panel.PageLook }, Path.Combine(dir, $"page-{pages[i - 1]}.png"));
                    if (i < pages.Length)
                    {
                        if (pages[i] == "gpu0") { _settings.GpuSelected = 0; panel.ShowPage("apps"); }
                        panel.ShowPage(pages[i] switch { "gpu0" => "gpu", var x => x.Replace("-all", "") }); i++; return;
                    }
                }
                catch (Exception ex) { File.WriteAllText(Path.Combine(dir, "error.txt"), ex.ToString()); }
                t.Stop();
                panel.Close();
                ExitApp();
            };
            t.Start();
            return;
        }
        int gt = Array.FindIndex(e.Args, a => a is "--greettest" or "--greetlive");
        if (gt >= 0 && gt + 1 < e.Args.Length) { _timer.Stop(); Settings.NoSave = true; _ = GreetTest(e.Args[gt + 1], e.Args[gt] == "--greetlive"); return; }
        int pr = Array.IndexOf(e.Args, "--praytest");
        if (pr >= 0 && pr + 1 < e.Args.Length) { _timer.Stop(); Settings.NoSave = true; _ = PrayerTest(e.Args[pr + 1]); return; }
        int rpt = Array.IndexOf(e.Args, "--reporttest");
        if (rpt >= 0 && rpt + 1 < e.Args.Length) { _timer.Stop(); Settings.NoSave = true; _ = ReportTest(e.Args[rpt + 1]); return; }
        int bh = Array.IndexOf(e.Args, "--behindtest");
        if (bh >= 0 && bh + 1 < e.Args.Length) { _timer.Stop(); Settings.NoSave = true; _ = BehindTest(e.Args[bh + 1]); return; }
        int drv = Array.IndexOf(e.Args, "--drivertest");
        if (drv >= 0 && drv + 1 < e.Args.Length) { _timer.Stop(); Settings.NoSave = true; _ = DriverTest(e.Args[drv + 1]); return; }
        int sm = Array.IndexOf(e.Args, "--smoothtest");
        if (sm >= 0 && sm + 1 < e.Args.Length) { _timer.Stop(); Settings.NoSave = true; _ = SmoothTest(e.Args[sm + 1]); return; }
        int gl = Array.IndexOf(e.Args, "--glasstest");
        if (gl >= 0 && gl + 1 < e.Args.Length) { _timer.Stop(); Settings.NoSave = true; _ = GlassTest(e.Args[gl + 1], (e.Args.ElementAtOrDefault(gl + 2) ?? "home").Split(',')); return; }
        int ds = Array.IndexOf(e.Args, "--docshots");
        if (ds >= 0 && ds + 1 < e.Args.Length) { _timer.Stop(); _ = DocShots(e.Args[ds + 1]); return; }
        int ft = Array.IndexOf(e.Args, "--filmtest");
        if (ft >= 0 && ft + 1 < e.Args.Length) { _timer.Stop(); Settings.NoSave = true; _ = FilmTest(e.Args[ft + 1], e.Args.Skip(ft + 2).ToArray()); return; }
        int wf = Array.IndexOf(e.Args, "--wallfilm");
        if (wf >= 0 && wf + 3 < e.Args.Length) { _timer.Stop(); Settings.NoSave = true; WallFilms(e.Args[wf + 1], e.Args[wf + 2], e.Args[wf + 3], e.Args.ElementAtOrDefault(wf + 4)); return; }
        int wt = Array.IndexOf(e.Args, "--walltest");
        if (wt >= 0 && wt + 1 < e.Args.Length)
        {
            _timer.Stop();
            Settings.NoSave = true;
            WallTest(e.Args[wt + 1]);
            ExitApp();
            return;
        }
        int makes = Array.IndexOf(e.Args, "--wallmake");
        if (makes >= 0 && makes + 2 < e.Args.Length)
        {
            _timer.Stop();
            Settings.NoSave = true;
            WallMakes(e.Args[makes + 1], e.Args[(makes + 2)..]);
            return;
        }
        int live = Array.FindIndex(e.Args, a => a is "--walllive" or "--walljobs");
        if (live >= 0 && live + 2 < e.Args.Length)
        {
            _timer.Stop();
            Settings.NoSave = true;
            if (e.Args[live] == "--walllive") WallLive(e.Args[live + 1], e.Args[live + 2]); else WallJobs(e.Args[live + 1], e.Args[live + 2]);
            return;
        }
        int wb = Array.IndexOf(e.Args, "--wallbench");
        if (wb >= 0 && wb + 3 < e.Args.Length)
        {
            // --wallbench <out> <seconds> <video…>: what every card in this PC gets through. Nothing is shown.
            _timer.Stop();
            _ = Task.Run(() =>
            {
                using (var log = new StreamWriter(e.Args[wb + 1]) { AutoFlush = true })
                {
                    foreach (var g in Dx.Gpus()) log.WriteLine($"{g}  screen={(Dx.LuidOf(Native.MonitorFromWindow(IntPtr.Zero, 1)) == g.Luid)}");
                    foreach (var file in e.Args[(wb + 3)..])
                    {
                        try { log.WriteLine(Path.GetFileName(file) + "  " + VideoFile.Read(file)); } catch (Exception ex) { log.WriteLine(Path.GetFileName(file) + "  " + ex.Message); continue; }
                        foreach (var g in Dx.Gpus())
                            try { var (fps, hw) = VideoFile.Measure(file, g.Luid, 2560, 1440, double.Parse(e.Args[wb + 2], System.Globalization.CultureInfo.InvariantCulture)); log.WriteLine($"    {g.Name}: {fps:0} fps {(hw ? "card" : "PROCESSOR")}"); }
                            catch (Exception ex) { log.WriteLine($"    {g.Name}: {ex.GetType().Name} {ex.Message} 0x{ex.HResult:X8}"); }
                    }
                }
                Dispatcher.Invoke(ExitApp);
            });
            return;
        }
        int bkt = Array.IndexOf(e.Args, "--backuptest");
        if (bkt >= 0 && bkt + 1 < e.Args.Length) { _timer.Stop(); BackupTest(e.Args[bkt + 1]); ExitApp(); return; }
        int tt = Array.IndexOf(e.Args, "--themetest");
        if (tt >= 0 && tt + 1 < e.Args.Length) { _timer.Stop(); _ = ThemeTest(e.Args[tt + 1]); return; }
        int ws = Array.IndexOf(e.Args, "--widgetshots");
        if (ws >= 0 && ws + 1 < e.Args.Length)
        {
            string dir = e.Args[ws + 1];
            Directory.CreateDirectory(dir);
            var hw = new HwSnapshot { GpuName = "RTX 5070", CpuName = "Ryzen 5 9600X", GpuTemp = 64, GpuLoad = 97, CpuTemp = 71, CpuLoad = 38,
                RamUsedGB = 14.2, RamTotalGB = 32, RamLoad = 44, VramUsedMB = 9300, VramTotalMB = 12227, GpuFanRpm = 1650, GpuFanPct = 52, GpuPower = 221 };
            var net = new NetSnapshot { PingMs = 38, DownBps = 9.4e6, UpBps = 310e3, Jitter = 3, Wifi = true, Vpn = "ProtonVPN",
                Recent = Enumerable.Range(0, 40).Select(i => (double?)(34 + 8 * Math.Sin(i / 3.0) + (i == 27 ? 60 : 0))).ToList() };
            var bats = new[] { new BatteryInfo("Attack Shark X11", "mouse", 82, null, false, false, "x"), new BatteryInfo("GameSir G7 Pro", "pad", 24, null, false, false, "x"), new BatteryInfo("L90", "headset", null, "متوسطة", true, false, "x") };
            WidgetShots(dir, new WidgetData(hw, net, bats, new DownloadInfo("Steam", "Battlefield 6", 12e6, 45_000_000_000, 100_000_000_000, null, "Downloading", false)));
            ExitApp();
            return;
        }
        int ctl = Array.IndexOf(e.Args, "--ctltest");
        if (ctl >= 0 && ctl + 1 < e.Args.Length) { ControlTest(e.Args[ctl + 1]); return; }

        int dlt = Array.IndexOf(e.Args, "--dltest");
        if (dlt >= 0 && dlt + 1 < e.Args.Length) { DownloadTest(e.Args[dlt + 1]); return; }

        int rt = Array.IndexOf(e.Args, "--remotetest");
        if (rt >= 0 && rt + 2 < e.Args.Length && int.TryParse(e.Args[rt + 2], out int remoteSecs)) { RemoteTest(e.Args[rt + 1], remoteSecs); return; }

        int ut = Array.IndexOf(e.Args, "--updatetest");
        if (ut >= 0 && ut + 1 < e.Args.Length)
        {
            // Fetch the latest release, download it and verify it — without installing anything.
            string outFile = Path.Combine(e.Args[ut + 1], "updatetest.txt");
            _ = Task.Run(async () =>
            {
                var log = new StringBuilder($"current {Updater.Current}" + Environment.NewLine);
                try
                {
                    if (ut + 3 < e.Args.Length) // a file from any address, to see a broken download go on
                    {
                        string got = Path.Combine(e.Args[ut + 1], "fetched.bin");
                        log.AppendLine("fetched, breaks: " + await Updater.Fetch(e.Args[ut + 2], long.Parse(e.Args[ut + 3]), got, new Progress<double>()));
                        log.AppendLine("sha256 " + Convert.ToHexString(System.Security.Cryptography.SHA256.HashData(File.ReadAllBytes(got))).ToLowerInvariant());
                        return;
                    }
                    var r = await Updater.Check(evenIfNotNewer: true);
                    log.AppendLine(r == null ? "no exe in latest release" : $"latest {r.Tag} size {r.Size} sha256 {r.Sha256 ?? "(none)"} {r.AssetUrl}");
                    log.AppendLine("newer than this copy: " + (await Updater.Check() != null));
                    if (r != null) log.AppendLine("download+verify: " + (await Updater.Install(r, new Progress<double>(), downloadOnly: true) ?? "OK"));
                }
                catch (Exception ex) { log.AppendLine("error: " + ex.Message); }
                finally
                {
                    File.WriteAllText(outFile, log.ToString());
                    await Dispatcher.InvokeAsync(ExitApp);
                }
            });
            return;
        }

        int dt = Array.IndexOf(e.Args, "--dualtest");
        if (dt >= 0 && dt + 1 < e.Args.Length) { DualTest(e.Args[dt + 1], dt + 2 < e.Args.Length && int.TryParse(e.Args[dt + 2], out var secs) ? secs : 60); return; }

        int ch = Array.IndexOf(e.Args, "--chattest");
        if (ch >= 0 && ch + 6 < e.Args.Length) { ChatTest(e.Args[ch + 1], e.Args[ch + 2], e.Args[ch + 3], e.Args[ch + 4], e.Args[ch + 5], e.Args[ch + 6]); return; }
        int hand = Array.IndexOf(e.Args, "--handtest");
        if (hand >= 0 && hand + 1 < e.Args.Length) { _timer.Stop(); Settings.NoSave = true; _ = HandTest(e.Args[hand + 1]); return; }
        int eye = Array.IndexOf(e.Args, "--eyetest");
        if (eye >= 0 && eye + 2 < e.Args.Length) { _timer.Stop(); Settings.NoSave = true; EyeTest(e.Args[eye + 1], e.Args.Skip(eye + 2).ToArray()); return; }
        int bdt = Array.IndexOf(e.Args, "--buddytest");
        if (bdt >= 0 && bdt + 1 < e.Args.Length) { _timer.Stop(); Settings.NoSave = true; _ = BuddyTest(e.Args[bdt + 1]); return; }
        int book = Array.IndexOf(e.Args, "--booktest");
        if (book >= 0 && book + 4 < e.Args.Length) { _timer.Stop(); Settings.NoSave = true; _ = BookTest(e.Args[book + 1], e.Args[book + 2], int.Parse(e.Args[book + 3]), int.Parse(e.Args[book + 4]), e.Args.Skip(book + 5).ToArray()); return; }
        int mpt = Array.IndexOf(e.Args, "--maptest");
        if (mpt >= 0 && mpt + 2 < e.Args.Length) { _timer.Stop(); Settings.NoSave = true; _ = MapTest(e.Args[mpt + 1], e.Args[mpt + 2], e.Args.Skip(mpt + 3).ToArray()); return; }
        int at = Array.IndexOf(e.Args, "--aitest");
        if (at >= 0 && at + 3 < e.Args.Length) { AiTest(e.Args[at + 1], e.Args[at + 2], e.Args[at + 3], at + 4 < e.Args.Length ? e.Args[at + 4] : null); return; }
        int bt = Array.IndexOf(e.Args, "--boosttest");
        if (bt >= 0 && bt + 1 < e.Args.Length) { BoostTest(e.Args[bt + 1]); return; }

        int nt = Array.IndexOf(e.Args, "--nettest");
        if (nt >= 0 && nt + 1 < e.Args.Length) { NetTest(e.Args[nt + 1]); return; }

        int shots = Array.IndexOf(e.Args, "--shots");
        if (shots >= 0 && shots + 1 < e.Args.Length) { Screenshots(e.Args[shots + 1]); return; }

        RepairStartupTask();
        _ = Task.Delay(20_000).ContinueWith(_ =>
        {
            try { Renamed.Finish(Environment.ProcessPath ?? "", Renamed.Folders, Renamed.Pinned, StartsWithWindows); Updater.Tidy(); Installed.TellWindows(); }
            catch (Exception ex) { Log(ex); }
        });
        if (_settings.DualNetEnabled && !_dual.Start()) { _settings.DualNetEnabled = false; _settings.Save(); }
        if (_settings.PhoneEnabled && _phone.Start() && _settings.PhoneRemote) StartTunnel();
        _ = BackgroundChecks(e.Args.Contains("--updated"));
        bool silent = e.Args.Contains("--tray");
        if (_settings.FirstRun)
        {
            _settings.FirstRun = false;
            _settings.Save();
            OpenPanel();
        }
        else if (!silent || RestoreNote != null) OpenPanel(RestoreNote != null || e.Args.Contains("--general") ? "general" : null);
    }

    // ---------- Backup of Vitrio's own files ----------

    /// <summary>What came of a restore at this start, for the page to show.</summary>
    public string? RestoreNote { get; private set; }

    public Task BackupTo(string file)
    {
        _settings.Save();
        string board = _hw.BoardName ?? "", gpu = Hw.GpuName;
        return Task.Run(() => Backup.Create(file, Settings.Dir, board, gpu));
    }

    public bool SameHardware(BackupInfo info) => info.Board != "" && info.Gpu is not ("" or "GPU") && info.Board == _hw.BoardName && info.Gpu == Hw.GpuName;

    /// <summary>Restarts Vitrio, which puts the backup in place first.</summary>
    public void RestoreFrom(string file, bool sameHardware)
    {
        _settings.Save();
        Backup.Stage(file, Settings.Dir, sameHardware);
        System.Diagnostics.Process.Start(new System.Diagnostics.ProcessStartInfo(Environment.ProcessPath!, $"--wait-pid {Environment.ProcessId}") { UseShellExecute = true })?.Dispose();
        ExitApp();
    }

    /// <summary>Every text is made while the program starts, so another language means starting again, on the page where it was chosen.</summary>
    public void SetLanguage(string id)
    {
        if (id == Code || Settings.NoSave) return;
        _settings.Language = id;
        _settings.Save();
        System.Diagnostics.Process.Start(new System.Diagnostics.ProcessStartInfo(Environment.ProcessPath!, $"--wait-pid {Environment.ProcessId} --general") { UseShellExecute = true })?.Dispose();
        ExitApp();
    }

    void ListenForShowRequests()
    {
        try
        {
            var quit = new EventWaitHandle(false, EventResetMode.AutoReset, Installed.QuitEvent);
            new Thread(() => { quit.WaitOne(); Dispatcher.BeginInvoke(ExitApp); }) { IsBackground = true }.Start();
        }
        catch (Exception ex) { Log(ex); } // then the setup asks the user to close the program
        EventWaitHandle[] ev;
        try { ev = new[] { @"Global\Vitrio_Show", Renamed.ShowBefore }.Select(n => new EventWaitHandle(false, EventResetMode.AutoReset, n)).ToArray(); }
        catch (Exception ex) { Log(ex); return; } // only means a second launch can't pop this window open
        var t = new Thread(() =>
        {
            while (WaitHandle.WaitAny(ev) >= 0) Dispatcher.BeginInvoke(() => OpenPanel());
        }) { IsBackground = true };
        t.Start();
    }

    // ---------- Main loop ----------

    DateTime _lastTick = DateTime.UtcNow;
    string _tickStep = "";

    /// <summary>If the 1-second update ever stops, log where it got stuck and kick it again.</summary>
    void StartWatchdog()
    {
        var t = new Thread(() =>
        {
            DateTime lastReport = default;
            while (true)
            {
                Thread.Sleep(2000);
                var stalled = DateTime.UtcNow - _lastTick;
                if (stalled.TotalSeconds < 6 || _timer?.IsEnabled != true) continue;
                if ((DateTime.UtcNow - lastReport).TotalSeconds > 60)
                {
                    lastReport = DateTime.UtcNow;
                    Log(new Exception($"HUD update stalled for {stalled.TotalSeconds:0}s (last step: {_tickStep})"));
                }
                Dispatcher.BeginInvoke(DispatcherPriority.Send, () => { _timer?.Stop(); _timer?.Start(); Tick(); });
            }
        }) { IsBackground = true, Name = "Watchdog" };
        t.Start();
    }

    void Tick()
    {
        if (_overlay == null || _hw == null || _net == null) return;
        _lastTick = DateTime.UtcNow;
        var sw = System.Diagnostics.Stopwatch.StartNew();
        _stepLog.Clear();
        _stepWatch.Restart();
        _tickStep = "start";
        try { TickCore(); ShowTrayLevel(); if (!_testRun) Pace.Set(GameRunning && _panel == null && _assistant == null); }
        finally
        {
            Step("end");
            if (sw.ElapsedMilliseconds > 1500) Log(new Exception($"slow HUD update: {sw.ElapsedMilliseconds} ms — {_stepLog}"));
        }
    }

    readonly System.Diagnostics.Stopwatch _stepWatch = new();
    readonly StringBuilder _stepLog = new();

    /// <summary>Marks the start of the next part of the update and remembers how long the previous part took.</summary>
    void Step(string name)
    {
        long ms = _stepWatch.ElapsedMilliseconds;
        if (ms > 50) _stepLog.Append(_tickStep).Append('=').Append(ms).Append("ms ");
        _stepWatch.Restart();
        _tickStep = name;
    }

    void TickCore()
    {
        Step("net");
        _ticks++;
        var lastSecond = _etw.DrainNet();
        _netHistory.Enqueue(lastSecond);
        while (_netHistory.Count > 5) _netHistory.Dequeue();
        if (_ticks % 30 == 0) _etw.CleanupDeadPids();

        Step("detect");
        _fg = GameDetector.Detect(_settings, _etw);
        AskShortcut();
        FollowGame();
        Step("companion");
        if (!_testRun) BookKeeper.Tick(_settings, () => GameRunning);
        if (!_testRun) (_companion ??= new Companion(this, _settings)).Tick(_fg, _assistant != null);
        if (!_testRun) (_map ??= new MapPointer(_settings)).Tick(_fg, GameOf);
        Step("game server");
        UpdateGameServer();
        if (_fg.IsGame) _walls!.Tell(_fg.Pid, string.IsNullOrWhiteSpace(_fg.Title) ? _fg.ProcName : _fg.Title);
        WallKeys();
        var net = _net.Latest;
        var hw = _hw.Latest;

        if (_ticks % 10 == 1) Trend.Add(hw, net);
        Step("boost");
        if (_boost!.Update(_gamePid, _netHistory) is string boostMsg && !_settings.AlertsOff) Flash(boostMsg, 5);
        Step("session");
        var (stutterMsg, finished) = _sessions!.Update(_gamePid, _fg, hw, net);
        if (stutterMsg != null) { _stutterWarn = stutterMsg; _stutterWarnUntil = DateTime.UtcNow.AddSeconds(6); }
        if (finished != null && _settings.ShowSessionReport) ShowReport(finished);
        Step("play/downloads");
        if (!_testRun) _play!.Update(_gamePid, _gamePid != 0 && _fg.IsGame && _fg.Pid == _gamePid ? (string.IsNullOrWhiteSpace(_fg.Title) ? _fg.ProcName : _fg.Title) : "");
        _downloads!.Update(lastSecond);
        Step("batteries");
        CheckBatteries();
        Step("prayer");
        CheckPrayer();
        Step("widget");
        UpdateWidget(hw, net);
        Step("gpu");
        GpuTick();
        Step("lab");
        var (labLine, labDone) = _lab.Update(_gamePid, _fg.IsGame && _fg.Pid == _gamePid, hw, _etw);
        if (labDone != null || (labLine != null && _lab.State == SettingsLab.Phase.Idle))
        {
            Flash(labLine!, 10); // final result / cancelled: show it for a while, then it's gone
            labLine = null;
            _panel?.RefreshLab();
        }

        Step("diagnose");
        var fps = _fg.Pid > 0 ? _etw.GetFps(_fg.Pid) : default;
        string? stutter = DateTime.UtcNow < _stutterWarnUntil ? _stutterWarn : null;
        string? warning = JoinWarnings(JoinWarnings(DiagnosePing(net, _fg), DiagnoseFps(fps, hw, _fg)), stutter);
        if (_settings.AlertsOff) warning = null; // the master switch: numbers only, no messages
        _lastWarning = warning;
        _dual?.SetPaused(_settings.DualNetPauseInGame && _gamePid != 0);
        string? status = DateTime.UtcNow < _statusUntil ? _status : labLine; // the lab countdown is asked for, so it shows even with alerts off
        bool panelOpen = _panel is { IsVisible: true };

        // "Hidden" always wins; only the brief hotkey message ("طريقة العرض: مخفي") may still flash.
        // Otherwise the open control panel shows the HUD as a live preview.
        bool show = _settings.Mode switch
        {
            DisplayMode.Always => true,
            DisplayMode.Off => false,
            _ => _fg.IsGame || panelOpen,
        } || status != null;

        if (!show)
        {
            if (_overlay.IsVisible) _overlay.Hide();
            return;
        }

        Step("render");
        string title = _fg.IsGame ? (string.IsNullOrWhiteSpace(_fg.Title) ? _fg.ProcName : _fg.Title) : "";
        var dl = _downloads!.Current.FirstOrDefault();
        _overlay.Render(hw, net, fps, title, _settings, warning, status, dl == null ? null : DownloadWatcher.Short(dl), _batteries.Current);
        if (!_overlay.IsVisible) _overlay.Show();
        Step("place");
        _overlay.PlaceOn(_fg.Monitor, _settings.Corner);
        Step("idle");
    }

    void UpdateGameServer()
    {
        // Keep following the game for a minute after alt-tab, so the server isn't lost.
        if (_fg!.IsGame)
        {
            if (_gamePid != _fg.Pid) { _gamePid = _fg.Pid; _endpointHistory.Clear(); _gameServer = null; RememberGame(_gamePid); AutoBackupSaves(_gamePid); Greet(_gamePid); }
            _gameSeen = DateTime.UtcNow;
        }
        else if (_gamePid != 0 && ((DateTime.UtcNow - _gameSeen).TotalSeconds > 60 || !ProcessAlive(_gamePid)))
        {
            _gamePid = 0; _endpointHistory.Clear(); _gameServer = null;
        }
        _etw.WatchPid = _gamePid;
        _endpointHistory.Enqueue(_etw.DrainEndpoints());
        while (_endpointHistory.Count > 10) _endpointHistory.Dequeue();

        if (_gamePid != 0 && _settings.PingMode != "Fixed")
        {
            var totals = _endpointHistory.SelectMany(d => d)
                .GroupBy(kv => kv.Key)
                .ToDictionary(g => g.Key, g => g.Sum(kv => kv.Value));
            long Packets(System.Net.IPAddress ip) => totals.Where(kv => kv.Key.Ip.Equals(ip)).Sum(kv => kv.Value);

            // Real-time game traffic is a steady stream of UDP packets; fall back to TCP for games that use it.
            var best = totals.Where(kv => kv.Key.Udp && kv.Value >= 20).OrderByDescending(kv => kv.Value).Select(kv => kv.Key.Ip).FirstOrDefault()
                    ?? totals.Where(kv => !kv.Key.Udp && kv.Value >= 10).OrderByDescending(kv => kv.Value).Select(kv => kv.Key.Ip).FirstOrDefault();
            // Don't hop between servers: switch only when the new one clearly carries more traffic.
            if (best != null && _gameServer != null && !best.Equals(_gameServer) && Packets(best) < 2 * Packets(_gameServer))
                best = _gameServer;
            _gameServer = best ?? _gameServer; // quiet moments (menus, loading) keep the last server
        }
        else _gameServer = null;
        _net!.SetGameServer(_gameServer);
    }

    static bool ProcessAlive(int pid)
    {
        try { using var p = System.Diagnostics.Process.GetProcessById(pid); return true; }
        catch (ArgumentException) { return false; }
        catch { return true; }
    }

    /// <summary>The system check looks at which drive recent games are on.</summary>
    readonly Dictionary<string, DateTime> _savedAt = new();
    List<LibraryGame>? _saveLib;
    DateTime _saveLibAt;
    bool _saveBusy;

    readonly object _libGate = new();
    List<LibraryGame> Library(Settings s, PlayLog play)
    {
        lock (_libGate)
        {
            if (_saveLib == null || DateTime.Now - _saveLibAt > TimeSpan.FromHours(1)) { _saveLib = GameLibrary.Scan(s, play); _saveLibAt = DateTime.Now; }
            return _saveLib;
        }
    }

    readonly Dictionary<string, DateTime> _greeted = new();

    /// <summary>A game just started: a few words for the user, once it's really there to be seen.</summary>
    void Greet(int pid)
    {
        if (_testRun || !_settings.GreetGame) return; // it has a switch of its own: "no alerts" is about warnings
        var (s, play, exe) = (_settings, _play!, Native.ExePath(pid));
        var past = play.MinutesByGame(); // before this time is added to it
        bool There() => _gamePid == pid && _fg is { IsGame: true } f && f.Pid == pid;
        Task.Run(() => { var g = exe == null ? null : GameLibrary.Of(Library(s, play), exe); return (g?.Name, Art: GameLibrary.Picture(g, exe)); }).ContinueWith(r => Dispatcher.BeginInvoke(async () =>
        {
            await Task.Delay(1200);
            for (int k = 0; k < 60 && _gamePid == pid && !There(); k++) await Task.Delay(500);
            if (!There() || !_settings.GreetGame) return;
            var (known, art) = r.IsCompletedSuccessfully ? r.Result : default;
            string title = string.IsNullOrWhiteSpace(_fg!.Title) ? _fg.ProcName : _fg.Title, name = known ?? title;
            if (_greeted.TryGetValue(name, out var at) && DateTime.Now - at < TimeSpan.FromMinutes(10)) return; // its launcher, or a quick restart
            _greeted[name] = DateTime.Now;
            var (minutes, last) = GameLibrary.Played(past, name, title);
            ShowGreeting(name, art, minutes, last, _fg.Monitor);
        }));
    }

    void ShowGreeting(string name, System.Windows.Media.Imaging.BitmapSource? art, double minutes, DateTime? last, Native.RECT monitor)
    {
        string line = Greetings.Pick(minutes, last, DateTime.Now, _settings.GreetSaid, Random.Shared);
        _settings.GreetSaid.Add(line);
        if (_settings.GreetSaid.Count > 12) _settings.GreetSaid.RemoveRange(0, _settings.GreetSaid.Count - 12);
        _settings.Save();
        var (a, b) = Greetings.ColorsOf(art, Shade("Accent"), Shade("Accent2"));
        new GreetWindow(new Greeting(name, line, art, a, b, Environment.TickCount), monitor, _settings.HideFromCapture).Show();
    }

    /// <summary>From the settings, to see what it looks like: with the game played last.</summary>
    public async Task TryGreeting(Native.RECT monitor)
    {
        var (s, play) = (_settings, _play!);
        var past = play.MinutesByGame();
        var (name, art) = await Task.Run(() =>
        {
            var g = Library(s, play).Where(g => !g.Missing).OrderByDescending(g => g.LastPlayed ?? DateTime.MinValue).FirstOrDefault();
            return (g?.Name ?? "Vitrio", GameLibrary.Picture(g, g?.Exe));
        });
        var (minutes, last) = GameLibrary.Played(past, name, name);
        ShowGreeting(name, art, minutes, last, monitor);
    }

    /// <summary>
    /// A game just started: copy its saves (once per 30 min per game) before it gets the chance to break them.
    /// Runs in the background, quietly; the library scan is cached for an hour.
    /// </summary>
    void AutoBackupSaves(int pid)
    {
        if (_testRun || !_settings.SaveAuto || _saveBusy) return;
        var exe = Native.ExePath(pid);
        if (exe == null) return;
        _saveBusy = true;
        var s = _settings;
        var play = _play!;
        Task.Run(() =>
        {
            var game = GameLibrary.Of(Library(s, play), exe);
            if (game == null || s.SaveAutoOff.Contains(game.Key)) return null;
            lock (_savedAt) if (_savedAt.TryGetValue(game.Key, out var at) && DateTime.Now - at < TimeSpan.FromMinutes(30)) return null;
            var t = SaveBackups.Find(new[] { game }, s).FirstOrDefault();
            if (t == null || t.Folder == "") return null;
            if (t.Backups.Count > 0 && DateTime.Now - t.Backups[0].When < TimeSpan.FromMinutes(30)) return null;
            SaveBackups.Backup(t, Tr("تلقائي"));
            lock (_savedAt) _savedAt[game.Key] = DateTime.Now;
            return game.Name;
        }).ContinueWith(r => Dispatcher.Invoke(() =>
        {
            _saveBusy = false;
            if (r.IsCompletedSuccessfully && r.Result is string name && !_settings.AlertsOff) Flash(Tf($"💾 انحفظت نسخة من سيفات {name}"), 3);
        }));
    }

    // ---------- The game assistant (F8, or what the player chose) ----------

    (int Key, int Mods) _askAs;

    /// <summary>Listens for the assistant's key. One without Ctrl, Shift or Alt belongs to other programs, too: it's only taken while a game is in front.</summary>
    public void AskShortcut()
    {
        if (_overlay == null) return;
        bool want = _settings.AskMods != 0 || _assistant != null || _fg is { } f && (f.IsGame || f.Fullscreen);
        var now = want ? (_settings.AskKey, _settings.AskMods) : (0, 0);
        if (now == _askAs) return;
        if (_askAs.Key != 0) Native.UnregisterHotKey(_overlay.Handle, HK_AI);
        _askAs = now;
        if (now.Item1 != 0) Native.RegisterHotKey(_overlay.Handle, HK_AI, (uint)now.Item2 | Native.MOD_NOREPEAT, (uint)now.Item1);
    }

    public static string AskName(Settings s)
    {
        var parts = new List<string>();
        if ((s.AskMods & Native.MOD_CONTROL) != 0) parts.Add("Ctrl");
        if ((s.AskMods & Native.MOD_SHIFT) != 0) parts.Add("Shift");
        if ((s.AskMods & 1) != 0) parts.Add("Alt");
        var key = System.Windows.Input.KeyInterop.KeyFromVirtualKey(s.AskKey);
        parts.Add(key is >= System.Windows.Input.Key.D0 and <= System.Windows.Input.Key.D9 ? key.ToString()[1..] : key.ToString());
        return string.Join("+", parts);
    }

    /// <summary>Opened before the game was there, or for another one: it moves on to the game that's in front now.</summary>
    async void FollowGame()
    {
        if (_testRun || _assistantOpening || _assistant is not { } open || _fg is not { IsGame: true } f || !open.Strays(f.Pid)) return;
        string typed = open.Leave();
        await OpenAssistant(false, true);
        if (_assistant is { } now && typed != "") now.Typed(typed);
    }

    AssistantWindow? _assistant;
    bool _assistantOpening;

    /// <summary>
    /// Opens the assistant over the game with a fresh screenshot (taken before the panel shows, so it isn't in it),
    /// or closes it. Nothing about it exists or runs between uses.
    /// </summary>
    public void ToggleAssistant(bool ask = true)
    {
        if (_assistant != null) _assistant.Close(); else _ = OpenAssistant(ask);
    }

    /// <summary>A tap on the shortcut opens or closes the assistant; held down, it listens until the key is let go.</summary>
    async Task AssistantKey()
    {
        // Open, but the game has the mouse and the keyboard again: the key brings them back instead of closing it.
        if (_assistant is { InFront: false } open && !_settings.AiMic) { open.Front(); return; }
        int key = _settings.AskKey;
        bool Held() => (Native.GetAsyncKeyState(key) & 0x8000) != 0;
        if (_settings.AiMic && GameAssistant.HasKey(_settings) && Mic.Exists)
            for (var since = Stopwatch.StartNew(); Held(); await Task.Delay(20))
            {
                if (since.ElapsedMilliseconds < 380) continue;
                var mic = new Mic(Held, false); // at once: they're speaking already
                if (_assistant == null) await OpenAssistant(false);
                if (_assistant is { } w) await w.Listen(mic); else mic.Stop();
                return;
            }
        if (_assistant is { InFront: false } there) there.Front(); else ToggleAssistant();
    }

    async Task OpenAssistant(bool ask, bool quiet = false)
    {
        if (_assistantOpening) return;
        _assistantOpening = true;
        try
        {
            var hwnd = Native.GetForegroundWindow();
            Native.GetWindowThreadProcessId(hwnd, out uint pid);
            bool own = pid == Environment.ProcessId;
            if (own) hwnd = IntPtr.Zero;
            var (chatName, exe, isGame) = GameOf(hwnd);
            string name = isGame || hwnd == IntPtr.Zero || Native.WindowText(hwnd).Trim() is not { Length: > 0 } title ? chatName : title;
            bool black = false;
            var (img, chat) = await Task.Run(() => (own ? null : GameAssistant.Capture(hwnd, out black), AiChats.Load(chatName, exe)));
            chat = _companion?.ChatOf(chat.Dir) ?? chat; // one and the same, or each would write over the other's
            var w = ShowAssistant(hwnd, name, exe, chat, img, black);
            // The mouse comes along by itself. Not over a game that has the whole screen for itself: that one would go down to the taskbar.
            if (!quiet && !black && hwnd != IntPtr.Zero) w.Front();
            // Only a game's picture goes out without being asked for.
            if (ask && _settings.AiAutoAsk && isGame && GameAssistant.HasKey(_settings) && img != null && !black)
                _ = w.Ask(AssistantWindow.Quick[0].Question);
        }
        catch (Exception ex) { Flash(Tr("المساعد ما زبط: ") + ex.Message, 4); }
        finally { _assistantOpening = false; }
    }

    Companion? _companion;
    MapPointer? _map;

    /// <summary>The name a window's chat goes by: the game's name, or the program's for anything else, whose titles change all the time.</summary>
    public (string Name, string Exe, bool IsGame) GameOf(IntPtr hwnd)
    {
        if (hwnd == IntPtr.Zero) return (Tr("لعبة"), "", false);
        Native.GetWindowThreadProcessId(hwnd, out uint pid);
        string exe = ProcessNames.Name((int)pid);
        string? path = Native.ExePath((int)pid);
        var game = path == null ? null : _saveLib?.FirstOrDefault(g => g.Dir.Length > 3 && path.StartsWith(g.Dir.TrimEnd('\\') + "\\", StringComparison.OrdinalIgnoreCase));
        bool front = _fg is { IsGame: true } f && f.Pid == pid, isGame = game != null || front;
        string name = game?.Name ?? (front && !string.IsNullOrWhiteSpace(_fg!.Title) ? _fg.Title : Native.WindowText(hwnd).Trim());
        if (!isGame && exe != "" || name == "") name = exe != "" ? exe : Tr("لعبة");
        return (name, exe, isGame);
    }

    /// <summary>The companion was switched on or off, or told how much to say.</summary>
    public void CompanionChanged() => _companion?.Changed();

    AssistantWindow ShowAssistant(IntPtr hwnd, string name, string exe, AiChat chat, byte[]? img, bool black)
    {
        var w = new AssistantWindow(_settings, () => _settings.Save(), hwnd, name, exe, chat, img, black, () => OpenPanel("assist"));
        w.Closed += (_, _) => { if (_assistant == w) _assistant = null; };
        _assistant = w;
        w.Show();
        return w;
    }

    /// <summary>A saved chat, opened from the control panel: no game, no screenshot.</summary>
    public void OpenAssistantChat(string dir)
    {
        _assistant?.Close();
        if ((_companion?.ChatOf(dir) ?? AiChats.Open(dir)) is { } chat) ShowAssistant(IntPtr.Zero, chat.Game, chat.Exe, chat, null, false);
    }

    public void DeleteAssistantChat(string dir)
    {
        _assistant?.Close(); // it would write the chat back after its next answer
        if (_companion?.ChatOf(dir) != null) _companion.Stop();
        AiChats.Delete(dir);
    }

    void RememberGame(int pid)
    {
        var exe = Native.ExePath(pid);
        if (exe == null || _settings.RecentGames.Contains(exe, StringComparer.OrdinalIgnoreCase)) return;
        _settings.RecentGames.Insert(0, exe);
        if (_settings.RecentGames.Count > 20) _settings.RecentGames.RemoveRange(20, _settings.RecentGames.Count - 20);
        _settings.Save();
    }

    /// <summary>Things checked once after start and then now and then: driver updates, the weekly report, app updates.</summary>
    async Task BackgroundChecks(bool justUpdated)
    {
        if (justUpdated) Balloon(Tr("تم التحديث ✅"), Tf($"Vitrio صار على النسخة {Updater.Current.ToString(3)}."), () => OpenPanel("general"));
        await Task.Delay(TimeSpan.FromSeconds(20));

        var driver = await Task.Run(ShaderCache.GpuDriverVersion);
        if (driver != null && driver != _settings.LastGpuDriver)
        {
            if (_settings.LastGpuDriver != null) _settings.GpuDriverChangedAt = DateTime.Now;
            _settings.LastGpuDriver = driver;
            _settings.Save();
        }

        while (true)
        {
            if (_gamePid == 0)
            {
                var week = Insights.LastWeek(_sessions!.History);
                if (!_settings.AlertsOff && week != null && (DateTime.Now - _settings.LastWeeklyReport).TotalDays >= 7)
                {
                    _settings.LastWeeklyReport = DateTime.Now;
                    _settings.Save();
                    Balloon(Tr("تقريرك الأسبوعي جاهز 📅"), Tf($"لعبت {Insights.Hours(week.Minutes)} هالأسبوع، أكتر شي {week.TopGame}. اضغط لتشوف التفاصيل."), () => OpenPanel("sessions"));
                }
                if (_settings.CheckUpdates && await CheckForUpdate() is { } upd && upd.Tag != _settings.SkipVersion)
                {
                    _panel?.RefreshUpdate();
                    Balloon(Tf($"في نسخة جديدة من Vitrio ({upd.Tag})"), Tr("اضغط لتشوف شو الجديد وتحدّث بكبسة."), () => OpenPanel("general"));
                }
            }
            await Task.Delay(TimeSpan.FromHours(6));
        }
    }

    Action? _balloonClick;

    /// <summary>Once per device when its battery runs low (again after it was charged).</summary>
    void CheckBatteries()
    {
        if (!_settings.BatteryAlert || _testRun) return;
        foreach (var b in _batteries.Current)
        {
            if (b.Asleep) continue; // last known reading: already warned (or not) while it was awake
            if (b.Charging || b.Approx > 25) { _batteryWarned.Remove(b.Name); continue; }
            if (b.Approx > 15 || !_batteryWarned.Add(b.Name)) continue;
            string text = Tf($"🔋 {b.Name}: {b.Text} — اشحنها قريباً");
            if (!_settings.AlertsOff) Flash(text, 8);
            Balloon(Tr("البطارية ضعيفة"), $"{b.Name}: {b.Text}", () => OpenPanel("health"));
        }
    }

    // ---------- Desktop widget ----------

    readonly Dictionary<string, DesktopWidget> _widgets = new();

    void UpdateWidget(HwSnapshot hw, NetSnapshot net)
    {
        if (_testRun) return;
        var want = _settings.ShowWidget ? _settings.Widgets.Where(w => w.Enabled).ToList() : new();
        foreach (var id in _widgets.Keys.Where(id => !want.Any(w => w.Id == id)).ToList())
        {
            try { _widgets[id].Close(); } catch { }
            _widgets.Remove(id);
        }
        var data = new WidgetData(hw, net, _batteries.Current, _downloads!.Current.FirstOrDefault());
        foreach (var c in want)
        {
            if (!_widgets.TryGetValue(c.Id, out var w) || w.Config != c)
            {
                if (w != null) try { w.Close(); } catch { }
                w = new DesktopWidget(c, _settings, _settings.Widgets.IndexOf(c), EditWidget);
                _widgets[c.Id] = w;
                w.Show();
            }
            w.Update(data);
        }
    }

    /// <summary>A widget's settings changed in the panel: redraw it now.</summary>
    public void WidgetsChanged()
    {
        _settings.Save();
        foreach (var w in _widgets.Values) try { w.Rebuild(); } catch (Exception ex) { Log(ex); }
        UpdateWidget(_hw!.Latest, _net!.Latest);
    }

    // ---------- Graphics card tuning ----------

    public string ApplyGpu(int profile)
    {
        if (profile < 0 || profile >= _settings.GpuProfiles.Count) return "";
        if (GpuTuner.AfterburnerRunning()) return Tr("✗ سكّر MSI Afterburner أول (وأي برنامج تاني بيتحكم بالكرت)، وإلا رح يتعاركوا على نفس الإعدادات.");
        var (_, report) = Gpu.Apply(_settings.GpuProfiles[profile]);
        _settings.GpuActive = profile;
        _gpuBeforeGame = -2;
        _settings.Save();
        return report;
    }

    public string ResetGpu()
    {
        if (GpuTuner.AfterburnerRunning()) return Tr("✗ سكّر MSI Afterburner أول.");
        var (_, report) = Gpu.Reset();
        _settings.GpuActive = -1;
        _gpuBeforeGame = -2;
        _settings.Save();
        return report;
    }

    /// <summary>At Windows start: put the chosen profile back, unless last time's overclock seems to have crashed the PC.</summary>
    void StartGpuProfile()
    {
        if (File.Exists(GpuTuner.PendingFile))
        {
            // Overclocked settings went on and Vitrio never got to a clean exit or 3 calm minutes: most likely a crash.
            GpuTuner.ClearPending();
            bool atStart = _settings.GpuApplyAtStart && _settings.GpuActive >= 0 && _settings.GpuProfiles[_settings.GpuActive].Overclocks;
            bool inGame = _settings.GpuGameProfile >= 0 && _settings.GpuProfiles[_settings.GpuGameProfile].Overclocks;
            if (atStart || inGame)
            {
                if (atStart) _settings.GpuApplyAtStart = false;
                if (inGame) _settings.GpuGameProfile = -1;
                _settings.GpuActive = -1;
                _settings.Save();
                Dispatcher.BeginInvoke(DispatcherPriority.ApplicationIdle, new Action(() => Balloon(Tr("الكرت رجع لإعداداته الأصلية"),
                    Tr("يبدو إنو الجهاز علّق بعد الأوفركلوك، فوقّفنا تطبيقه التلقائي. نزّل الأرقام شوي وجرّب من جديد."), () => OpenPanel("gpu"))));
                return;
            }
        }
        if (_settings.GpuActive < 0 || GpuTuner.AfterburnerRunning()) return;
        try
        {
            if (_settings.GpuApplyAtStart) Gpu.Apply(_settings.GpuProfiles[_settings.GpuActive]);
            else if (Gpu.Available && Gpu.OnCard(_settings.GpuProfiles[_settings.GpuActive])) Gpu.ApplyFans(_settings.GpuProfiles[_settings.GpuActive]); // they went back to the card when we closed
            else if (Gpu.Available)
            {
                // The PC restarted: the card is on its own settings again, so don't claim the profile is on
                // (and the in-game profile, if it's the same one, gets applied when a game starts).
                _settings.GpuActive = -1;
                _settings.Save();
            }
        }
        catch (Exception ex) { Log(ex); }
    }

    void GpuTick()
    {
        if (_testRun || _gpu == null && _settings.GpuActive < 0 && _settings.GpuGameProfile < 0) return;
        var gpu = Gpu;
        if (!gpu.Available) return;

        // Game profile on while a game runs, the previous one back after.
        int game = _settings.GpuGameProfile;
        if (_gamePid != 0 && game >= 0 && _gpuBeforeGame == -2 && _settings.GpuActive != game && !GpuTuner.AfterburnerRunning())
        {
            _gpuBeforeGame = _settings.GpuActive;
            gpu.Apply(_settings.GpuProfiles[game]);
            if (!_settings.AlertsOff) Flash(Tf($"🎛 بروفايل الكرت: {Tr(_settings.GpuProfiles[game].Name)}"), 4);
        }
        else if (_gamePid == 0 && _gpuBeforeGame != -2)
        {
            int back = _gpuBeforeGame;
            _gpuBeforeGame = -2;
            if (!GpuTuner.AfterburnerRunning())
            {
                if (back >= 0) gpu.Apply(_settings.GpuProfiles[back]);
                else gpu.Reset();
            }
        }

        gpu.FanTick();

        // Every 30 s: is the profile we say is on still on the card (sleep, a driver reset, another app)?
        if (_gpuBeforeGame == -2 && _settings.GpuActive >= 0 && (DateTime.UtcNow - _gpuOnCardCheck).TotalSeconds >= 30)
        {
            _gpuOnCardCheck = DateTime.UtcNow;
            var prof = _settings.GpuProfiles[_settings.GpuActive];
            if (!GpuTuner.AfterburnerRunning() && !gpu.OnCard(prof))
            {
                if (_settings.GpuApplyAtStart) gpu.Apply(prof);
                else { _settings.GpuActive = -1; _settings.Save(); }
            }
        }

        // Overclocked settings that have run 3 minutes without bringing the PC down count as safe.
        if ((DateTime.UtcNow - _gpuPendingCheck).TotalSeconds >= 10)
        {
            _gpuPendingCheck = DateTime.UtcNow;
            try
            {
                var f = new FileInfo(GpuTuner.PendingFile);
                if (f.Exists && (DateTime.Now - f.LastWriteTime).TotalMinutes >= 3) GpuTuner.ClearPending();
            }
            catch { }
        }
    }

    void EditWidget(string id)
    {
        OpenPanel("widgets");
        _panel?.SelectWidget(id);
    }

    // ---------- Prayer times (once a city is chosen, on its clock) ----------

    readonly HashSet<string> _prayerFired = new();

    /// <summary>After a change to the prayer settings.</summary>
    public void PrayerChanged(bool city)
    {
        PrayerTimes.Use(_settings.Prayer!);
        _settings.Save();
        if (!city) return;
        _prayerFired.Clear();
        if (!_testRun) WidgetsChanged(); // the line may come or go
    }

    /// <summary>10 minutes before each prayer, and when it's time. Shown even with alerts off or the HUD hidden.</summary>
    void CheckPrayer()
    {
        if (_testRun || !PrayerTimes.Ready) return;
        foreach (var (i, at, m) in PrayerTimes.Due(PrayerTimes.Now, _prayerFired))
        {
            string name = PrayerTimes.Names[i];
            if (m > 0)
            {
                string when = m == 1 ? Tr("دقيقة") : m == 2 ? Tr("دقيقتين") : Tf($"{m} دقايق");
                Flash(Tf($"🕌 صلاة {name} بعد {when} ({at:h:mm})"), 20);
                Balloon(Tf($"🕌 صلاة {name} بعد {when}"), Tf($"الأذان الساعة {at:h:mm} بتوقيت {PrayerTimes.City}."), () => OpenPanel("alerts"));
            }
            else
            {
                Flash(Tf($"🕌 حان وقت صلاة {name}"), 30);
                Balloon(Tf($"🕌 حان وقت صلاة {name}"), Tf($"الساعة {at:h:mm} بتوقيت {PrayerTimes.City}."), () => OpenPanel("alerts"));
            }
        }
    }

    void Balloon(string title, string text, Action onClick)
    {
        if (_tray == null) return;
        _balloonClick = onClick;
        _tray.ShowBalloonTip(8000, title, text, Forms.ToolTipIcon.Info);
    }

    static string? JoinWarnings(string? a, string? b) => a == null ? b : b == null ? a : a + "\n\n" + b;

    // ---------- High ping diagnosis ----------

    string? DiagnosePing(NetSnapshot net, ForegroundInfo fg)
    {
        var recent = net.Active(_settings).Recent.TakeLast(5).ToList();
        int bad = recent.Count(p => p == null || p > _settings.PingWarnMs);
        if (recent.Count >= 3 && bad >= 3)
        {
            _pingWarn = BuildPingDiagnosis(net, fg);
            _pingWarnUntil = DateTime.UtcNow.AddSeconds(6);
        }
        else if (BusyServer(net) is string busy)
        {
            _pingWarn = busy;
            _pingWarnUntil = DateTime.UtcNow.AddSeconds(8);
        }
        return DateTime.UtcNow < _pingWarnUntil ? _pingWarn : null;
    }

    DateTime _lastBusyServer;

    /// <summary>
    /// Ping is fine on average but the game server's replies swing a lot (jitter / loss) while the internet
    /// and the router are steady: the server itself is busy — not something to fix at home.
    /// </summary>
    string? BusyServer(NetSnapshot net)
    {
        var view = net.Active(_settings);
        if (!view.Game || view.Recent.Count < 8 || (DateTime.UtcNow - _lastBusyServer).TotalSeconds < 90) return null;
        bool unsteady = view.Jitter >= 25 || view.LossPct >= 10;
        bool homeSteady = net.Jitter < 10 && net.LossPct < 5 && (net.GatewayPingMs is not double gw || gw < 30);
        if (!unsteady || !homeSteady) return null;
        _lastBusyServer = DateTime.UtcNow;
        string what = view.LossPct >= 10 ? Tf($"عم يضيّع {view.LossPct:0}% من الباكيتات") : Tf($"البينغ معه عم يطلع وينزل ±{view.Jitter:0} ms");
        return Tf($"⚠ سيرفر اللعبة مش مستقر — {what}\nالنت عندك والراوتر تمام، فالمشكلة من السيرفر (مزدحم). جرّب سيرفر أو منطقة تانية إذا بتقدر");
    }

    string BuildPingDiagnosis(NetSnapshot net, ForegroundInfo fg)
    {
        double secs = Math.Max(1, _netHistory.Count);
        var users = _netHistory
            .SelectMany(d => d)
            .GroupBy(kv => ProcessNames.Friendly(kv.Key))
            .Select(g => new
            {
                Name = g.Key,
                IsGame = g.Any(kv => kv.Key == fg.Pid),
                Rx = g.Sum(kv => kv.Value.Rx) / secs,
                Tx = g.Sum(kv => kv.Value.Tx) / secs,
            })
            .Select(x => new { x.Name, x.IsGame, x.Rx, x.Tx, Total = x.Rx + x.Tx })
            .Where(x => x.Total >= 150 * 1024)
            .OrderByDescending(x => x.Total)
            .Take(2)
            .ToList();

        var view = net.Active(_settings);
        bool internetOk = net.AvgPingMs is double hostAvg && hostAvg < _settings.PingWarnMs / 2.0;
        var sb = new StringBuilder();
        sb.Append(view.Game ? Tr("⚠ البينغ مع سيرفر اللعبة عالي (") : Tr("⚠ البينغ عالي ("))
          .Append(view.Ms is double p ? $"{p:0} ms" : Tr("ما في رد")).Append(')');
        if (view.LossPct >= 10) sb.Append(Tf($" · ضياع باكيتات {view.LossPct:0}%"));
        sb.Append('\n');

        if (users.Count > 0)
        {
            var top = users[0];
            if (top.IsGame)
                sb.Append(Tf($"اللعبة نفسها عم تسحب {FmtRate(top.Total)} — ممكن عم تنزّل تحديث أو ملفات"));
            else
                sb.Append(Tf($"السبب: «{top.Name}» عم يسحب {FmtRate(top.Total)} {Direction(top.Rx, top.Tx)}"));
            if (users.Count > 1)
                sb.Append(Tf($"\nوكمان: «{users[1].Name}» {FmtRate(users[1].Total)}"));
            if (!top.IsGame) sb.Append(Tr("\nسكّره أو وقّف التنزيل لحتى يرجع البينغ طبيعي"));
            if (net.Vpn != null) sb.Append(Tf($"\nوكمان إنت شغّال VPN ({net.Vpn}) وهاد بيزيد البينغ"));
        }
        else if (view.Game && internetOk)
        {
            sb.Append(Tf($"النت عندك تمام (Google/Cloudflare: {net.AvgPingMs:0} ms) — المشكلة إنه سيرفر اللعبة بعيد أو مضغوط"))
              .Append(Tr("\nنصيحة: اختار منطقة / سيرفر أقرب من إعدادات اللعبة"));
            if (net.Vpn != null) sb.Append(Tf($"، أو طفّي الـVPN ({net.Vpn}) لأنه ممكن يوديك عسيرفر أبعد"));
        }
        else if (net.Vpn != null)
        {
            sb.Append(Tf($"السبب الأرجح: إنت شغّال VPN ({net.Vpn}) — طفّيه وقت اللعب، أو اختار سيرفر VPN أقرب"));
        }
        else if (net.GatewayPingMs is double gw && gw > 40)
        {
            sb.Append(Tr("المشكلة من الشبكة بالبيت (الراوتر")).Append(net.Wifi ? Tr(" / الواي فاي") : "")
              .Append(Tr(") — غالباً جهاز تاني على نفس النت عم يسحب"));
            if (net.Wifi) sb.Append(Tr("\nنصيحة: جرّب كيبل أو قرّب من الراوتر"));
        }
        else
        {
            sb.Append(Tr("ما في برنامج على جهازك عم يسحب، والراوتر تمام — المشكلة غالباً من مزود الإنترنت أو سيرفر اللعبة"));
        }
        return sb.ToString();
    }

    static string FmtRate(double bps) { var (v, u) = OverlayWindow.Rate(bps); return v + u; }
    static string Direction(double rx, double tx) => rx > tx * 2 ? Tr("(تنزيل)") : tx > rx * 2 ? Tr("(رفع)") : Tr("(تنزيل ورفع)");

    // ---------- Low FPS advice ----------

    string? DiagnoseFps(FpsStats fps, HwSnapshot hw, ForegroundInfo fg)
    {
        if (_settings.FpsWarn > 0 && fg.IsGame && fps.Fps is double f && f > 0 && f < _settings.FpsWarn)
            _lowFpsTicks++;
        else
            _lowFpsTicks = 0;

        // Wait ~5 s of low FPS so loading screens and short dips don't trigger it.
        if (_lowFpsTicks >= 5)
        {
            _fpsWarn = BuildFpsAdvice(fps.Fps!.Value, hw);
            _fpsWarnUntil = DateTime.UtcNow.AddSeconds(8);
        }
        return DateTime.UtcNow < _fpsWarnUntil ? _fpsWarn : null;
    }

    string BuildFpsAdvice(double fps, HwSnapshot hw)
    {
        var sb = new StringBuilder(Tf($"⚠ الفريمات نازلة ({fps:0} FPS، تحت {_settings.FpsWarn})\n"));
        float gpu = hw.GpuLoad ?? 0, cpu = hw.CpuLoad ?? 0, core = hw.CpuMaxCore ?? cpu;
        bool vramFull = hw.VramUsedMB is float u && hw.VramTotalMB is float t && t > 0 && u / t > 0.95;

        if (hw.GpuTemp >= 85)
            sb.Append(Tf($"الكرت سخن كتير ({hw.GpuTemp:0}°C) وعم يخفّف سرعته — تأكد إن المراوح شغّالة ونظّف الغبار"));
        else if (hw.CpuTemp >= 95)
            sb.Append(Tf($"المعالج سخن كتير ({hw.CpuTemp:0}°C) وعم يخفّف سرعته — تأكد من المبرّد"));
        else if (vramFull)
            sb.Append(Tr("ذاكرة الكرت (VRAM) مليانة — نزّل جودة الـTextures درجة، أو سكّر البرامج اللي عم تاخد VRAM (Ctrl+Shift+H)"));
        else if (hw.RamLoad >= 90)
            sb.Append(Tf($"الرام شبه مليانة ({hw.RamLoad}%) — سكّر البرامج اللي ما بتحتاجها (Ctrl+Shift+H)"));
        else if (gpu >= 90)
            sb.Append(Tr("الكرت شغّال عالآخر — نصيحتي: نزّل الدقة أو الظلال أو Ray Tracing، أو فعّل DLSS / FSR على Quality أو Balanced"));
        else if (core >= 85 || cpu >= 85)
            sb.Append(Tr("المعالج هو اللي ماسك الفريمات — نزّل إعدادات المعالج: مسافة الرؤية، كثافة الناس والزحمة، والفيزياء، وسكّر البرامج بالخلفية"));
        else
            sb.Append(Tr("لا الكرت ولا المعالج مضغوطين — غالباً في حد للفريمات (V-Sync أو Frame Limit باللعبة)، أو اللعبة عم تحمّل"));
        return sb.ToString();
    }

    // ---------- Hotkeys ----------

    IntPtr WndProc(IntPtr hwnd, int msg, IntPtr wParam, IntPtr lParam, ref bool handled)
    {
        if (msg == 0x0218 && wParam == 0x8013 && Marshal.PtrToStructure<Guid>(lParam) == DisplayState) _walls?.ScreenPower(Marshal.ReadInt32(lParam, 20) != 0); // the display went off, or on
        if (msg != Native.WM_HOTKEY) return IntPtr.Zero;
        handled = true;
        switch (wParam.ToInt32())
        {
            case HK_MODE:
                SetMode(_settings.Mode switch { DisplayMode.Auto => DisplayMode.Always, DisplayMode.Always => DisplayMode.Off, _ => DisplayMode.Auto });
                break;
            case HK_DETAILS:
                _settings.Details = !_settings.Details;
                _settings.Save();
                Flash(_settings.Details ? Tr("تفاصيل أكتر: شغّالة") : Tr("تفاصيل أكتر: مطفية"));
                break;
            case HK_LAYOUT:
                _settings.Layout = _settings.Layout == "Horizontal" ? "Vertical" : "Horizontal";
                _settings.Save();
                _overlay?.ApplyLook(_settings);
                Flash(_settings.Layout == "Horizontal" ? Tr("الشكل: عرضي") : Tr("الشكل: طولي"));
                break;
            case HK_GAME:
                ToggleCurrentGame();
                break;
            case HK_PANEL:
                OpenPanel();
                break;
            case HK_LAB:
                Flash(LabToggle(), 4);
                break;
            case HK_WALL:
                _settings.Wall.Paused = !_settings.Wall.Paused;
                _settings.Save();
                _walls!.Apply();
                break;
            case HK_WALLNEXT:
                if (_walls!.Turn(true)) _walls.Apply();
                break;
            case HK_AI:
                _ = AssistantKey();
                return IntPtr.Zero; // nothing else to refresh
        }
        _panel?.Reload();
        Tick();
        return IntPtr.Zero;
    }

    void SetMode(DisplayMode mode)
    {
        _settings.Mode = mode;
        _settings.Save();
        Flash(mode switch
        {
            DisplayMode.Auto => Tr("طريقة العرض: تلقائي (بالألعاب بس)"),
            DisplayMode.Always => Tr("طريقة العرض: دايماً ظاهر"),
            _ => Tr("طريقة العرض: مخفي"),
        });
        _panel?.Reload();
    }

    void ToggleCurrentGame()
    {
        var fg = _fg;
        if (fg == null || string.IsNullOrEmpty(fg.ProcName) || fg.Pid == Environment.ProcessId) return;
        string key = fg.ProcName.ToLowerInvariant();
        if (fg.IsGame)
        {
            _settings.AlwaysShow.Remove(key);
            if (!_settings.NeverShow.Contains(key)) _settings.NeverShow.Add(key);
            Flash(Tf($"ما رح يظهر مع {fg.ProcName}"));
        }
        else
        {
            _settings.NeverShow.Remove(key);
            if (!_settings.AlwaysShow.Contains(key)) _settings.AlwaysShow.Add(key);
            Flash(Tf($"{fg.ProcName} صار معتبر لعبة — رح يظهر معه دايماً"));
        }
        _settings.Save();
    }

    void Flash(string text, double seconds = 2.5)
    {
        _status = text;
        _statusUntil = DateTime.UtcNow.AddSeconds(seconds);
    }

    // ---------- Control panel ----------

    void OpenPanel(string? page = null)
    {
        Pace.Set(false);
        if (_panel == null || !_panel.IsLoaded)
        {
            _panel = new ControlPanel(this);
            _panel.Closed += (_, _) => { _panel = null; Tick(); };
            _panel.Show();
        }
        if (_panel.WindowState == WindowState.Minimized) _panel.WindowState = WindowState.Normal;
        if (page != null) _panel.ShowPage(page);
        _panel.Activate();
        Tick();
    }

    // ---------- Tray ----------

    void SetupTray()
    {
        try { Native.ChangeWindowMessageFilter(Native.RegisterWindowMessage("TaskbarCreated"), 1 /* MSGFLT_ADD */); } catch { }
        _tray = new Forms.NotifyIcon
        {
            Icon = LoadTrayIcon(),
            Text = "Vitrio",
            Visible = true,
            ContextMenuStrip = new Forms.ContextMenuStrip
            {
                RightToLeft = Forms.RightToLeft.Yes,
                ShowImageMargin = false,
                Renderer = new DarkMenuRenderer(),
                Font = new Drawing.Font("Segoe UI", 10f),
                Padding = new Forms.Padding(4, 6, 4, 6),
            },
        };
        _tray.ContextMenuStrip.Opening += (_, _) => BuildMenu(_tray.ContextMenuStrip);
        BuildMenu(_tray.ContextMenuStrip);
        _tray.MouseClick += (_, e) => { if (e.Button == Forms.MouseButtons.Left) OpenPanel(); };
        _tray.BalloonTipClicked += (_, _) => _balloonClick?.Invoke();
    }

    void BuildMenu(Forms.ContextMenuStrip menu)
    {
        menu.Items.Clear();
        menu.Items.Add(Item(Tr("فتح لوحة التحكم"), () => OpenPanel(), bold: true));
        menu.Items.Add(Item(Tr("البرامج والذاكرة"), () => OpenPanel("apps")));
        menu.Items.Add(Item(Tr("الشكل والألوان"), () => OpenPanel("look")));
        menu.Items.Add(new Forms.ToolStripSeparator());
        menu.Items.Add(Item(Tr("تلقائي (بالألعاب بس)"), () => SetMode(DisplayMode.Auto), _settings.Mode == DisplayMode.Auto));
        menu.Items.Add(Item(Tr("دايماً ظاهر"), () => SetMode(DisplayMode.Always), _settings.Mode == DisplayMode.Always));
        menu.Items.Add(Item(Tr("مخفي"), () => SetMode(DisplayMode.Off), _settings.Mode == DisplayMode.Off));
        menu.Items.Add(new Forms.ToolStripSeparator());
        if (_settings.Wall.On)
        {
            menu.Items.Add(Item(Tr("وقّف الخلفية المتحركة"), () => { _settings.Wall.Paused = !_settings.Wall.Paused; _settings.Save(); _walls!.Apply(); }, _settings.Wall.Paused));
            if (_settings.Wall.Items.Count > 1) menu.Items.Add(Item(Tr("الخلفية التالية"), () => { if (_walls!.Turn(true)) _walls.Apply(); }));
            menu.Items.Add(new Forms.ToolStripSeparator());
        }
        menu.Items.Add(Item(Tr("إيقاف كل التنبيهات"), () =>
        {
            _settings.AlertsOff = !_settings.AlertsOff;
            _settings.Save();
            _panel?.Reload();
        }, _settings.AlertsOff));
        menu.Items.Add(new Forms.ToolStripSeparator());
        menu.Items.Add(Item(Tr("خروج"), ExitApp));
    }

    Forms.ToolStripMenuItem Item(string text, Action onClick, bool isChecked = false, bool bold = false)
    {
        var it = new Forms.ToolStripMenuItem(text, null, (_, _) => { onClick(); Tick(); })
        {
            Checked = isChecked,
            Padding = new Forms.Padding(8, 5, 8, 5),
        };
        if (bold) it.Font = new Drawing.Font("Segoe UI Semibold", 10f);
        return it;
    }

    // The liquid in the icon stands as high as the PC is busy: eleven pictures side by side, empty to full.

    static System.Windows.Media.Imaging.BitmapSource? _levels;
    Drawing.Icon[]? _trayLevels;
    int _trayLevel = -1;
    DateTime _trayAt;

    public static int LevelOf(HwSnapshot hw) => (int)Math.Round(Math.Clamp(Math.Max(hw.CpuLoad ?? 0, hw.GpuLoad ?? 0), 0, 100) / 10);

    public static System.Windows.Media.ImageSource? LevelPicture(int level)
    {
        try
        {
            _levels ??= System.Windows.Media.Imaging.BitmapFrame.Create(new Uri("pack://application:,,,/Assets/level-96.png"), System.Windows.Media.Imaging.BitmapCreateOptions.None, System.Windows.Media.Imaging.BitmapCacheOption.OnLoad);
            var one = new System.Windows.Media.Imaging.CroppedBitmap(_levels, new Int32Rect(Math.Clamp(level, 0, 10) * 96, 0, 96, 96));
            one.Freeze();
            return one;
        }
        catch (Exception) { return null; }
    }

    /// <summary>The icon by the clock. Left alone while a game runs, and never changed more often than every three seconds.</summary>
    void ShowTrayLevel()
    {
        if (_tray == null || _hw == null || _gamePid != 0 || (DateTime.UtcNow - _trayAt).TotalSeconds < 3) return;
        int level = LevelOf(Hw);
        if (level == _trayLevel) return;
        _trayLevels ??= LoadTrayLevels();
        if (_trayLevels.Length != 11) return;
        _tray.Icon = _trayLevels[level];
        (_trayLevel, _trayAt) = (level, DateTime.UtcNow);
    }

    static Drawing.Icon[] LoadTrayLevels()
    {
        try
        {
            using var strip = new Drawing.Bitmap(GetResourceStream(new Uri("pack://application:,,,/Assets/level-32.png")).Stream);
            var size = Forms.SystemInformation.SmallIconSize;
            var all = new Drawing.Icon[11];
            for (int i = 0; i < 11; i++)
            {
                using var one = new Drawing.Bitmap(size.Width, size.Height, Drawing.Imaging.PixelFormat.Format32bppArgb);
                using (var g = Drawing.Graphics.FromImage(one))
                {
                    g.InterpolationMode = Drawing.Drawing2D.InterpolationMode.HighQualityBicubic;
                    g.PixelOffsetMode = Drawing.Drawing2D.PixelOffsetMode.HighQuality;
                    g.DrawImage(strip, new Drawing.Rectangle(0, 0, size.Width, size.Height), new Drawing.Rectangle(i * 32, 0, 32, 32), Drawing.GraphicsUnit.Pixel);
                }
                nint h = one.GetHicon();
                using (var icon = Drawing.Icon.FromHandle(h)) all[i] = (Drawing.Icon)icon.Clone();
                Native.DestroyIcon(h);
            }
            return all;
        }
        catch (Exception ex) { Log(ex); return Array.Empty<Drawing.Icon>(); }
    }

    static Drawing.Icon LoadTrayIcon()
    {
        try
        {
            var res = GetResourceStream(new Uri("pack://application:,,,/Assets/app.ico"));
            if (res != null) return new Drawing.Icon(res.Stream, Forms.SystemInformation.SmallIconSize);
        }
        catch { }
        return Drawing.SystemIcons.Application;
    }

    // ---------- Startup with Windows (scheduled task: starts elevated without a UAC prompt) ----------

    const string TaskName = "Vitrio";
    static bool TaskThere(string name) => RunSchtasks(out _, "/Query", "/TN", name) == 0;
    public bool StartupEnabled() => TaskThere(TaskName) || TaskThere(Renamed.Was);

    public void SetStartup(bool on)
    {
        if (on) Flash(CreateStartupTask() ? Tr("رح يشتغل لحاله مع ويندوز") : Tr("ما زبط تفعيل التشغيل مع ويندوز"));
        else
        {
            foreach (var name in new[] { TaskName, Renamed.Was }) RunSchtasks(out _, "/Delete", "/TN", name, "/F");
            Flash(Tr("ما رح يشتغل مع ويندوز"));
        }
        Tick();
    }

    /// <summary>
    /// A task made with schtasks alone is ended by Windows after 3 days, and as soon as the PC runs on a battery (a laptop, or a
    /// UPS when the power fails): the program was simply gone, whatever it was doing. So we say ourselves that it has no limit.
    /// </summary>
    static bool CreateStartupTask()
    {
        string exe = Environment.ProcessPath ?? "";
        try
        {
            using var me = System.Security.Principal.WindowsIdentity.GetCurrent();
            dynamic root = TaskRoot();
            root.RegisterTask(TaskName, StartupTask(exe, me.User!.Value, true), 6 /* create or update */, null, null, 3 /* as the one signed in */);
            return true;
        }
        catch (Exception ex) { Log(ex); }
        return RunSchtasks(out _, "/Create", "/TN", TaskName, "/TR", $"\"{exe}\" --tray", "/SC", "ONLOGON", "/RL", "HIGHEST", "/F") == 0;
    }

    static dynamic TaskRoot()
    {
        dynamic service = Activator.CreateInstance(Type.GetTypeFromProgID("Schedule.Service", true)!)!;
        service.Connect();
        return service.GetFolder("\\");
    }

    public static string StartupTask(string exe, string user, bool admin)
    {
        System.Xml.Linq.XNamespace n = "http://schemas.microsoft.com/windows/2004/02/mit/task";
        System.Xml.Linq.XElement E(string name, params object[] inside) => new(n + name, inside);
        System.Xml.Linq.XAttribute A(string name, string value) => new(name, value);
        return E("Task", A("version", "1.2"),
            E("Triggers", E("LogonTrigger", E("Enabled", "true"), E("UserId", user))),
            E("Principals", E("Principal", A("id", "Author"), E("UserId", user), E("LogonType", "InteractiveToken"), E("RunLevel", admin ? "HighestAvailable" : "LeastPrivilege"))),
            E("Settings",
                E("MultipleInstancesPolicy", "IgnoreNew"),
                E("DisallowStartIfOnBatteries", "false"),
                E("StopIfGoingOnBatteries", "false"),
                E("Priority", "5"), // like any other program; without this, less important than all of them
                E("ExecutionTimeLimit", "PT0S")),
            E("Actions", A("Context", "Author"), E("Exec", E("Command", $"\"{exe}\""), E("Arguments", "--tray")))).ToString();
    }

    /// <summary>If the startup task points at an old copy of the exe, or still has Windows' time limit, make it anew.</summary>
    void RepairStartupTask()
    {
        if (TaskThere(Renamed.Was))
        {
            // The one with the old name goes only when the new one is there.
            if (CreateStartupTask()) RunSchtasks(out _, "/Delete", "/TN", Renamed.Was, "/F");
            return;
        }
        if (!TaskThere(TaskName)) return;
        try
        {
            string xml = TaskRoot().GetTask(TaskName).Xml, exe = Environment.ProcessPath ?? "";
            if (!xml.Contains(System.Security.SecurityElement.Escape(exe), StringComparison.OrdinalIgnoreCase) || !xml.Contains("<ExecutionTimeLimit>PT0S<") || !xml.Contains("<Priority>5<")) CreateStartupTask();
        }
        catch (Exception ex) { Log(ex); }
    }

    /// <summary>Whether the task that starts us with Windows leads to this file. If it can't be asked, say yes: then the file stays.</summary>
    bool StartsWithWindows(string exe)
    {
        try { return new[] { TaskName, Renamed.Was }.Any(n => TaskThere(n) && ((string)TaskRoot().GetTask(n).Xml).Contains(System.Security.SecurityElement.Escape(exe), StringComparison.OrdinalIgnoreCase)); }
        catch (Exception ex) { Log(ex); return true; }
    }

    /// <summary>For when the program is uninstalled. A task that starts another copy stays.</summary>
    public static void ForgetStartupTask(string exe)
    {
        foreach (var name in new[] { TaskName, Renamed.Was })
        {
            string xml;
            try { xml = TaskRoot().GetTask(name).Xml; } catch (Exception) { continue; }
            if (xml.Contains(System.Security.SecurityElement.Escape(exe), StringComparison.OrdinalIgnoreCase)) RunSchtasks(out _, "/Delete", "/TN", name, "/F");
        }
    }

    static int RunSchtasks(out string output, params string[] args)
    {
        output = "";
        try
        {
            var psi = new ProcessStartInfo("schtasks.exe") { CreateNoWindow = true, UseShellExecute = false, RedirectStandardOutput = true, RedirectStandardError = true };
            foreach (var a in args) psi.ArgumentList.Add(a);
            using var p = Process.Start(psi)!;
            output = p.StandardOutput.ReadToEnd();
            p.WaitForExit(5000);
            return p.ExitCode;
        }
        catch { return -1; }
    }

    public static void Note(Exception ex) => Log(ex);

    static readonly object LogGate = new();
    static void Log(Exception? ex)
    {
        try
        {
            var dir = Path.GetDirectoryName(Settings.FilePath)!;
            Directory.CreateDirectory(dir);
            var file = new FileInfo(Path.Combine(dir, "error.log"));
            if (file.Exists && file.Length > 1024 * 1024) file.Delete(); // keep it small
            lock (LogGate) File.AppendAllText(file.FullName, $"[{DateTime.Now:u}] {ex}\n\n");
        }
        catch { }
    }

    // ---------- Screenshots for checking the design (--shots <dir>) ----------

    /// <summary>Feeds a made-up Steam download log and byte counts to the download watcher and records what it reports.</summary>
    void DownloadTest(string dir)
    {
        Directory.CreateDirectory(dir);
        string log = Path.Combine(dir, "content_log.txt");
        File.WriteAllText(log, $"[{DateTime.Now.AddDays(-2):yyyy-MM-dd HH:mm:ss}] AppID 999 update started : download 5/10, store 0/0\r\n");
        DownloadWatcher.SteamLogOverride = log;
        var w = new DownloadWatcher(_settings);
        var outp = new StringBuilder();
        w.Finished += (st, t) => outp.AppendLine($"FINISHED event: {st} / {t}");
        void L(string line) => File.AppendAllText(log, $"[{DateTime.Now:yyyy-MM-dd HH:mm:ss}] {line}\r\n");
        void Run(int secs, Dictionary<string, long> bytes)
        {
            for (int i = 0; i < secs; i++)
            {
                w.UpdateStores(bytes);
                var cur = w.Current;
                outp.AppendLine($"{DateTime.Now:HH:mm:ss} " + (cur.Length == 0 ? "(none)" : string.Join(" | ", cur.Select(d =>
                    $"{d.Store} '{d.Title}' {d.State} {DownloadWatcher.Size(d.Done)}/{(d.Total is long t ? DownloadWatcher.Size(t) : "?")} {d.Pct:0.0}% {DownloadWatcher.Speed(d.Bps)} eta {(d.Eta is TimeSpan e ? DownloadWatcher.Eta(e) : "-")} hud='{DownloadWatcher.Short(d)}'"))));
                Thread.Sleep(1000);
            }
        }
        _ = Task.Run(() =>
        {
            try
            {
                const long MB = 1 << 20;
                outp.AppendLine("-- old entry only (should show nothing)"); Run(3, new() { ["Steam"] = 0 });
                outp.AppendLine("-- steam download starts (1 of 7 GB done), 20 MB/s");
                L("AppID 1278060 update started : download 1073741824/7516192768, store 0/0, reuse 0/0, delta 0/0, stage 0/15878415265");
                L("AppID 1278060 App update changed : Running Update,Downloading,Staging,");
                Run(10, new() { ["Steam"] = 20 * MB });
                outp.AppendLine("-- committing"); L("AppID 1278060 App update changed : Running Update,Committing,");
                Run(3, new() { ["Steam"] = 0 });
                outp.AppendLine("-- finished"); L("AppID 1278060 finished update, 2 mounted depots"); L("AppID 1278060 App update changed : None");
                Run(3, new() { ["Steam"] = 0 });
                outp.AppendLine("-- epic download 6 MB/s, then quiet");
                Run(8, new() { ["Epic Games"] = 6 * MB });
                Run(50, new() { ["Epic Games"] = 0 });
            }
            catch (Exception ex) { outp.AppendLine("error: " + ex); }
            File.WriteAllText(Path.Combine(dir, "dltest.txt"), outp.ToString());
            Dispatcher.Invoke(ExitApp);
        });
    }

    /// <summary>
    /// Pause/resume from the phone, end to end: a stand-in "Epic Games" process (a copy of ping.exe) is frozen and
    /// unfrozen through the phone page's control requests; wrong codes, the lockout and crash recovery are checked too.
    /// </summary>
    void ControlTest(string dir)
    {
        Directory.CreateDirectory(dir);
        string backup = Path.Combine(dir, "settings.backup.json");
        if (File.Exists(Settings.FilePath)) File.Copy(Settings.FilePath, backup, true);
        _settings.PhoneToken = Settings.NewToken(); // in memory only
        _settings.PhonePin = "123456";
        _phone!.Start();
        string fakeExe = Path.Combine(dir, "EpicGamesLauncher.exe");
        File.Copy(Path.Combine(Environment.SystemDirectory, "PING.EXE"), fakeExe, true);
        var fake = Process.Start(new ProcessStartInfo(fakeExe, "-t 127.0.0.1") { CreateNoWindow = true, UseShellExecute = false })!;
        var log = new StringBuilder();
        string Frozen() { fake.Refresh(); return fake.Threads.Cast<ProcessThread>().All(t => t.ThreadState == System.Diagnostics.ThreadState.Wait && t.WaitReason == ThreadWaitReason.Suspended) ? "FROZEN" : "running"; }
        _ = Task.Run(async () =>
        {
            try
            {
                using var http = new System.Net.Http.HttpClient();
                string baseUrl = $"http://localhost:{_settings.PhonePort}/{_settings.PhoneToken}/";
                async Task<string> Post(string pin, string action, string? store)
                {
                    var body = System.Text.Json.JsonSerializer.Serialize(new { pin, action, store });
                    var r = await http.PostAsync(baseUrl + "control", new System.Net.Http.StringContent(body, Encoding.UTF8, "application/json"));
                    return await r.Content.ReadAsStringAsync();
                }
                await Task.Delay(1500);
                log.AppendLine("fake store pid " + fake.Id + ": " + Frozen());
                log.AppendLine("GET via control: " + (int)(await http.GetAsync(baseUrl + "control")).StatusCode + " " + await (await http.GetAsync(baseUrl + "control")).Content.ReadAsStringAsync());
                log.AppendLine("wrong pin: " + await Post("000000", "pause", "Epic Games") + " -> " + Frozen());
                log.AppendLine("pause: " + await Post("123456", "pause", "Epic Games") + " -> " + Frozen());
                log.AppendLine("paused file exists: " + File.Exists(Path.Combine(Settings.Dir, "paused-downloads.json")));
                log.AppendLine("resume: " + await Post("123456", "resume", "Epic Games") + " -> " + Frozen());
                log.AppendLine("shutdownOn: " + await Post("123456", "shutdownOn", null) + " setting=" + _settings.ShutdownWhenDone);
                log.AppendLine("shutdownOff: " + await Post("123456", "shutdownOff", null) + " setting=" + _settings.ShutdownWhenDone);
                log.AppendLine("pause again: " + await Post("123456", "pause", "Epic Games") + " -> " + Frozen());
                DownloadWatcher.ResumeLeftovers(); // what a restarted Vitrio does
                log.AppendLine("after crash recovery: " + Frozen() + ", file left: " + File.Exists(Path.Combine(Settings.Dir, "paused-downloads.json")));
                await Dispatcher.InvokeAsync(() => _downloads!.ResumeAll());
                for (int i = 1; i <= 5; i++) log.AppendLine($"wrong pin {i}: " + await Post("11111" + i, "pause", "Epic Games"));
                log.AppendLine("right pin while locked: " + await Post("123456", "pause", "Epic Games") + " -> " + Frozen());
                log.AppendLine("unknown store: (lock) skipped");
            }
            catch (Exception ex) { log.AppendLine("error: " + ex); }
            try { fake.Kill(); } catch { }
            File.WriteAllText(Path.Combine(dir, "ctltest.txt"), log.ToString());
            await Dispatcher.InvokeAsync(() =>
            {
                ExitApp();
                if (File.Exists(backup)) File.Copy(backup, Settings.FilePath, true);
            });
        });
    }

    /// <summary>Phone page + outside link for a while (settings.json is put back afterwards), writing the link to a file.</summary>
    void RemoteTest(string dir, int secs)
    {
        Directory.CreateDirectory(dir);
        string backup = Path.Combine(dir, "settings.backup.json");
        if (File.Exists(Settings.FilePath)) File.Copy(Settings.FilePath, backup, true);
        _settings.PhoneToken = Settings.NewToken(); // in memory only
        _phone!.Start();
        _tunnel!.Start();
        var started = DateTime.Now;
        var t = new DispatcherTimer { Interval = TimeSpan.FromSeconds(1) };
        t.Tick += (_, _) =>
        {
            File.WriteAllText(Path.Combine(dir, "remote.txt"), $"status: {_tunnel.Status}\nurl: {_tunnel.Url}\nlocal: http://localhost:{_settings.PhonePort}/{_settings.PhoneToken}/\nviewers: {_phone.Viewers}\n");
            if ((DateTime.Now - started).TotalSeconds < secs) return;
            t.Stop();
            ExitApp();
            if (File.Exists(backup)) File.Copy(backup, Settings.FilePath, true);
        };
        t.Start();
    }

    void Screenshots(string dir)
    {
        _batteries.Sample = new[]
        {
            new BatteryInfo("Attack Shark X11", "mouse", 52, null, false, false, "Attack Shark"),
            new BatteryInfo("يد التحكم", "pad", null, "متوسطة", false, false, "Xbox"),
            new BatteryInfo("WH-1000XM5", "headset", 14, null, false, false, "Bluetooth"),
        };
        _timer!.Stop();
        Directory.CreateDirectory(dir);
        string backup = Path.Combine(dir, "settings.backup.json");
        if (File.Exists(Settings.FilePath)) File.Copy(Settings.FilePath, backup, true);
        var saved = _settings;
        _settings = new Settings { Mode = DisplayMode.Always, Details = true, FirstRun = false };
        int n = 0;
        var t = new DispatcherTimer { Interval = TimeSpan.FromSeconds(1) };
        t.Tick += (_, _) =>
        {
            if (++n < 7) return;
            t.Stop();
            try
            {
                var hw = _hw!.Latest; var net = _net!.Latest;
                var fps = new FpsStats(54, 18.5, 41);
                var fake = new HwSnapshot();
                foreach (var f in typeof(HwSnapshot).GetFields()) f.SetValue(fake, f.GetValue(hw));
                fake.GpuLoad = 98;
                string adv = BuildFpsAdvice(54, fake);
                _overlay!.ApplyLook(_settings);
                _overlay.Render(hw, net, fps, "Cyberpunk 2077", _settings, adv, null, null, _batteries.Current);
                _overlay.Show();
                _overlay.SavePng(Path.Combine(dir, "hud-vertical.png"));
                _settings.Layout = "Horizontal"; _settings.Details = false;
                _settings.Colors = HudColors.Presets[1].Colors.Clone();
                _overlay.ApplyLook(_settings);
                _overlay.Render(hw, net, fps, "Cyberpunk 2077", _settings, null, null, null, _batteries.Current);
                _overlay.SavePng(Path.Combine(dir, "hud-horizontal.png"));
                _overlay.Hide();
                WidgetShots(dir, new WidgetData(hw, net, _batteries.Current, new DownloadInfo("Steam", "Battlefield 6", 12e6, 45_000_000_000, 100_000_000_000, null, "Downloading", false)));

                void Pump(double seconds)
                {
                    var until = DateTime.Now.AddSeconds(seconds);
                    while (DateTime.Now < until) { Dispatcher.Invoke(() => { }, DispatcherPriority.Background); Thread.Sleep(50); }
                }

                // Is the HUD really invisible to screen capture? Grab its spot on the screen both ways.
                _overlay.ApplyLook(_settings);
                _overlay.Show();
                _overlay.PlaceOn(GameDetector.Detect(_settings, _etw).Monitor, "TopLeft");
                Pump(0.5);
                Native.GetWindowRect(_overlay.Handle, out var hr);
                void Grab(string name)
                {
                    using var bmp = new Drawing.Bitmap(Math.Max(1, hr.Width), Math.Max(1, hr.Height));
                    using (var g = Drawing.Graphics.FromImage(bmp)) g.CopyFromScreen(hr.Left, hr.Top, 0, 0, bmp.Size);
                    bmp.Save(Path.Combine(dir, name), Drawing.Imaging.ImageFormat.Png);
                }
                _overlay.SetHiddenFromCapture(false); Pump(0.5); Grab("capture-visible.png");
                File.WriteAllText(Path.Combine(dir, "capture-affinity.txt"), "hide ok: " + _overlay.SetHiddenFromCapture(true) + " err=" + System.Runtime.InteropServices.Marshal.GetLastWin32Error());
                Pump(0.5); Grab("capture-hidden.png");
                _overlay.Hide();

                // Sample data (in memory only — nothing is saved) so the pages show something.
                _settings = saved;
                var rnd = new Random(7);
                for (int w = 0; w < 9; w++)
                    _sessions!.History.Add(new SessionStats
                    {
                        Game = w % 2 == 0 ? "Battlefield™ 6" : "Counter-Strike 2", Exe = "x", Start = DateTime.Now.AddDays(-3 - 7 * w), End = DateTime.Now.AddDays(-3 - 7 * w).AddMinutes(70),
                        AvgFps = 140 + rnd.Next(-10, 10), Low1 = 80, Stutters = rnd.Next(0, 8), MaxGpuTemp = 72, MaxCpuTemp = 82,
                        GpuTempAtLoad = 64 - w * 0.9 + rnd.NextDouble(), CpuTempAvg = 70 - w * 0.4, GpuBoundPct = 58, CpuBoundPct = 27, CappedPct = 10, VramPeakPct = w == 1 ? 97 : 80, RefreshHz = 180,
                    });
                _lab.History.Add(new LabResult { Game = "Battlefield™ 6", Label = "الظلال Ultra ← High", At = DateTime.Now.AddHours(-2),
                    A = new LabRun { AvgFps = 124, Low1 = 81, Stutters = 2 }, B = new LabRun { AvgFps = 142, Low1 = 92, Stutters = 1 } });
                _settings.PhoneToken = Settings.NewToken(); // in memory only: the installed copy may be serving the real one
                _phone!.Start();
                _downloads!.SetSample(new[]
                {
                    new DownloadInfo("Steam", "Battlefield™ 6", 24.6 * (1 << 20), 19_650_000_000, 46_700_000_000, TimeSpan.FromMinutes(18), "عم ينزّل", false),
                    new DownloadInfo("Epic Games", null, 0, 2_300_000_000, null, null, "موقّف مؤقتاً", false, true),
                });

                var panel = new ControlPanel(this) { Left = 40, Top = 40 };
                panel.Show();
                foreach (var page in new[] { "apps", "boost", "lab", "sessions", "health", "check", "net", "tools", "phone", "look", "widgets", "gpu", "alerts", "general" })
                {
                    panel.ShowPage(page);
                    Pump(page is "apps" or "boost" or "check" or "health" or "tools" ? 8 : 2);
                    SaveWindowPng(panel, Path.Combine(dir, $"panel-{page}.png"));
                    if (page == "widgets") SaveElementPng(panel.PageWidgets, Path.Combine(dir, "panel-widgets-full.png"));
                    if (page == "gpu") SaveElementPng(panel.PageGpu, Path.Combine(dir, "panel-gpu-full.png"));
                }
                panel.Close();

                var sample = new SessionStats
                {
                    Game = "Battlefield™ 6", Exe = "bf6", Start = DateTime.Now.AddMinutes(-94), End = DateTime.Now,
                    AvgFps = 142, Low1 = 61, Stutters = 7, MaxGpuTemp = 71, MaxCpuTemp = 83, AvgGpuLoad = 97, AvgCpuLoad = 46,
                    AvgPing = 38, MaxPing = 240, PingSpikes = 2, GamePing = true,
                    StutterCauses = new() { ["«OneDrive» استعمل 22% من المعالج بنفس اللحظة"] = 4, ["الهارد كان مشغول (91%) — غالباً اللعبة عم تحمّل"] = 3 },
                };
                var prev = new SessionStats { Exe = "bf6", Start = DateTime.Now.AddDays(-1), AvgFps = 131, Low1 = 66 };
                var report = new SessionReportWindow(sample, prev, _settings) { WindowStartupLocation = WindowStartupLocation.Manual, Left = 60, Top = 40 };
                report.Show();
                Pump(1.5);
                SaveWindowPng(report, Path.Combine(dir, "report.png"));
                report.Close();
            }
            catch (Exception ex) { Log(ex); }
            ExitApp();
            if (File.Exists(backup)) File.Copy(backup, Settings.FilePath, true); // test changes never stick
        };
        t.Start();
    }

    /// <summary>Draws every widget kind (and every style of the full card) on a wallpaper-like background.</summary>
    static void WidgetShots(string dir, WidgetData data)
    {
        var sets = new List<(string name, List<WidgetConfig> list)>
        {
            ("widgets-kinds.png", WidgetKinds.All.Select(k => WidgetConfig.Create(k.Id)).ToList()),
            ("widgets-styles.png", WidgetKinds.Styles.Select((st, i) =>
            {
                var c = WidgetConfig.Create(i % 2 == 0 ? "Dashboard" : "Gauges");
                c.Style = st.Id;
                c.Accent = WidgetKinds.Accents[i % WidgetKinds.Accents.Length].Hex;
                if (st.Id == "Light") { c.TextColor = "#1F2937"; c.Background = "#F8FAFC"; c.Opacity = 0.9; }
                return c;
            }).ToList()),
        };
        foreach (var (name, list) in sets)
        {
            var wrap = new System.Windows.Controls.WrapPanel { Width = 1400, FlowDirection = FlowDirection.LeftToRight };
            foreach (var c in list)
            {
                var v = new WidgetView(c) { VerticalAlignment = VerticalAlignment.Top };
                v.Update(data); v.Update(data);
                wrap.Children.Add(v);
            }
            var root = new System.Windows.Controls.Border
            {
                Padding = new Thickness(20), Child = wrap,
                Background = new System.Windows.Media.LinearGradientBrush(System.Windows.Media.Color.FromRgb(0x1B, 0x2A, 0x4A), System.Windows.Media.Color.FromRgb(0x5B, 0x2A, 0x3A), 30),
            };
            root.Measure(new Size(double.PositiveInfinity, double.PositiveInfinity));
            root.Arrange(new Rect(root.DesiredSize));
            root.UpdateLayout();
            var rtb = new System.Windows.Media.Imaging.RenderTargetBitmap((int)root.ActualWidth, (int)root.ActualHeight, 96, 96, System.Windows.Media.PixelFormats.Pbgra32);
            rtb.Render(root);
            var enc = new System.Windows.Media.Imaging.PngBitmapEncoder();
            enc.Frames.Add(System.Windows.Media.Imaging.BitmapFrame.Create(rtb));
            using var f = File.Create(Path.Combine(dir, name));
            enc.Save(f);
        }
    }

    /// <summary>Copies the window's pixels from the screen (exactly what the user sees).</summary>
    /// <summary>Draws the window's content straight from WPF (works even when the display is asleep or covered).</summary>
    /// <summary>A whole page, also the part scrolled out of view.</summary>
    static void SaveElementPng(FrameworkElement e, string path)
    {
        double w = e.ActualWidth, h = e.ActualHeight;
        var rtb = new System.Windows.Media.Imaging.RenderTargetBitmap((int)Math.Ceiling(w), (int)Math.Ceiling(h), 96, 96, System.Windows.Media.PixelFormats.Pbgra32);
        var dv = new System.Windows.Media.DrawingVisual();
        using (var dc = dv.RenderOpen())
        {
            dc.DrawRectangle((System.Windows.Media.Brush)Current.Resources["Bg"], null, new Rect(0, 0, w, h));
            // The brush draws right-to-left pages mirrored; flip them back.
            if (e.FlowDirection == FlowDirection.RightToLeft && e is not Window) dc.PushTransform(new System.Windows.Media.ScaleTransform(-1, 1, w / 2, 0));
            dc.DrawRectangle(new System.Windows.Media.VisualBrush(e) { Stretch = System.Windows.Media.Stretch.None, AlignmentX = System.Windows.Media.AlignmentX.Left, AlignmentY = System.Windows.Media.AlignmentY.Top }, null, new Rect(0, 0, w, h));
        }
        rtb.Render(dv);
        var enc = new System.Windows.Media.Imaging.PngBitmapEncoder();
        enc.Frames.Add(System.Windows.Media.Imaging.BitmapFrame.Create(rtb));
        using var f = File.Create(path);
        enc.Save(f);
    }

    static void SaveWindowPng(Window w, string path)
    {
        w.UpdateLayout();
        var root = (FrameworkElement)w.Content;
        var m = root.Margin;
        double width = root.ActualWidth + m.Left + m.Right, height = root.ActualHeight + m.Top + m.Bottom;
        var dpi = System.Windows.Media.VisualTreeHelper.GetDpi(w);
        var rtb = new System.Windows.Media.Imaging.RenderTargetBitmap(
            (int)Math.Ceiling(width * dpi.DpiScaleX), (int)Math.Ceiling(height * dpi.DpiScaleY),
            96 * dpi.DpiScaleX, 96 * dpi.DpiScaleY, System.Windows.Media.PixelFormats.Pbgra32);
        var dv = new System.Windows.Media.DrawingVisual();
        using (var dc = dv.RenderOpen())
        {
            dc.DrawRectangle(w.Background, null, new Rect(0, 0, width, height));
            // The window mirrors right-to-left content itself; undo that so the picture reads like the screen.
            bool rtl = root.FlowDirection == FlowDirection.RightToLeft;
            if (rtl) dc.PushTransform(new System.Windows.Media.ScaleTransform(-1, 1, width / 2, 0));
            dc.DrawRectangle(new System.Windows.Media.VisualBrush(root) { Stretch = System.Windows.Media.Stretch.None },
                null, new Rect(rtl ? m.Right : m.Left, m.Top, root.ActualWidth, root.ActualHeight));
            if (rtl) dc.Pop();
        }
        rtb.Render(dv);
        var enc = new System.Windows.Media.Imaging.PngBitmapEncoder();
        enc.Frames.Add(System.Windows.Media.Imaging.BitmapFrame.Create(rtb));
        using var fs = File.Create(path);
        enc.Save(fs);
    }

    // ---------- Game-server detection check (--nettest <dir>) ----------
    // Treats the busiest network process as "the game" and reports what server it picks and how ping behaves.

    void NetTest(string dir)
    {
        _timer!.Stop();
        Directory.CreateDirectory(dir);
        var log = new StringBuilder();
        int n = 0, pid = 0;
        var totals = new Dictionary<int, long>();
        var t = new DispatcherTimer { Interval = TimeSpan.FromSeconds(1) };
        t.Tick += (_, _) =>
        {
            n++;
            if (n <= 4)
            {
                foreach (var kv in _etw.DrainNet()) { totals.TryGetValue(kv.Key, out var sum); totals[kv.Key] = sum + kv.Value.Rx + kv.Value.Tx; }
                if (n == 4)
                {
                    pid = totals.Where(kv => kv.Key != Environment.ProcessId && kv.Key > 4).OrderByDescending(kv => kv.Value).Select(kv => kv.Key).FirstOrDefault();
                    _fg = new ForegroundInfo(pid, ProcessNames.Name(pid), "", default, true, true);
                    log.AppendLine($"watching pid {pid} {ProcessNames.Name(pid)} ({totals.GetValueOrDefault(pid)} bytes in 4s)");
                }
                return;
            }
            _fg = new ForegroundInfo(pid, ProcessNames.Name(pid), "", default, true, true);
            UpdateGameServer();
            var net = _net!.Latest;
            var v = net.Active(_settings);
            log.AppendLine($"t={n,2} server={_gameServer} measuring={net.GameMeasuring} approx={net.GameApprox} unreachable={net.GameUnreachable} game={v.Game} ms={v.Ms} host={net.PingMs}");
            if (n < 34) return;
            t.Stop();
            log.AppendLine("addr payload sample: " + _etw.AddrTypeSample);
            log.AppendLine("ETW running: " + _etw.IsRunning + " " + _etw.Error);
            File.WriteAllText(Path.Combine(dir, "nettest.txt"), log.ToString());
            ExitApp();
        };
        t.Start();
    }

    // ---------- Dual-network check (--dualtest <dir> [seconds]): who goes through the local proxy ----------

    void DualTest(string dir, int seconds)
    {
        _timer!.Stop();
        Directory.CreateDirectory(dir);
        var log = new StringBuilder();
        var dual = new DualNet(_settings);
        log.AppendLine("lines: " + string.Join(" | ", DualNet.DetectLines().Select(l => $"{l.Name} {l.Local} wifi={l.Wifi}")));
        log.AppendLine("vpn active: " + DualNet.VpnActive());
        log.AppendLine("start: " + dual.Start(requireTwoLines: false) + " " + dual.Error);
        _ = Task.Run(async () =>
        {
            try
            {
                await Task.Delay(1500);
                using var http = new System.Net.Http.HttpClient { Timeout = TimeSpan.FromSeconds(15) };
                var sw = System.Diagnostics.Stopwatch.StartNew();
                var text = await http.GetStringAsync("http://www.msftconnecttest.com/connecttest.txt");
                lock (log) log.AppendLine($"http via system proxy: '{text}' in {sw.ElapsedMilliseconds} ms");
                sw.Restart();
                var page = await http.GetStringAsync("https://www.cloudflare.com/cdn-cgi/trace");
                lock (log) log.AppendLine($"https via system proxy: {page.Split('\n').FirstOrDefault(l => l.StartsWith("ip="))} in {sw.ElapsedMilliseconds} ms");
            }
            catch (Exception ex) { lock (log) log.AppendLine("request failed: " + ex.Message); }
        });
        var t = new DispatcherTimer { Interval = TimeSpan.FromSeconds(seconds) };
        t.Tick += (_, _) =>
        {
            t.Stop();
            lock (dual.Clients) log.AppendLine("clients: " + string.Join(", ", dual.Clients.Select(kv => $"{kv.Key}×{kv.Value}")));
            log.AppendLine("bytes per line: " + string.Join(", ", dual.Lines.Append(dual.Fallback).Select(l => $"{l.Name}={l.Bytes / 1024} KB")));
            dual.Stop();
            using (var k = Microsoft.Win32.Registry.CurrentUser.OpenSubKey(@"Software\Microsoft\Windows\CurrentVersion\Internet Settings"))
                log.AppendLine("after stop AutoConfigURL=" + (k?.GetValue("AutoConfigURL") ?? "(none)") + " ProxyEnable=" + k?.GetValue("ProxyEnable"));
            lock (log) File.WriteAllText(Path.Combine(dir, "dualtest.txt"), log.ToString());
            ExitApp();
        };
        t.Start();
    }

    // ---------- Game mode check (--boosttest <dir>): freeze and unfreeze Notepad with a stand-in "game" ----------

    /// <summary>
    /// --aitest &lt;out&gt; &lt;game&gt; &lt;question&gt; [image.jpg]: finds the game's wiki, then (if a key is saved) asks Gemini.
    /// Writes everything to the file. The key itself is never written.
    /// </summary>
    async void AiTest(string outFile, string game, string question, string? imagePath)
    {
        var log = new StringBuilder();
        void L(string x) { lock (log) { log.AppendLine(x); File.WriteAllText(outFile, log.ToString()); } }
        try
        {
            Settings.NoSave = true;
            GameAssistant.Trace = L;
            if (Environment.GetEnvironmentVariable("VITRIO_AIMODEL") is { Length: > 0 } force) { _settings.AiAutoModel = false; _settings.AiModel = force; }
            if (Environment.GetEnvironmentVariable("VITRIO_LOOK") is { Length: > 0 } looks)
            {
                // What the companion makes of these pictures, one after the other, with its notes growing.
                var memory = new AiChat { Notes = new() };
                var watcher = new Watcher();
                foreach (var file in looks.Split('|'))
                {
                    using var from = System.Drawing.Image.FromFile(file);
                    var small = GameAssistant.Pack(from, 1024, 70);
                    var clock = System.Diagnostics.Stopwatch.StartNew();
                    using var most = new CancellationTokenSource(TimeSpan.FromSeconds(26));
                    try
                    {
                        var g = await GameAssistant.Look(new Settings { AiKey = _settings.AiKey, AiTalk = question }, game, small, memory, watcher, most.Token);
                        var move = watcher.Take(g, DateTime.Now, question);
                        memory.Notes.Add(new AiNote(DateTime.Now, $"[{g.Place}] {g.Note}"));
                        L($"{Path.GetFileName(file)} {small.Length / 1024} KB {clock.Elapsed.TotalSeconds:0.0} s: {g} → {move}");
                    }
                    catch (Exception e) { L($"{Path.GetFileName(file)} {clock.Elapsed.TotalSeconds:0.0} s ✗ {e.Message}"); }
                }
                return;
            }
            if (Environment.GetEnvironmentVariable("VITRIO_WATCH")?.Split('|') is { Length: 3 } w)
            {
                using var most = new CancellationTokenSource(TimeSpan.FromSeconds(55));
                await GameAssistant.TryWatching(_settings, new AiVideo { Id = w[0], From = int.Parse(w[1]), Seconds = int.Parse(w[2]), Part = w[1] == "0" ? 0 : 1 }, game, question, L, most.Token);
                return;
            }
            L("models: " + string.Join(", ", await GameAssistant.Models(_settings)));
            using var cts = new CancellationTokenSource(TimeSpan.FromSeconds(180));
            var sw = System.Diagnostics.Stopwatch.StartNew();
            string? host = game == "-" ? null : await GameAssistant.FindWiki(_settings, game, "", cts.Token);
            L($"wiki: {host ?? "(none)"} in {sw.ElapsedMilliseconds} ms");
            if (host != null)
            {
                sw.Restart();
                string? text = await GameAssistant.LookUp(_settings, game, "", question, cts.Token);
                L($"lookup '{question}': {(text == null ? "nothing" : text.Length + " chars")} in {sw.ElapsedMilliseconds} ms");
                if (text != null) L(text.Length > 1500 ? text[..1500] + " …" : text);
            }
            sw.Restart();
            var (img, black) = imagePath != null ? (File.ReadAllBytes(imagePath), false) : ((byte[]?)null, false); // never the real screen: it would be sent
            L($"image: {(img?.Length ?? 0) / 1024} KB black={black} in {sw.ElapsedMilliseconds} ms");
            if (question != "-" && !GameAssistant.HasKey(_settings)) { L("no key saved: skipping Gemini"); return; }
            sw.Restart();
            // VITRIO_GUIDE: a YouTube playlist or video to answer from.
            AiGuide? guide = null;
            if (Environment.GetEnvironmentVariable("VITRIO_GUIDE") is { Length: > 0 } link)
            {
                guide = await YouTube.Load(link, cts.Token);
                L($"guide: «{guide.Title}» {guide.Videos.Count} videos in {sw.ElapsedMilliseconds} ms, {YouTube.Clock(guide.Videos.Sum(v => v.Seconds))} in all");
                foreach (var v in guide.Videos.Take(5).Concat(guide.Videos.Skip(5).TakeLast(2))) L($"  {v.Id} {YouTube.Clock(v.Seconds)} {v.Title}");
                if (question == "-") return;
                sw.Restart();
            }
            // Several questions separated by | are asked side by side.
            await Task.WhenAll(question.Split('|').Select(async q =>
            {
                var chat = new List<AiTurn> { new() { User = true, Text = q, Image = img } };
                long first = -1;
                var run = new AiRun { Memory = new AiChat { Guide = guide }, Note = n => L("note: " + n) };
                var seen = new StringBuilder(); // what the chat window would show while it's written
                try
                {
                    string answer = await GameAssistant.Ask(_settings, game, "", chat, "explain",
                        t => { if (first < 0) first = sw.ElapsedMilliseconds; if (t == GameAssistant.StartOver) seen.Clear(); else seen.Append(t); }, st => L("status: " + st), cts.Token,
                        run);
                    if (run.Clip is { } c) L($"clip: {c.Title} {c.Time} {c.Link}");
                    foreach (var from in run.Sources) L($"source: {from.Kind} {from.Title} {from.Link}");
                    if (seen.ToString() != answer) L($"MISMATCH: streamed '{seen}'");
                    L($"model: {GameAssistant.ModelInUse} first text {first} ms, total {sw.ElapsedMilliseconds} ms\nQ: {q}\nanswer:\n{answer}\n----");
                }
                catch (Exception ex) { L($"Q: {q}\nERROR: {ex.Message}\n----"); }
            }));
        }
        catch (Exception ex) { L("ERROR: " + ex.Message); }
        finally { ExitApp(); }
    }

    /// <summary>
    /// --booktest &lt;out&gt; &lt;game&gt; &lt;most pages&gt; &lt;most lots to translate&gt; [question…]: saves a game's pages (needs VITRIO_CHATS), puts
    /// some into Arabic, and answers the questions from the file alone.
    /// </summary>
    /// <summary>Saved games from end to end with pages of our own and a stand-in for Google: nothing leaves this PC.</summary>
    async Task BookCheck(Action<string> L)
    {
        void Check(string what, bool ok) => L((ok ? "ok    " : "WRONG ") + what);
        async Task<bool> Until(Func<bool> ok, double seconds) { for (var c = System.Diagnostics.Stopwatch.StartNew(); c.Elapsed.TotalSeconds < seconds; await Task.Delay(100)) if (ok()) return true; return ok(); }
        bool down = Environment.GetEnvironmentVariable("VITRIO_DOWN") != null; // the second run: Google is gone, everything else stays
        var s = new Settings { AiKey = "test" };
        AiRun run = new();
        async Task<string> Ask(string question, string game = "Test Game") { run = new AiRun(); try { return await Task.Run(() => GameAssistant.Ask(s, game, game == "Test Game" ? "test" : "nothing", new List<AiTurn> { new() { User = true, Text = question } }, "full", _ => { }, _ => { }, default, run)); } catch (Exception e) { return "✗ " + e.Message; } }

        if (down)
        {
            string gone = await Ask("كيف بغلب Dung Defender؟");
            L("  " + gone.Replace("\n", " / "));
            Check("Google gone: answers from the saved pages", gone.Contains("الضربة الثالثة") && run.Offline);
            Check("a game with nothing saved: says what's wrong", (await Ask("كيف بغلب Dung Defender؟", "Unknown Thing")).StartsWith("✗") && !run.Offline);
            return;
        }

        Check("microphone off at first", !new Settings().AiMic && !new Settings().AiOffline);
        var (text, kinds) = WikiText.Clean("{{Infobox|health=700|image=a.png}}\n'''Dung Defender''' is a [[Bosses|boss]].<ref>x</ref>\n== Strategy ==\n* Jump over the {{Color|red|balls}}.\n[[Category:Bosses]]");
        Check("cleans a wiki page: " + text.Replace("\n", " / "), text.Contains("700") && text.Contains("is a boss") && text.Contains("Jump over") && !text.Contains("[[") && !text.Contains("{{") && !text.Contains("a.png") && kinds.Contains("Bosses"));

        var b = GameBook.Begin("Test Game", "test");
        var other = GameBook.Begin("Other Game", "other");
        string Page(string t, string x, int r = 20) => System.Text.Json.JsonSerializer.Serialize(new BookPage { T = t, U = "https://example.org/" + t, X = x, R = r });
        string strategy = "Dung Defender is a boss in the Royal Waterways. Weak to fire. Dodge the third hit, then attack.\n";
        File.WriteAllText(Path.Combine(b.Dir, "pages.jsonl"), string.Join('\n', Page("Dung Defender", strategy), Page("Forgotten Page", "It is left out the first time. " + strategy), Page("Never Translated", "This one never comes back from the model. " + strategy),
            Page("Long Page", string.Concat(Enumerable.Repeat(strategy, 90))), Page("Map", "Buy the map from the man with the hat. " + strategy), Page("Patch 1.2", "Fixes.", 0)));
        File.WriteAllText(Path.Combine(other.Dir, "pages.jsonl"), Page("Else", strategy));
        // The power went while a line was being written.
        File.WriteAllText(Path.Combine(b.Dir, "arabic.jsonl"), "\n" + System.Text.Json.JsonSerializer.Serialize(new BookCard { U = "https://example.org/Map", T = "الخريطة", N = new() { "الخريطة", "Map" }, X = "المكان: عند الرجل." }) + "\n{\"U\":\"https://example.org/Dung De");
        (b.Info.Host, b.Info.WikiDone, b.Info.GuidesDone, b.Info.AnswersDone, b.Info.Pages) = ("example.org", true, true, true, 6);
        b.Save();
        Check("a castle, a staff and a person called Loretta aren't about the people who made the game", GameBook.Rank("Redmane Castle", new() { "Locations" }, 1500) > 10 && GameBook.Rank("Meteorite Staff", new() { "Weapons" }, 1500) > 8
            && GameBook.Rank("Loretta's Greatbow", new() { "Spells" }, 1500) > 8 && GameBook.Rank("Patches", new() { "NPCs" }, 1500) > 10 && GameBook.Rank("Game Version/1.04", new() { "Patch Notes" }, 1500) == 0 && GameBook.Rank("Staff", new() { "Real World" }, 1500) == 0);
        Check("a whole name in a question is the name", BookWords.Whole("وين مفتاح الأكاديمية")("مفتاح الاكاديمية") && BookWords.Whole("كيف بوصل لقصر موغ")("قصر موغ") && !BookWords.Whole("وين القصر")("قصر موغ") && !BookWords.Whole("وين مفتاح باب الأكاديمية")("مفتاح الأكاديمية"));
        Check("a word glued to the front of a name", BookWords.Name(BookWords.Of("وين الطريق لنوكرون"), "نوكرون") > 0.7 && BookWords.Name(BookWords.Of("وين بلايد"), "بلايد") > 0.95 && BookWords.Name(BookWords.Of("وين رادان"), "بلايد") == 0);
        Check("a page that stayed in English or got letters of another language comes again",
            GameBook.Proper("type: Talisman", "TITLE: Dagger Talisman\ntype: Talisman\nweight: 0.8") == null && GameBook.Proper("500,000 runes", "المكافأة: 500,000 ร\u0e39น (Runes) بعد هزيمته") == null
            && GameBook.Proper("japanese: 坩堝羽のタリスマン", "تعويذة ريشة البوتقة (Crucible Feather Talisman).\nاليابانية: 坩堝羽のタリスマン\nالوزن: 0.8 وتباع بألف رون.") == "تعويذة ريشة البوتقة (Crucible Feather Talisman).\nالوزن: 0.8 وتباع بألف رون."
            && GameBook.Proper("x", "سيف (Sword) بكهف قديم.") == "سيف (Sword) بكهف قديم.");
        Check("long pages go in parts and lose nothing", GameBook.Pieces(string.Concat(Enumerable.Repeat(strategy, 90))) is { Count: > 2 } parts && string.Concat(parts).Count(c => c == 'W') == 180);

        bool playing = true;
        BookKeeper.Want(b);
        for (int i = 0; i < 8; i++) { BookKeeper.Tick(s, () => playing); await Task.Delay(150); }
        double[] way = new BookInfo[] { new(), new() { Expected = 1000, Pages = 10 }, new() { Expected = 1000, Pages = 600 }, new() { Expected = 1000, Pages = 1400 }, new() { WikiDone = true }, new() { WikiDone = true, GuidesDone = true } }.Select(x => BookKeeper.Step(x).Part).ToArray();
        Check("the bar only goes forward while pages come, and starts again for the Arabic: " + string.Join(' ', way), way.SequenceEqual(way.OrderBy(x => x)) && way[2] == 0.6 && way[^1] < 1
            && BookKeeper.Step(new BookInfo { WikiDone = true, GuidesDone = true, AnswersDone = true, Pages = 200, Cards = 50 }) == (true, 0.25));
        Check("nothing happens while a game runs", GameBook.Open(b.Dir)!.Info.Cards == 0 && BookKeeper.Now == null);
        playing = false;
        bool done = await Until(() => { BookKeeper.Tick(s, () => playing); return GameBook.Open(b.Dir)!.Info.ArabicDone; }, 30);
        var now = GameBook.Open(b.Dir)!;
        Check($"all in Arabic, also after a cut line ({now.Info.Cards} of 5; one never comes)", done && now.Info.Cards == 4);
        Check("a game nobody asked for is left alone", GameBook.Open(other.Dir)!.Info.Cards == 0);

        s.AiOffline = true;
        string answer = await Ask("كيف بغلب Dung Defender؟");
        Check("offline: the short way first, no small talk", answer.Contains("تفادى يميناً") && answer.Contains("الضربة الثالثة") && !answer.Contains("الجنس") && run.Offline && run.Sources.Count == 1);
        Check("offline: the name written as it sounds", (await Ask("كيف بغلب دنغ ديفندر؟")).Contains("Dung Defender"));
        s.AiKey = "";
        Check("offline works without a key", (await Ask("وين الخريطة؟")).Contains("عند الرجل"));
        s.AiKey = "test";
        Check("offline: a question it can't answer says so", (await Ask("زعيم زقزوق المقرمش")).StartsWith("✗"));
        Check("offline: an unknown game says so", (await Ask("شي", "Unknown Thing")).StartsWith("✗"));
        s.AiOffline = false;
        await Ask("كيف بغلب Dung Defender؟");
        Check("online stays online", !run.Offline);

        // An evening without the internet: only the words on the screen
        using (var game = new System.Windows.Forms.Form { FormBorderStyle = System.Windows.Forms.FormBorderStyle.None, StartPosition = System.Windows.Forms.FormStartPosition.Manual, Bounds = new System.Drawing.Rectangle(0, 0, 960, 540), TopMost = true, ShowInTaskbar = false })
        {
            int n = 0;
            using var big = new System.Drawing.Font("Georgia", 48);
            using var small = new System.Drawing.Font("Georgia", 18);
            game.Paint += (_, p) =>
            {
                p.Graphics.Clear(System.Drawing.Color.FromArgb(20 + n * 31 % 60, 30, 50));
                p.Graphics.FillRectangle(System.Drawing.Brushes.DimGray, n * 97 % 700, 60, 200, 120);
                p.Graphics.DrawString(n % 2 == 0 ? "Dung Defender" : "", small, System.Drawing.Brushes.White, 380, 480);
                p.Graphics.DrawString(n % 2 == 1 ? "YOU DIED" : "", big, System.Drawing.Brushes.IndianRed, 280, 220);
            };
            game.Show();
            b = GameBook.Open(b.Dir)!;
            b.Info.Exe = GameOf(game.Handle).Item2; // this program is the game now
            b.Save();
            var c = new Settings { AiKey = "", AiBuddy = true, AiTalk = "help", AiOffline = true };
            Companion.Front = () => game.Handle;
            Companion.Hurry = 5;
            Companion.Trace = L;
            var v = new Companion(this, c);
            var fg = new ForegroundInfo(Environment.ProcessId, "test", "Test Game", new Native.RECT { Left = 0, Top = 0, Right = 960, Bottom = 540 }, true, true);
            for (var clock = System.Diagnostics.Stopwatch.StartNew(); clock.Elapsed.TotalSeconds < 25 && v.Chat?.Turns.Any(t => t.Auto) != true; await Task.Delay(100))
            {
                v.Tick(fg, false);
                if ((int)(clock.Elapsed.TotalSeconds / 1.5) != n) { n++; game.Invalidate(); }
            }
            Check("without internet it counts the losses and helps by itself", v.Chat is { Place: "Dung Defender" } chat && chat.Turns.Any(t => t.Auto) && chat.Turns[^1].Text.Contains("تفادى يميناً") && chat.Turns[^1].Model == null);
            v.Stop();
        }

        // A book that comes with the program, and the places in it
        MemoryStream Pack(string version, params (string Name, string Text)[] files)
        {
            var to = new MemoryStream();
            using (var zip = new System.IO.Compression.ZipArchive(to, System.IO.Compression.ZipArchiveMode.Create, true))
                foreach (var (name, body) in files.Append(("pack.txt", version))) { using var w = new StreamWriter(zip.CreateEntry(name).Open()); w.Write(body); }
            to.Position = 0;
            return to;
        }
        const string Page1 = "{\"U\":\"https://x.fandom.com/wiki/A\",\"T\":\"Tall Knight\",\"K\":\"wiki\",\"X\":\"A tall knight.\",\"R\":20}", Page2 = "{\"U\":\"https://x.fandom.com/wiki/B\",\"T\":\"Moon Sword\",\"K\":\"wiki\",\"X\":\"A sword.\",\"R\":20}";
        const string Card1 = "{\"U\":\"https://x.fandom.com/wiki/A\",\"T\":\"الفارس الطويل (Tall Knight)\",\"K\":\"wiki\",\"N\":[\"الفارس الطويل\",\"Tall Knight\"],\"X\":\"باختصار: فارس طويل.\\nنقاط الضعف: النار (Fire) بيوجعه 20% زيادة.\\nالمقاومة: البرق.\"}";
        const string Info = "{\"Game\":\"Packed Game\",\"Exe\":\"packed\",\"Host\":\"x.fandom.com\",\"WikiDone\":true,\"GuidesDone\":true,\"AnswersDone\":true,\"Pages\":2,\"Cards\":1}";
        const string Spots = "[\"WorldBosses\",\"Tall Knight\",\"Old Cave\",\"\",\"s\",1000,1000,1,\"Limgrave\",\"Cave Gate\"]\n[\"WorldBosses\",\"Tall Knight\",\"\",\"\",\"s\",3000,1000,0,\"Caelid\",\"Red Rock\"]\n[\"EquipArmaments\",\"Moon Sword\",\"Old Cave\",\"Tall Knight\",\"s\",1000,1000,1,\"Limgrave\",\"Cave Gate\"]\n[\"EquipArmaments\",\"Blade of Mercy\",\"\",\"\",\"u\",50,60,0,\"Siofra River\",\"Well\"]\n";
        string packed = Path.Combine(GameBook.Root, "packed-game");
        BookPack.Unpack(Pack("1", ("pages.jsonl", Page1 + "\n"), ("arabic.jsonl", Card1 + "\n"), ("places.jsonl", Spots), ("book.json", Info)), "packed-game");
        Check("a book that comes along is there", GameBook.Of("Packed Game", "packed") is { Info.Pages: 2 });
        File.AppendAllText(Path.Combine(packed, "pages.jsonl"), "{\"U\":\"https://x.fandom.com/wiki/Mine\",\"T\":\"Mine\",\"K\":\"wiki\",\"X\":\"Mine.\",\"R\":5}\n");
        BookPack.Unpack(Pack("2", ("pages.jsonl", Page1 + "\n" + Page2 + "\n"), ("arabic.jsonl", Card1 + "\n"), ("places.jsonl", Spots), ("book.json", Info)), "packed-game");
        var links = File.ReadLines(Path.Combine(packed, "pages.jsonl")).Where(l => l.Length > 2).ToList();
        Check("a newer one adds what's missing and keeps the rest", links.Count == 3 && links.Any(l => l.Contains("/Mine")) && links.Any(l => l.Contains("/B")) && GameBook.Open(packed)!.Info is { Pages: 3, Cards: 1 });
        async Task<string> Packed(string q) { run = new AiRun(); s.AiOffline = true; try { return await Task.Run(() => GameAssistant.Ask(s, "Packed Game", "packed", new List<AiTurn> { new() { User = true, Text = q } }, "full", _ => { }, _ => { }, default, run)); } catch (Exception e) { return "✗ " + e.Message; } finally { s.AiOffline = false; } }
        MapPointer.Wanted = null;
        string at = await Packed("وين سيف Moon Sword");
        Check("where a thing is: " + at.Replace("\n", " / "), at.Contains("Old Cave") && at.Contains("Tall Knight") && MapPointer.Wanted?.What.Name == "Moon Sword");
        at = await Packed("وين الفارس الطويل");
        Check("where, by its Arabic name, and what it can't stand", at.Contains("Old Cave") && at.Contains("Caelid") && at.Contains("النار"));
        at = await Packed("كم زعيم باللعبة");
        Check("how many bosses", at.Contains("2 ") && at.Contains("1 "));
        at = await Packed("كم زعيم بكايليد");
        Check("how many in one region", at.Contains("Red Rock") && !at.Contains("Old Cave"));
        at = await Packed("شو نقطة ضعف الفارس الطويل");
        Check("a weak point comes from the page", at.Contains("النار") && at.Contains("البرق"));
        at = await Packed("كيف بجيب Blasphemous Blade");
        Check("another blade isn't it", !at.Contains("Mercy"));
        MapPointer.Wanted = null;
        run = new AiRun();
        string shown = "";
        try { at = await Task.Run(() => GameAssistant.Ask(s, "Packed Game", "packed", new List<AiTurn> { new() { User = true, Text = "وين سيف Moon Sword" } }, "full", t => shown += t, _ => { }, default, run)); } catch (Exception e) { at = "✗ " + e.Message; }
        Check("online it gets the exact place and the map points at it: " + at.Replace("\n", " / "), !run.Offline && at.EndsWith(Tr("🗺 افتح خريطة اللعبة وبأشّرلك.")) && shown.EndsWith(Tr("🗺 افتح خريطة اللعبة وبأشّرلك.")) && run.Exact!.Contains("Old Cave") && MapPointer.Wanted?.What.Name == "Moon Sword");
        MapPointer.Wanted = null;
        await BookKeeper.Delete(packed);
        Check("deleted with its places", !File.Exists(Path.Combine(packed, "places.jsonl")) && !File.Exists(Path.Combine(packed, "pack.txt")));
        File.WriteAllText(packed + ".removed", "");
        BookPack.Unpack(Pack("3", ("pages.jsonl", Page1), ("book.json", Info)), "packed-game");
        Check("one that was deleted stays away", !File.Exists(Path.Combine(packed, "book.json")));

        File.WriteAllText(Path.Combine(other.Dir, "mine.txt"), "x");
        await BookKeeper.Delete(other.Dir);
        Check("delete takes only its own files", GameBook.Open(other.Dir) == null && File.Exists(Path.Combine(other.Dir, "mine.txt")) && !File.Exists(Path.Combine(other.Dir, "pages.jsonl")) && GameBook.Of("Test Game", "test") != null);
    }

    /// <summary>
    /// Finds pictures of an open game map on the saved map and draws the pins on them ("picture" or "picture?question"),
    /// answers "q:question" from the places; "live:picture" shows the picture in a window and lets the pointer work on it.
    /// </summary>
    async Task MapTest(string dir, string outDir, string[] what)
    {
        Directory.CreateDirectory(outDir);
        var log = new System.Text.StringBuilder();
        void L(string x) { lock (log) { log.AppendLine(x); File.WriteAllText(Path.Combine(outDir, "map.txt"), log.ToString()); } }
        try
        {
            var sw = System.Diagnostics.Stopwatch.StartNew();
            BookPack.Ready();
            var places = GamePlaces.In(dir);
            L($"places: {places?.All.Count} in {sw.ElapsedMilliseconds} ms");
            var book = GameBook.Open(dir);
            var info = MapInfo.In(dir)!;
            MapFinder? finder = null;
            int no = 0;
            foreach (var w in what)
            {
                if (w.StartsWith("q:"))
                {
                    sw.Restart();
                    var f = places!.Find(w[2..], q => book?.NamesFor(q) ?? Array.Empty<string>());
                    L($"\n=== {w[2..]}  ({sw.Elapsed.TotalMilliseconds:0.0} ms)\n{(f == null ? "—" : places.Say(f))}");
                    continue;
                }
                if (w == "fetch") // the map's pictures from the wiki, as in the public version
                {
                    sw.Restart();
                    var coming = BookPack.FetchMaps(dir, book!.Info.Host);
                    var seen = new List<long>();
                    while (!coming.IsCompleted) { if (BookPack.Loading is { All: > 0 } l) seen.Add(l.Got * 100 / l.All); await Task.Delay(500); }
                    await coming;
                    L($"the bar on the way: {string.Join(' ', seen.Distinct())}; only forward: {seen.SequenceEqual(seen.OrderBy(x => x))}, put away after: {BookPack.Loading == null}");
                    L($"fetched in {sw.Elapsed.TotalSeconds:0} s, still missing {BookPack.MapsMissing(dir).Count}, most memory {System.Diagnostics.Process.GetCurrentProcess().PeakWorkingSet64 / 1048576} MB");
                    continue;
                }
                if (w.StartsWith("live:")) { await MapLive(dir, w[5..], places!, L); continue; }
                if (finder == null)
                {
                    long before = GC.GetTotalMemory(true);
                    sw.Restart();
                    finder = await Task.Run(() => MapFinder.Load(dir, info))!;
                    L($"map pictures ready in {sw.ElapsedMilliseconds} ms, {(GC.GetTotalMemory(true) - before) / 1048576} MB");
                }
                var parts = w.Split('?', 2);
                using var pic = new System.Drawing.Bitmap(parts[0]);
                byte[] Small(int x, int y, int fw, int fh, int tw, int th)
                {
                    using var s = new System.Drawing.Bitmap(tw, th, System.Drawing.Imaging.PixelFormat.Format32bppRgb);
                    using (var g = System.Drawing.Graphics.FromImage(s)) { g.InterpolationMode = System.Drawing.Drawing2D.InterpolationMode.HighQualityBilinear; g.PixelOffsetMode = System.Drawing.Drawing2D.PixelOffsetMode.Half; g.DrawImage(pic, new System.Drawing.Rectangle(0, 0, tw, th), new System.Drawing.Rectangle(x, y, fw, fh), System.Drawing.GraphicsUnit.Pixel); }
                    var d = s.LockBits(new(0, 0, tw, th), System.Drawing.Imaging.ImageLockMode.ReadOnly, s.PixelFormat);
                    var px = new byte[tw * th * 4];
                    System.Runtime.InteropServices.Marshal.Copy(d.Scan0, px, 0, px.Length);
                    s.UnlockBits(d);
                    return MapFinder.Grey(px, tw * th);
                }
                double k = pic.Width / 1920.0;
                var shot = Small(0, 0, pic.Width, pic.Height, MapFinder.W, MapFinder.H);
                double sign = MapFinder.Alike(Small((int)(info.Sign!.X * k), (int)(info.Sign.Y * k), (int)(info.Sign.Side * k), (int)(info.Sign.Side * k), 24, 24), Convert.FromBase64String(info.Sign.Look));
                finder.Zoom = 0;
                sw.Restart();
                var cold = await Task.Run(() => finder.Find(shot));
                double t1 = sw.Elapsed.TotalMilliseconds;
                finder.Zoom = 2.25;
                sw.Restart();
                var warm = await Task.Run(() => finder.Find(shot, false));
                double t2 = sw.Elapsed.TotalMilliseconds, t3 = 0;
                if (warm is { } v0) { sw.Restart(); await Task.Run(() => finder.Follow(shot, v0 with { X = v0.X + 40, Y = v0.Y - 25 })); t3 = sw.Elapsed.TotalMilliseconds; }
                string Of(MapView? v) => v is { } n ? $"{n.Sheet.Layer} x={n.X:0.0} y={n.Y:0.0} zoom={n.Zoom:0.000} fit={n.Score:0.00}" : $"not found (best {finder.Best:0.00})";
                L($"{Path.GetFileName(parts[0])}: sign {sign:0.00}; from nothing: {Of(cold)} {t1:0} ms; usual zoom: {Of(warm)} {t2:0} ms; following {t3:0} ms");
                if (cold is not { } view) continue;
                var f2 = parts.Length > 1 ? places!.Find(parts[1]) : null;
                var face = new MapFace { Width = 1920, Height = 1080 };
                face.Set(places!, view, f2, _settings.AiMapShow, true);
                var all = new System.Windows.Controls.Grid { Width = 1920, Height = 1080, FlowDirection = FlowDirection.LeftToRight };
                all.Children.Add(new System.Windows.Controls.Image { Source = new System.Windows.Media.Imaging.BitmapImage(new Uri(Path.GetFullPath(parts[0]))), Stretch = System.Windows.Media.Stretch.Fill });
                all.Children.Add(face);
                all.Measure(new Size(1920, 1080));
                all.Arrange(new Rect(0, 0, 1920, 1080));
                all.UpdateLayout();
                var img = new System.Windows.Media.Imaging.RenderTargetBitmap(1920, 1080, 96, 96, System.Windows.Media.PixelFormats.Pbgra32);
                img.Render(all);
                var png = new System.Windows.Media.Imaging.PngBitmapEncoder();
                png.Frames.Add(System.Windows.Media.Imaging.BitmapFrame.Create(img));
                using (var to = File.Create(Path.Combine(outDir, $"map-{no++}.png"))) png.Save(to);
                L($"   dots {face.Dots}, names {face.Names}");
            }
        }
        catch (Exception e) { L(e.ToString()); }
        Shutdown();
    }

    /// <summary>The whole pointer at work on a window that shows the picture as if it were the game, moves it, closes and opens the map.</summary>
    async Task MapLive(string dir, string file, GamePlaces places, Action<string> L)
    {
        void Check(string what, bool ok, string more = "") => L((ok ? "ok     " : "WRONG  ") + what + (more == "" ? "" : "  (" + more + ")"));
        using var pic = new System.Drawing.Bitmap(file);
        using var game = new System.Windows.Forms.Form { FormBorderStyle = System.Windows.Forms.FormBorderStyle.None, StartPosition = System.Windows.Forms.FormStartPosition.Manual, Bounds = new System.Drawing.Rectangle(0, 0, 960, 540), TopMost = true, ShowInTaskbar = false };
        typeof(System.Windows.Forms.Control).GetProperty("DoubleBuffered", System.Reflection.BindingFlags.Instance | System.Reflection.BindingFlags.NonPublic)!.SetValue(game, true);
        bool open = false;
        int dx = 0;
        game.Paint += (_, p) =>
        {
            var g = p.Graphics;
            g.Clear(System.Drawing.Color.FromArgb(40, 60, 50));
            if (!open) { g.FillRectangle(System.Drawing.Brushes.DimGray, 300, 200, 200, 120); return; }
            float k = pic.Width / 960f;
            g.InterpolationMode = System.Drawing.Drawing2D.InterpolationMode.HighQualityBilinear;
            g.DrawImage(pic, new System.Drawing.RectangleF(-dx, 0, 960, 540), new System.Drawing.RectangleF(0, 0, pic.Width, pic.Height), System.Drawing.GraphicsUnit.Pixel);
            foreach (var r in new[] { new System.Drawing.RectangleF(865, 10, 80, 85), new System.Drawing.RectangleF(800, 365, 160, 175) }) // the compass and the disk don't move with the map
                g.DrawImage(pic, r, new System.Drawing.RectangleF(r.X * k, r.Y * k, r.Width * k, r.Height * k), System.Drawing.GraphicsUnit.Pixel);
        };
        game.Show();
        var old = MapPointer.Front;
        var seen = new List<string>();
        MapPointer.Front = () => game.Handle;
        MapPointer.Trace = x => { lock (seen) seen.Add(x); };
        var m = new MapPointer(new Settings());
        var fg = new ForegroundInfo(Environment.ProcessId, "eldenring", "ELDEN RING", new Native.RECT { Left = 0, Top = 0, Right = 960, Bottom = 540 }, true, true);
        async Task Wait(double seconds, Func<bool>? until = null)
        {
            var sw = System.Diagnostics.Stopwatch.StartNew();
            for (int i = 0; sw.Elapsed.TotalSeconds < seconds && until?.Invoke() != true; i++) { if (i % 20 == 0) m.Tick(fg, _ => ("ELDEN RING", "eldenring", true)); await Task.Delay(50); }
        }
        int Looks() { lock (seen) return seen.Count; }
        var me = System.Diagnostics.Process.GetCurrentProcess();
        TimeSpan Cpu() { me.Refresh(); return me.TotalProcessorTime; }

        await Wait(3);
        Check("nothing drawn while the map is closed", m.Pins?.IsVisible != true && Looks() == 0);
        var from = Cpu(); await Wait(5); double closed = (Cpu() - from).TotalMilliseconds / 50;
        L($"       closed: {closed:0.0}% of one core");
        open = true; game.Invalidate();
        var clock = System.Diagnostics.Stopwatch.StartNew();
        await Wait(9, () => m.Pins is { IsVisible: true, Face.Dots: > 0 });
        Check("the map is open: pins", m.Pins is { IsVisible: true } p1 && p1.Face.Dots > 0, $"{clock.ElapsedMilliseconds} ms, {m.Pins?.Face.Dots} dots");
        await Wait(1.5);
        Check("names when it stands still", m.Pins?.Face.Names > 0, $"{m.Pins?.Face.Names}");
        int looks = Looks(); from = Cpu(); await Wait(4);
        Check("its own drawing doesn't disturb it", Looks() - looks < 4 && m.Pins?.Face.Names > 0, $"{Looks() - looks} looks, {(Cpu() - from).TotalMilliseconds / 40:0.0}% of one core");
        looks = Looks(); from = Cpu();
        for (int i = 0; i < 40; i++) { dx += 4; game.Invalidate(); await Task.Delay(33); }
        L($"       moving: {Looks() - looks} looks in 1.3 s, {(Cpu() - from).TotalMilliseconds / 13.2:0}% of one core");
        await Wait(1.2);
        string last; lock (seen) last = seen[^1];
        Check("follows when it's moved", m.Pins is { IsVisible: true } && !last.Contains("not found"), last);
        MapPointer.Wanted = (dir, places.Find("وين Moonveil")!);
        await Wait(1);
        Check("still there with something asked for", m.Pins is { IsVisible: true });
        MapPointer.Wanted = null;
        open = false; game.Invalidate();
        clock.Restart(); await Wait(4, () => m.Pins?.IsVisible != true);
        Check("gone when the map closes", m.Pins?.IsVisible != true, $"{clock.ElapsedMilliseconds} ms");
        dx = 0; open = true; game.Invalidate();
        clock.Restart(); await Wait(6, () => m.Pins?.IsVisible == true);
        Check("back when it opens again", m.Pins?.IsVisible == true, $"{clock.ElapsedMilliseconds} ms");
        fg = fg with { IsGame = false };
        await Wait(3, () => m.Pins?.IsVisible != true);
        Check("gone when another window is in front", m.Pins?.IsVisible != true);
        lock (seen) foreach (var x in seen.Take(6)) L("       " + x);
        m.Leave();
        MapPointer.Front = old; MapPointer.Trace = null;
    }

    async Task BookTest(string outFile, string game, int pages, int lots, string[] questions)
    {
        var log = new StringBuilder();
        void L(string x) { lock (log) { log.AppendLine(x); File.WriteAllText(outFile, log.ToString()); } }
        try
        {
            if (AiChats.TestRoot == null) { L("VITRIO_CHATS isn't set"); return; }
            GameAssistant.Trace = L;
            if (game == "check") { await BookCheck(L); return; }
            var b = GameBook.Begin(game, "");
            using var cts = new CancellationTokenSource(TimeSpan.FromSeconds(double.Parse(Environment.GetEnvironmentVariable("VITRIO_SECS") ?? "50")));
            var sw = System.Diagnostics.Stopwatch.StartNew();
            try
            {
                if (pages > 0) await b.Fetch(_settings, () => Task.CompletedTask, () => { }, pages, cts.Token);
                L($"fetched: {b.Info.Pages} pages of {b.Info.Expected}, {b.Size / 1024} KB in {sw.Elapsed.TotalSeconds:0.0} s, wiki {b.Info.WikiDone} guides {b.Info.GuidesDone} answers {b.Info.AnswersDone}; worth translating {b.Worthy()}");
                sw.Restart();
                if (lots > 0) await b.Translate(GameAssistant.Key(_settings)!, () => Task.CompletedTask, () => { }, lots, cts.Token);
                L($"arabic: {b.Info.Cards} in {sw.Elapsed.TotalSeconds:0.0} s, {b.Size / 1024} KB");
            }
            catch (Exception e) { L($"stopped after {sw.Elapsed.TotalSeconds:0.0} s, {b.Info.Pages} pages, {b.Info.Cards} cards: {e.GetType().Name} {e.Message}"); }
            foreach (var file in (Environment.GetEnvironmentVariable("VITRIO_OCR") ?? "").Split('|', StringSplitOptions.RemoveEmptyEntries))
                await Task.Run(async () =>
                {
                    var bytes = File.ReadAllBytes(file);
                    using var from = System.Drawing.Image.FromFile(file);
                    var small = GameAssistant.Pack(from, 1600, 85);
                    for (int i = 0; i < 3; i++)
                    {
                        var c = System.Diagnostics.Stopwatch.StartNew();
                        var used = System.Diagnostics.Process.GetCurrentProcess().TotalProcessorTime;
                        var g = b.Look(small);
                        L($"{Path.GetFileName(file)}: {c.ElapsedMilliseconds} ms, {(System.Diagnostics.Process.GetCurrentProcess().TotalProcessorTime - used).TotalMilliseconds:0} ms of processor → {g}");
                    }
                    L("  read: " + string.Join(" / ", ScreenText.Read(small)));
                    // The whole way with a picture and no internet
                    var run = new AiRun { Note = n => L("note: " + n) };
                    try { L("asked with it: " + await GameAssistant.Ask(_settings, game, "", new List<AiTurn> { new() { User = true, Text = "شو لازم اعمل هون؟", Image = small } }, "full", _ => { }, st => L("status: " + st), cts.Token, run) + $"\noffline={run.Offline}"); }
                    catch (Exception e) { L("asked with it: ✗ " + e.Message); }
                });
            if (Environment.GetEnvironmentVariable("VITRIO_STRIP") is { } picture)
            {
                // What the player sees when it answers without the internet, small and large.
                using var front = new System.Windows.Forms.Form { FormBorderStyle = System.Windows.Forms.FormBorderStyle.None, StartPosition = System.Windows.Forms.FormStartPosition.Manual, Bounds = new System.Drawing.Rectangle(0, 0, 960, 540), ShowInTaskbar = false };
                front.Show();
                foreach (bool little in new[] { true, false })
                {
                    var w = new AssistantWindow(new Settings { AiKey = "test", AiOffline = true, AiSmall = little }, () => { }, front.Handle, game, "", AiChats.Load(game + little, ""), null, false, () => { }) { ShowActivated = false };
                    w.Show();
                    await Task.Delay(700);
                    await w.Ask(questions[0]);
                    await Task.Delay(700);
                    SaveElementPng((FrameworkElement)w.Content, picture.Replace(".png", little ? "-small.png" : "-large.png"));
                    w.Close();
                }
            }
            foreach (var q in questions)
            {
                sw.Restart();
                var (ask, place) = q.Split('@') is { Length: 2 } two ? (two[0], two[1]) : (q, null);
                string? a;
                try { a = place != null ? b.Answer(ask, place, null) : GameAssistant.FromBook(b, new AiTurn { User = true, Text = ask }, new AiRun()); }
                catch (InvalidOperationException) { a = null; }
                L($"Q: {q}  ({sw.ElapsedMilliseconds} ms)\n{a ?? "(nothing)"}\n----");
            }
        }
        catch (Exception ex) { L("ERROR: " + ex); }
        finally { ExitApp(); }
    }

    /// <summary>
    /// --chattest &lt;out&gt; &lt;game&gt; &lt;a.jpg&gt; &lt;question&gt; &lt;b.jpg&gt; &lt;question&gt;: asks, saves, reads the chat back from disk as after
    /// a restart, and asks again with another picture. Needs VITRIO_CHATS, so the real chats aren't touched.
    /// </summary>
    async void ChatTest(string outFile, string game, string imgA, string askA, string imgB, string askB)
    {
        var log = new StringBuilder();
        void L(string x) { lock (log) { log.AppendLine(x); File.WriteAllText(outFile, log.ToString()); } }
        try
        {
            if (AiChats.TestRoot == null) { L("VITRIO_CHATS isn't set"); return; }
            Settings.NoSave = true;
            GameAssistant.Trace = x => { if (!x.StartsWith("  data")) L(x); };
            using var cts = new CancellationTokenSource(TimeSpan.FromSeconds(100));
            foreach (var (img, ask) in new[] { (imgA, askA), (imgB, askB) })
            {
                var chat = AiChats.Load(game, "test.exe");
                L($"loaded {chat.Turns.Count} lines from {Path.GetFileName(chat.Dir)}");
                chat.Turns.Add(new AiTurn { User = true, Text = ask, Image = img == "-" ? null : File.ReadAllBytes(img) });
                var sw = System.Diagnostics.Stopwatch.StartNew();
                string answer = await GameAssistant.Ask(_settings, game, "", chat.Turns, "explain", _ => { }, st => L("status: " + st), cts.Token);
                var (text, marks) = GameAssistant.SplitMarks(answer);
                chat.Turns.Add(new AiTurn { Text = text, Marks = marks.Count > 0 ? marks : null, Model = GameAssistant.ModelInUse });
                L($"saved: {AiChats.Save(chat, chat.Turns) ?? "ok"}  ({sw.ElapsedMilliseconds} ms, {GameAssistant.ModelInUse})\nQ: {ask}\nA: {text}\nmarks: {string.Join(" ; ", marks)}\n----");
            }
            // Deleting takes that game's chat only, and nothing outside the chats folder.
            var other = AiChats.Load("Other: Game?", "other.exe");
            other.Turns.Add(new AiTurn { User = true, Text = "x" });
            AiChats.Save(other, other.Turns);
            L("chats: " + string.Join(", ", AiChats.List().Select(c => $"{c.Game} {c.Questions}q {c.Size / 1024}KB")));
            L("same program, new title → " + AiChats.Load(game + " v1.2", "test.exe").Game);
            AiChats.Delete(other.Dir);
            AiChats.Delete(Path.GetDirectoryName(AiChats.Root)!);
            L("after delete: " + string.Join(", ", AiChats.List().Select(c => $"{c.Game} {c.Questions}q")));
        }
        catch (Exception ex) { L("ERROR: " + ex); }
        finally { ExitApp(); }
    }

    /// <summary>
    /// The companion without a real game: when it speaks, a whole evening against a stand-in for Google (VITRIO_AIAPI)
    /// with a small window of our own as the game, and what it costs the processor. Pictures of our own drawings only.
    /// </summary>
    async Task BuddyTest(string dir)
    {
        Directory.CreateDirectory(dir);
        var log = new StringBuilder();
        void L(string x) { lock (log) { log.AppendLine(x); File.WriteAllText(Path.Combine(dir, "buddytest.txt"), log.ToString()); } }
        void Check(string what, bool ok) => L((ok ? "ok    " : "WRONG ") + what);
        System.Windows.Forms.Form? game = null;
        try
        {
            if (Environment.GetEnvironmentVariable("VITRIO_BENCH") is { Length: > 0 } title)
            {
                // Beside a window that draws as fast as it can: which seconds had the figure in them, on the clock both share.
                var hwnd = System.Diagnostics.Process.GetProcesses().FirstOrDefault(p => p.MainWindowTitle == title)?.MainWindowHandle ?? IntPtr.Zero;
                L("window " + (hwnd != IntPtr.Zero) + " front " + (Native.GetForegroundWindow() == hwnd));
                var over = new BuddyWindow(new Settings());
                over.Place(new Native.RECT { Left = 0, Top = 0, Right = System.Windows.Forms.Screen.PrimaryScreen!.Bounds.Width, Bottom = System.Windows.Forms.Screen.PrimaryScreen.Bounds.Height });
                for (int round = 0; round < 2; round++)
                    foreach (var phase in new[] { "none", "Watch", "none", "Search", "none", "pictures" })
                    {
                        if (phase is "none") over.Hide(); else { over.Feel(phase == "Search" ? BuddyMood.Search : BuddyMood.Watch); over.Show(); }
                        await Task.Delay(400);
                        L($"phase {phase} {System.Diagnostics.Stopwatch.GetTimestamp()}");
                        for (int i = 0; i < 3; i++)
                        {
                            if (phase == "pictures")
                            {
                                var done = new TaskCompletionSource<string>();
                                new Thread(() => { var c = System.Diagnostics.Stopwatch.StartNew(); long at = System.Diagnostics.Stopwatch.GetTimestamp(); var j = GameAssistant.Capture(hwnd, out _, 1024, 70); if (j != null) GameAssistant.Sketch(j); done.SetResult($"picture {at} {System.Diagnostics.Stopwatch.GetTimestamp()} {c.ElapsedMilliseconds} ms"); }) { Priority = ThreadPriority.Lowest, IsBackground = true }.Start();
                                L(await done.Task);
                            }
                            await Task.Delay(1000);
                        }
                        L($"end {phase} {System.Diagnostics.Stopwatch.GetTimestamp()}");
                    }
                over.Close();
                return;
            }

            // 1. When it speaks
            var t0 = new DateTime(2026, 1, 1, 20, 0, 0);
            Glance G(string state, string place = "Malenia", string say = "", bool retry = false, bool stuck = false) => new(state, place, "note", retry, stuck, say);
            var w = new Watcher();
            Check("two losses: quiet", !w.Take(G("dead"), t0, "help").Help && !w.Take(G("fight"), t0.AddMinutes(1), "help").Help && !w.Take(G("dead"), t0.AddMinutes(2), "help").Help);
            w.Take(G("fight"), t0.AddMinutes(3), "help");
            Check("third loss: helps", w.Take(G("dead"), t0.AddMinutes(4), "help").Help);
            w.Take(G("fight"), t0.AddMinutes(5), "help");
            Check("fourth: not again", !w.Take(G("dead"), t0.AddMinutes(6), "help").Help);
            Check("dead twice in a row counts once", w.Tries == 4 && !w.Take(G("dead"), t0.AddMinutes(6.5), "help").Help && w.Tries == 4);
            Check("win after a fight: cheers at once", w.Take(G("win", say: "Nice!"), t0.AddMinutes(7), "help") is { Cheer: true, Say: "Nice!" });
            Check("same win screen: quiet", w.Take(G("win", say: "Nice again!"), t0.AddMinutes(8), "help").Say == "");
            Check("tip too soon: quiet", w.Take(G("playing", "Haligtree", "Look up"), t0.AddMinutes(8.2), "help").Say == "");
            Check("a new place: says it soon", w.Take(G("playing", "Haligtree", "Look up"), t0.AddMinutes(9), "help").Say == "Look up");
            Check("same tip: not twice", w.Take(G("playing", "Haligtree", "Look up!"), t0.AddMinutes(30), "help").Say == "");
            Check("stuck for long: helps", w.Take(G("playing", "Haligtree", stuck: true), t0.AddMinutes(31), "help").Help);
            Check("still stuck: once only", !w.Take(G("playing", "Haligtree", stuck: true), t0.AddMinutes(45), "help").Help);
            Check("players against players: nothing", w.Take(G("pvp", say: "behind you", retry: true, stuck: true), t0.AddMinutes(60), "chat") is { Help: false, Say: "" });
            var q = new Watcher();
            bool any = false;
            for (int i = 0; i < 20; i++) { var m = q.Take(G(i % 2 == 0 ? "dead" : "fight", say: "tip " + i), t0.AddMinutes(i * 5), "quiet"); any |= m.Help || m.Say != ""; }
            Check("quiet means quiet", !any);
            var g = Glance.Read("**STATE:** fight\nPLACE: \"Margit, the Fell Omen\"\nNOTE: boss at half health\nRETRY: yes\nSTUCK: no\nSAY: NONE");
            Check("reads an answer", g is { State: "fight", Place: "Margit, the Fell Omen", Retry: true, Stuck: false, Say: "" });
            Check("reads nonsense", Glance.Read("I can't help with that.") is { State: "other", Place: "", Say: "" });

            var back = new Watcher();
            bool helped = false;
            for (int i = 0; i < 3; i++) // lost, back at the last checkpoint, and the way to the boss again
            {
                helped = back.Take(G("dead", "Margit, the Fell Omen"), t0.AddMinutes(i * 5), "help").Help;
                back.Take(G("playing", "Stormhill"), t0.AddMinutes(i * 5 + 2), "help");
                back.Take(G("fight", "Margit"), t0.AddMinutes(i * 5 + 4), "help");
            }
            Check("the way back to a boss doesn't start the count again", helped && back.Tries == 3);
            Check("a wiki of something else isn't taken", !GameAssistant.Fits("Black Wiki", "Black Myth: Wukong", "b1-Win64-Shipping") && !GameAssistant.Fits("Ghost Wiki", "Ghost of Tsushima", ""));
            Check("a game's own wiki is", GameAssistant.Fits("Phantom Blade Wiki", "Phantom Blade Zero", "") && GameAssistant.Fits("Hades Wiki", "Hades II", "") && GameAssistant.Fits("Witcher Wiki", "The Witcher 3: Wild Hunt", "") && GameAssistant.Fits("Elden Ring Wiki", "ELDEN RING NIGHTREIGN", "nightreign"));
            string page = WebSearch.About("<aside><h3 class=\"pi-data-label x\">Health</h3><div class=\"pi-data-value\">4,680<br>5,000</div></aside><p>Nothing to see in this line at all.</p><p>Margit is weak to bleed and can be parried.</p><script>var margit=1;</script>", WebSearch.Words("Margit weakness"), 2000, wiki: true);
            Check("reads a wiki page's box and the right line", page.StartsWith("Health: 4,680, 5,000") && page.Contains("weak to bleed") && !page.Contains("var margit"));
            var wav = Mic.Wav(new byte[3200]);
            Check("a recording is a proper file", wav.Length == 3244 && BitConverter.ToInt32(wav, 4) == wav.Length - 8 && BitConverter.ToInt32(wav, 24) == 16000);

            // A made-up fight: bars drawn on a noisy picture, five looks a second
            {
                var rnd = new Random(3);
                double hp = 1, st = 1, foe = -1;
                bool wall = false, bars = true;
                byte[] Draw(System.Drawing.Rectangle part, params (int X, int Y, int High, int Full, double Share, byte R, byte G, byte B)[] all)
                {
                    var p = new byte[part.Width * part.Height * 4];
                    for (int i = 0; i < part.Width * part.Height; i++)
                    {
                        int k = rnd.Next(30);
                        (p[4 * i], p[4 * i + 1], p[4 * i + 2]) = wall ? ((byte)(20 + k), (byte)(24 + k), (byte)(120 + k)) : ((byte)(60 + k), (byte)(70 + k), (byte)(80 + k));
                    }
                    foreach (var b in all)
                        for (int y = b.Y; y < b.Y + b.High; y++)
                            for (int x = b.X; x < b.X + b.Full; x++)
                            {
                                int at = (y * part.Width + x) * 4;
                                bool on = x < b.X + b.Full * b.Share;
                                (p[at], p[at + 1], p[at + 2]) = on ? (b.B, b.G, b.R) : ((byte)18, (byte)18, (byte)20);
                            }
                    return p;
                }
                var eye = new FightEye();
                var clock = new DateTime(2026, 1, 1);
                var heard = new List<string>();
                void Look(int times = 1)
                {
                    for (int i = 0; i < times; i++)
                    {
                        clock = clock.AddSeconds(0.2);
                        var up = bars ? Draw(FightEye.Upper, (118, 24, 9, 300, hp, 150, 40, 36), (118, 38, 6, 160, 1, 50, 80, 150), (118, 50, 6, 220, st, 66, 120, 62)) : Draw(FightEye.Upper);
                        var low = foe >= 0 ? Draw(FightEye.Lower, (66, 48, 9, 990, foe, 140, 30, 28)) : Draw(FightEye.Lower);
                        if (eye.Take(up, low, clock) is { } word) heard.Add(word);
                    }
                }
                bool Heard(string word) { bool yes = heard.Contains(word); if (!yes) L("  heard: " + string.Join(' ', heard)); heard.Clear(); return yes; }
                wall = true; bars = false; Look(20);
                Check("a red wall isn't taken for the bars", !eye.Found && heard.Count == 0);
                wall = false; bars = true; Look(5);
                Check("finds the bars by itself", eye.Found && eye.Health > 0.95 && eye.Stamina > 0.95);
                foe = 1; Look(5);
                Check("a boss: says so", Heard("boss"));
                clock = clock.AddSeconds(5); foe = 0.95; Look(3);
                Check("hits the boss: cheers", Heard("hit"));
                hp = 0.6; Look(2);
                Check("a hard hit: cries out", Heard("hurt"));
                Look(15); hp = 0.28; Look(2);
                Check("little health: heal", Heard("heal"));
                Look(15); hp = 0.8; Look(2);
                Check("healed: relieved", Heard("healed"));
                Look(15); st = 0.02; Look(3);
                Check("no stamina: back off", Heard("stamina"));
                st = 1; Look(20); heard.Clear(); foe = 0.45; Look(2);
                Check("half of the boss is gone", Heard("half"));
                Look(10); foe = 0.15; Look(2);
                Check("almost", Heard("almost"));
                Look(10); foe = 0.02; Look(2); heard.Clear(); foe = -1; Look(8);
                Check("the boss is gone: won", Heard("won"));
                bars = false; Look(30);
                Check("bars hidden: nothing to say", heard.Count == 0);
                bars = true; hp = 1; Look(10); heard.Clear(); hp = 0; Look(5);
                Check("all the health gone at once: astonished, once", heard.Count(x => x == "sudden") == 1 && !heard.Contains("died"));
                heard.Clear(); hp = 1; Look(30); hp = 0.7; Look(2); Look(15); hp = 0.4; Look(2);
                Check("two hard hits and none back: loses its patience", Heard("again"));
                Look(30); hp = 0.2; Look(5); hp = 0; Look(5);
                Check("lost little by little: died", Heard("died"));
                heard.Clear(); hp = 1; foe = 1; Look(10); foe = 0.7; Look(5); heard.Clear(); foe = -1; Look(10);
                Check("a boss left behind isn't beaten", !heard.Contains("won"));
                var turns = System.Diagnostics.Stopwatch.StartNew();
                var (a1, a2) = (Draw(FightEye.Upper, (118, 24, 9, 300, 1, 150, 40, 36)), Draw(FightEye.Lower));
                turns.Restart();
                for (int i = 0; i < 200; i++) eye.Take(a1, a2, clock);
                L($"one look at the bars: {turns.Elapsed.TotalMilliseconds / 200:0.00} ms, and taking the two strips {TimeIt(() => { FightEye.Strip(IntPtr.Zero, FightEye.Upper); FightEye.Strip(IntPtr.Zero, FightEye.Lower); }):0.0} ms");
                static double TimeIt(Action x)
                {
                    var c = System.Diagnostics.Stopwatch.StartNew();
                    GetThreadTimes(GetCurrentThread(), out _, out _, out long k0, out long u0);
                    for (int i = 0; i < 60; i++) x();
                    GetThreadTimes(GetCurrentThread(), out _, out _, out long k1, out long u1);
                    TakeCost = (k1 - k0 + u1 - u0) / 10000.0 / 60;
                    return c.Elapsed.TotalMilliseconds / 60;
                }
                L($"  of that the processor worked {TakeCost:0.00} ms: {TakeCost * 5.5 / 10 / Environment.ProcessorCount:0.000} % of it in a fight");

                // It looks in from every edge and is home again afterwards
                var roam = new BuddyWindow(new Settings { AiBuddyX = 0.012, AiBuddyY = 1 });
                roam.Place(new Native.RECT { Left = 0, Top = 0, Right = 640, Bottom = 360 });
                roam.Show();
                var home = roam.Corner();
                bool went = true;
                foreach (var edge in new[] { BuddyWindow.Edge.Left, BuddyWindow.Edge.Right, BuddyWindow.Edge.Top })
                {
                    var trip = roam.Visit(edge, 0.5, 0.3, BuddyMood.Silly);
                    await Task.Delay(900);
                    went &= roam.Away && roam.Corner() != home;
                    await trip;
                    went &= !roam.Away && roam.Corner() == home;
                }
                Check("looks in from the edges and comes home", went);
                var cut = roam.Visit(BuddyWindow.Edge.Right, 0.5, 5);
                await Task.Delay(1000);
                roam.Back();
                Check("a fight calls it back at once", !roam.Away && roam.Corner() == home);
                await cut;
                Check("and it stays there", !roam.Away && roam.Corner() == home);
                bool sat = true;
                foreach (var seat in new[] { (BuddyWindow.Edge.Right, 0.45), (BuddyWindow.Edge.Bottom, 0.8), (BuddyWindow.Edge.Left, 0.42) })
                {
                    await roam.Sit(seat);
                    var there = roam.Corner();
                    sat &= !roam.Away && there != home;
                    var peek = roam.Visit(BuddyWindow.Edge.Top, 0.5, 0.2);
                    await peek;
                    sat &= roam.Corner() == there; // a visit ends where it sits now
                }
                await roam.Sit(null);
                Check("moves to other places and stays, and finds its own again", sat && roam.Corner() == home);
                var temper = new Companion(this, new Settings());
                var fates = Enumerable.Range(0, 40).Select(_ => temper.Fate("died")).ToArray();
                Check("sad the first time, furious the second, both later on", fates[0] == "died" && fates[1] == "mad" && fates.Skip(2).Contains("died") && fates.Skip(2).Contains("mad"));
                temper.Fate("won");
                Check("a win calms it down", temper.Fate("died") == "died");
                var calm = new Companion(this, new Settings { AiTease = false });
                Check("no teasing when it's switched off", Enumerable.Range(0, 20).All(_ => calm.Fate("died") == "died") && !Enumerable.Range(0, 60).Select(_ => calm.Line("zoned").Text).Intersect(Enumerable.Range(0, 60).Select(_ => temper.Line("zoned").Text)).Any());
                Check("every line has its face", new[] { "mad", "sudden", "again", "zoned", "joke", "mock", "moved", "died", "won" }.All(m => Enumerable.Range(0, 40).All(_ => temper.Line(m) is { Text.Length: > 3 } l && l.Face != BuddyMood.Idle)));
                Check("reads the face the model chose", Glance.Read("STATE: dead\nSAY: oh no\nFACE: **Cry**") is { Say: "oh no", Face: BuddyMood.Cry } && Glance.Read("SAY: hi").Face == null);
                roam.Close();
            }

            // 2. A whole run: our own window is the game
            if (AiChats.TestRoot != null && Environment.GetEnvironmentVariable("VITRIO_AIAPI") != null)
            {
                game = new System.Windows.Forms.Form { FormBorderStyle = System.Windows.Forms.FormBorderStyle.None, StartPosition = System.Windows.Forms.FormStartPosition.Manual, Bounds = new System.Drawing.Rectangle(0, 0, 640, 360), TopMost = true, ShowInTaskbar = false };
                int n = 0;
                game.Paint += (_, p) => { using var b = new System.Drawing.Drawing2D.LinearGradientBrush(game.ClientRectangle, System.Drawing.Color.FromArgb(40 + n * 23 % 180, 60, 90), System.Drawing.Color.FromArgb(200, 40 + n * 37 % 180, 40), n * 40f); p.Graphics.FillRectangle(b, game.ClientRectangle); };
                game.Show();
                var s = new Settings { AiKey = "test", AiBuddy = true, AiTalk = "help", AiMic = true, AiBuddyRoam = false };
                Companion.Front = () => game.Handle;
                Companion.Hurry = 25;
                Companion.Trace = L;
                var v = new Companion(this, s);
                var mon = new Native.RECT { Left = 0, Top = 0, Right = 640, Bottom = 360 };
                var fg = new ForegroundInfo(Environment.ProcessId, "test", "Test Game", mon, true, true);
                var moods = new HashSet<BuddyMood>();
                var sw = System.Diagnostics.Stopwatch.StartNew();
                while (sw.Elapsed.TotalSeconds < 26)
                {
                    v.Tick(fg, false);
                    if (v.Figure != null) moods.Add(v.Figure.Figure.Mood);
                    if (sw.ElapsedMilliseconds / 1000 != n) { n++; game.Invalidate(); }
                    await Task.Delay(100);
                }
                L("moods: " + string.Join(", ", moods));
                L("notes: " + string.Join(" | ", v.Chat?.Notes?.Select(x => x.Text) ?? Array.Empty<string>()));
                Check("found out by itself", v.Chat?.Turns.Any(x => x.Auto) == true && v.Chat.Turns[^1] is { User: false });
                v.Tick(fg, true);
                Check("out of the way when the panel opens", v.Figure is { IsVisible: false });
                v.Tick(fg, false);
                Check("back afterwards", v.Figure is { IsVisible: true });
                v.Stop();
                var words = new List<string>();
                Companion.Trace = x => { L(x); words.Add(x); };
                var lively = new Companion(this, new Settings { AiKey = "test", AiBuddy = true, AiTalk = "chat" });
                for (var run = System.Diagnostics.Stopwatch.StartNew(); run.Elapsed.TotalSeconds < 14; await Task.Delay(100))
                {
                    lively.Tick(fg, false);
                    if (run.Elapsed.TotalSeconds < 6 && (int)run.Elapsed.TotalSeconds != n) { n = (int)run.Elapsed.TotalSeconds; game.Invalidate(); } // then nobody moves any more
                }
                Check("complains when nobody moves", words.Any(x => x.StartsWith("bored: ")));
                lively.Stop();
                // Just walking about, no fight: that's when it changes its place
                words.Clear();
                Companion.Hurry = 120; // so fast that it would never stop talking: here it only talks when it helps
                var spots = new HashSet<(int, int)>();
                var walker = new Companion(this, new Settings { AiKey = "", AiBuddy = true, AiTalk = "help", AiOffline = true });
                for (var run = System.Diagnostics.Stopwatch.StartNew(); run.Elapsed.TotalSeconds < 26 && spots.Count < 2; await Task.Delay(100)) { walker.Tick(fg, false); if (walker.Figure is { Away: false } f) spots.Add(f.Corner()); }
                Check($"moves about while the game goes on ({spots.Count} places)", words.Any(x => x.StartsWith("moves to")) && spots.Count >= 2);
                walker.Stop();
                Companion.Hurry = 25;
                Companion.Trace = L;
                v.Tick(fg, false);
                for (int i = 0; i < 60 && v.Figure == null; i++) { v.Tick(fg, false); await Task.Delay(100); }
                s.AiBuddy = false;
                v.Changed();
                Check("gone when switched off", v.Figure == null);
                Check("kept on disk", AiChats.List().Count > 0);
                if (Environment.GetEnvironmentVariable("VITRIO_MIC") != null)
                {
                    // Asked aloud (a file instead of the microphone), in the small strip
                    var chat = new AiChat { Game = "Voice", Dir = Path.Combine(AiChats.Root, "Voice") };
                    var strip = new AssistantWindow(s, () => { }, game.Handle, "Voice", "", chat, null, false, () => { });
                    strip.Show();
                    _ = strip.Listen(new Mic(() => true, true));
                    await Task.Delay(700);
                    Check("listens", strip.Mood == BuddyMood.Listen);
                    for (int i = 0; i < 60 && chat.Turns.Count < 2; i++) await Task.Delay(100);
                    Check("asked what it heard, and answered", chat.Turns is { Count: 2 } && chat.Turns[0].Text.Contains("الزعيم") && !chat.Turns[1].User);
                    await Task.Delay(400);
                    Check("the strip stays small", strip.ActualHeight < 330 && strip.ActualWidth < 380 && strip.Top + strip.ActualHeight <= SystemParameters.PrimaryScreenHeight);
                    strip.Close();
                    // Wherever V was dragged to, everything it opens stays on the screen
                    bool all = true;
                    foreach (var (px, py) in new[] { (0.0, 0.0), (1.0, 0.0), (1.0, 1.0), (0.5, 0.5) })
                    {
                        var moved = new Settings { AiKey = s.AiKey, AiBuddy = true, AiBuddyX = px, AiBuddyY = py };
                        var at = new AssistantWindow(moved, () => { }, game.Handle, "Voice", "", chat, null, false, () => { });
                        at.Show();
                        await Task.Delay(250);
                        bool ok = at.Left >= 0 && at.Top >= 0 && at.Left + at.ActualWidth <= SystemParameters.PrimaryScreenWidth && at.Top + at.ActualHeight <= SystemParameters.PrimaryScreenHeight && at.ActualHeight < 330;
                        if (!ok) L($"  at {px},{py}: {at.Left:0},{at.Top:0} {at.ActualWidth:0}x{at.ActualHeight:0}");
                        all &= ok;
                        at.Close();
                    }
                    Check("on the screen wherever V sits", all);
                }
            }

            if (Environment.GetCommandLineArgs().Contains("--light")) { _settings.Theme = "light"; ApplyTheme(); }
            if (Environment.GetCommandLineArgs().Contains("--right")) _settings.AiBuddyX = 0.988;
            // The pictures, in the proportions of a real screen (2560x1440 at 150 %): over a landscape of our own
            foreach (var (name, mood, text, more) in new[] {
                ("watch", BuddyMood.Watch, "", false),
                ("look", BuddyMood.Look, "", false),
                ("hello", BuddyMood.Wave, Tf($"رجعنا! آخر مرة كنا عند {"\u2068Margit\u2069"}."), false),
                ("tip", BuddyMood.Talk, "انتظر ضربته المتأخرة، وبعدين تدحرج باتجاهه مو لورا.", true),
                ("boss", BuddyMood.Fire, "إي! اضربه!", false),
                ("stamina", BuddyMood.Fear, "الستامينا خلصت! ابعد!", false),
                ("bored", BuddyMood.Bored, "يلا تحرك! مليت وأنا واقف.", false),
                ("silly", BuddyMood.Silly, "", false),
                ("peek", BuddyMood.Silly, "", false),
                ("laugh", BuddyMood.Laugh, "شوفه كيف بيمشي! كأنه ناسي الغاز شغّال!", false),
                ("cry", BuddyMood.Cry, "لاااا! ليش هالدنيا هيك؟! ليش؟!", false),
                ("angry", BuddyMood.Angry, "مرة تانية؟! بنفس الطريقة؟! عم تحفظها ولا شو؟!", false),
                ("strip", BuddyMood.Idle, "", false),
                ("listen", BuddyMood.Listen, "", false),
                ("answer", BuddyMood.Idle, "", false) })
            {
                const double SW = 1706, SH = 960;
                var scene = new System.Windows.Controls.Canvas { Width = SW, Height = SH, FlowDirection = FlowDirection.LeftToRight, ClipToBounds = true };
                scene.Background = new System.Windows.Media.LinearGradientBrush(System.Windows.Media.Color.FromRgb(38, 52, 84), System.Windows.Media.Color.FromRgb(214, 140, 92), 90);
                void Hill(string path, byte r, byte g2, byte b2) => scene.Children.Add(new System.Windows.Shapes.Path { Data = System.Windows.Media.Geometry.Parse(path), Fill = new System.Windows.Media.SolidColorBrush(System.Windows.Media.Color.FromRgb(r, g2, b2)), RenderTransform = new System.Windows.Media.ScaleTransform(SW / 960, SH / 540) });
                Hill("M0,340 L140,230 L260,320 L420,190 L600,330 L760,220 L960,340 L960,540 L0,540 Z", 70, 66, 92);
                Hill("M620,330 L620,170 L650,150 L650,120 L664,96 L678,120 L678,150 L706,170 L706,330 Z", 48, 44, 66);
                Hill("M0,400 C200,340 380,430 560,390 S860,350 960,410 L960,540 L0,540 Z", 40, 54, 52);
                Hill("M0,460 C260,420 520,500 960,450 L960,540 L0,540 Z", 24, 34, 34);
                double x = (SW - _settings.AiBuddySize) * _settings.AiBuddyX, size = _settings.AiBuddySize;
                if (name is "strip" or "listen" or "answer")
                {
                    var small = new AssistantWindow(_settings, () => { }, IntPtr.Zero, "Test Game", "", new AiChat(), null, false, () => { }) { ShowActivated = false };
                    small.DemoSmall(name == "answer" ? "**انتظر ضربته المتأخرة، وبعدين تدحرج باتجاهه.**\n\n- بيأخّر العصا لحتى تتدحرج بكير: راقب إيده مو العصا.\n- بعد القفزة عندك وقت لضربتين.\n- تحت النص بيطلّع مطرقة: ابعد أول ضربة وادخل بعدها." : null, name == "listen");
                    small.Show();
                    small.Left = -4000;
                    await Task.Delay(500);
                    var part = (FrameworkElement)small.Content;
                    var shot = new System.Windows.Media.Imaging.RenderTargetBitmap((int)Math.Ceiling(part.ActualWidth * 2), (int)Math.Ceiling(part.ActualHeight * 2), 192, 192, System.Windows.Media.PixelFormats.Pbgra32);
                    shot.Render(part);
                    var img = new System.Windows.Controls.Image { Source = shot, Width = part.ActualWidth, Height = part.ActualHeight };
                    if (Dir == FlowDirection.RightToLeft) (img.RenderTransformOrigin, img.RenderTransform) = (new Point(0.5, 0.5), new System.Windows.Media.ScaleTransform(-1, 1)); // drawn by itself it comes out mirrored
                    System.Windows.Controls.Canvas.SetLeft(img, Math.Clamp(x, 12, SW - part.ActualWidth - 12)); System.Windows.Controls.Canvas.SetTop(img, SH - part.ActualHeight - 12);
                    scene.Children.Add(img);
                    L($"{name}: {part.ActualWidth:0}x{part.ActualHeight:0} = {part.ActualWidth * part.ActualHeight / (SW * SH) * 100:0.0} % of the screen");
                    small.Close();
                }
                else
                {
                    var figure = new Buddy(size) { Mood = mood };
                    double top = SH - figure.Height * (mood is BuddyMood.Watch or BuddyMood.Look ? 0.52 : 1);
                    System.Windows.Controls.Canvas.SetLeft(figure, x); System.Windows.Controls.Canvas.SetTop(figure, top);
                    if (name == "peek")
                    {
                        System.Windows.Controls.Canvas.SetLeft(figure, -figure.Width * 0.1); System.Windows.Controls.Canvas.SetTop(figure, 400);
                        (figure.RenderTransformOrigin, figure.RenderTransform) = (new Point(0.5, 0.5), new System.Windows.Media.RotateTransform(90));
                    }
                    scene.Children.Add(figure);
                    L($"{name}: figure {size:0}x{SH - top:0} = {size * (SH - top) / (SW * SH) * 100:0.00} % of the screen");
                    if (text != "")
                    {
                        var look = Bubble.Look(text, more ? new (string, Action)[] { (Tr("التفاصيل"), () => { }) } : Array.Empty<(string, Action)>(), more, name is "boss" or "stamina" or "laugh" or "cry" or "angry");
                        look.FlowDirection = Dir;
                        look.Measure(new Size(double.PositiveInfinity, double.PositiveInfinity));
                        System.Windows.Controls.Canvas.SetLeft(look, x < SW / 2 ? x + size : x - look.DesiredSize.Width); System.Windows.Controls.Canvas.SetTop(look, Math.Min(SH - look.DesiredSize.Height - 8, top + figure.Height / 3 - look.DesiredSize.Height / 2));
                        scene.Children.Add(look);
                    }
                }
                var holder = new Window { Left = -4000, Top = 0, Width = SW + 20, Height = SH + 40, ShowActivated = false, ShowInTaskbar = false, WindowStyle = WindowStyle.None, Content = scene, FontFamily = (System.Windows.Media.FontFamily)FindResource("UiFont") };
                holder.Show();
                await Task.Delay(650);
                SaveElementPng(scene, Path.Combine(dir, $"scene-{name}.png"));
                holder.Close();
            }
            if (Environment.GetEnvironmentVariable("VITRIO_JUSTPICTURES") != null) return;

            // 3. What it costs
            var me = System.Diagnostics.Process.GetCurrentProcess();
            async Task<double> Cpu(double seconds) { me.Refresh(); var a = me.TotalProcessorTime; var c = System.Diagnostics.Stopwatch.StartNew(); await Task.Delay(TimeSpan.FromSeconds(seconds)); me.Refresh(); return (me.TotalProcessorTime - a).TotalMilliseconds / c.Elapsed.TotalMilliseconds * 100 / Environment.ProcessorCount; }
            game?.Hide();
            await Task.Delay(1000);
            L($"cpu, nothing shown: {await Cpu(4):0.00} % of the whole processor");
            var win = new BuddyWindow(new Settings());
            win.Place(new Native.RECT { Left = 0, Top = 0, Right = 640, Bottom = 360 });
            win.Show();
            foreach (var mood in new[] { BuddyMood.Watch, BuddyMood.Sleep, BuddyMood.Search }) { win.Feel(mood); await Task.Delay(500); L($"cpu, figure in mood {mood}: {await Cpu(5):0.00} %"); }
            win.Close();
            using (var big = new System.Drawing.Bitmap(2560, 1440))
            {
                var rnd = new Random(1);
                using (var gr = System.Drawing.Graphics.FromImage(big)) for (int i = 0; i < 4000; i++) { using var b = new System.Drawing.SolidBrush(System.Drawing.Color.FromArgb(rnd.Next(256), rnd.Next(256), rnd.Next(256))); gr.FillRectangle(b, rnd.Next(2560), rnd.Next(1440), 90, 60); }
                me.Refresh(); var a = me.TotalProcessorTime; var c = System.Diagnostics.Stopwatch.StartNew(); byte[] j = Array.Empty<byte>();
                for (int i = 0; i < 10; i++) { j = GameAssistant.Pack(big, 1024, 70); GameAssistant.Sketch(j); }
                me.Refresh();
                L($"packing one 2560x1440 picture: {c.ElapsedMilliseconds / 10.0:0.0} ms, {(me.TotalProcessorTime - a).TotalMilliseconds / 10:0.0} ms of processor, {j.Length / 1024} KB");
            }
        }
        catch (Exception ex) { L("ERROR: " + ex); }
        finally { game?.Close(); ExitApp(); }
    }

    /// <summary>Real pictures of a fight, one after the other as if a second lay between them; what is read in each and what V would shout.</summary>
    void EyeTest(string file, string[] pictures)
    {
        _ = Task.Run(() =>
        {
            var log = new StringBuilder();
            try
            {
                var eye = new FightEye();
                var clock = new DateTime(2026, 1, 1);
                foreach (string path in pictures)
                {
                    using var bmp = new System.Drawing.Bitmap(path);
                    var (up, low) = FightEye.Of(bmp);
                    var words = new List<string>();
                    clock = clock.AddSeconds(5);
                    for (int i = 0; i < 6; i++) { clock = clock.AddSeconds(0.2); if (eye.Take(up, low, clock) is { } w) words.Add(w); }
                    if (words.Contains("boss") && GameBook.Of("ELDEN RING", "eldenring") is { } book)
                    {
                        double k = bmp.Width / 1920.0;
                        var n = FightEye.Name;
                        using var cut = bmp.Clone(new System.Drawing.Rectangle((int)(n.X * k), (int)(n.Y * k), (int)(n.Width * k), (int)(n.Height * k)), System.Drawing.Imaging.PixelFormat.Format24bppRgb);
                        using var part = new MemoryStream();
                        cut.Save(part, System.Drawing.Imaging.ImageFormat.Png);
                        for (int i = 0; i < 2; i++) { var seen = book.Look(part.ToArray()); log.AppendLine($"  against '{seen.Place}': {seen.Say}"); }
                    }
                    using var ms = new MemoryStream();
                    bmp.Save(ms, System.Drawing.Imaging.ImageFormat.Png);
                    var text = ScreenText.Read(ms.ToArray());
                    log.AppendLine($"{Path.GetFileName(path)}: found={eye.Found} health={eye.Health:0.00} stamina={eye.Stamina:0.00} boss={eye.Boss:0.00} says: {string.Join(", ", words)} | {string.Join(" / ", text.Take(14))}");
                }
            }
            catch (Exception ex) { log.AppendLine("ERROR: " + ex); }
            File.WriteAllText(file, log.ToString());
            Dispatcher.BeginInvoke(ExitApp);
        });
    }

    [System.Runtime.InteropServices.StructLayout(System.Runtime.InteropServices.LayoutKind.Sequential)] struct CursorNow { public int Size, Flags; public IntPtr Shape; public int X, Y; }
    [System.Runtime.InteropServices.DllImport("user32.dll")] static extern bool GetCursorInfo(ref CursorNow c);
    [System.Runtime.InteropServices.DllImport("user32.dll")] static extern bool GetClipCursor(out Native.RECT r);
    [System.Runtime.InteropServices.DllImport("user32.dll")] static extern void keybd_event(byte key, byte scan, uint flags, IntPtr extra);

    /// <summary>With another program's window in front that hides and locks the mouse like a game: the key, the mouse, the size.</summary>
    async Task HandTest(string file)
    {
        var log = new StringBuilder();
        void Check(string what, bool ok) => log.AppendLine((ok ? "ok    " : "WRONG ") + what);
        try
        {
            _settings.AiKey = ""; _settings.AiOffline = true; _settings.AiSmall = true; _settings.AiBuddy = false; _settings.AiAutoAsk = false;
            IntPtr game = IntPtr.Zero;
            for (int i = 0; i < 80 && !Native.WindowText(game).StartsWith("Vitrio hand test"); i++) { await Task.Delay(100); game = Native.GetForegroundWindow(); }
            if (!Native.WindowText(game).StartsWith("Vitrio hand test")) { log.AppendLine("WRONG the window isn't in front: " + Native.WindowText(game)); return; }
            Native.GetWindowThreadProcessId(game, out uint pid);
            CursorNow Mouse() { var c = new CursorNow { Size = System.Runtime.InteropServices.Marshal.SizeOf<CursorNow>() }; GetCursorInfo(ref c); return c; }
            Check("the game hides the mouse", Mouse().Shape == IntPtr.Zero || (Mouse().Flags & 1) == 0);
            AskShortcut();
            Check("nothing taken while no game is in front", _askAs.Key == 0);
            _fg = new ForegroundInfo((int)pid, "test", "Test Game", new Native.RECT { Left = 0, Top = 0, Right = 2560, Bottom = 1440 }, true, true);
            AskShortcut();
            Check("F8 is the key in a game", _askAs == (0x77, 0));
            keybd_event(0x77, 0, 0, IntPtr.Zero); keybd_event(0x77, 0, 2, IntPtr.Zero);
            for (int i = 0; i < 50 && _assistant?.InFront != true; i++) await Task.Delay(100);
            Check("F8 opens it, with the keyboard in it", _assistant?.InFront == true);
            await Task.Delay(400);
            var m = Mouse();
            Check($"the mouse shows by itself, on the assistant ({m.X},{m.Y})", (m.Flags & 1) == 1 && m.Shape != IntPtr.Zero && _assistant!.IsMouseOver);
            GetClipCursor(out var clip);
            Check("and isn't locked in", clip.Right - clip.Left > 1500);
            Check("it opens small", _assistant!.IsSmall);
            AssistantWindow.Untouched = TimeSpan.FromSeconds(5);
            _assistant.Grow(true);
            await Task.Delay(700);
            Check("large: on the right", !_assistant.IsSmall && _assistant.Left > SystemParameters.PrimaryScreenWidth / 2);
            await Task.Delay(2500);
            Check("stays large meanwhile", !_assistant.IsSmall);
            await Task.Delay(5500);
            Check("small again when nobody touches it, on the left", _assistant.IsSmall && _assistant.Left < SystemParameters.PrimaryScreenWidth / 2);
            Check("and the game has the keyboard", Native.GetForegroundWindow() == game);
            keybd_event(0x77, 0, 0, IntPtr.Zero); keybd_event(0x77, 0, 2, IntPtr.Zero);
            await Task.Delay(700);
            Check("F8 again: back in it", _assistant?.InFront == true);
            keybd_event(0x77, 0, 0, IntPtr.Zero); keybd_event(0x77, 0, 2, IntPtr.Zero);
            await Task.Delay(700);
            Check("once more: closed, and the game is in front", _assistant == null && Native.GetForegroundWindow() == game);
        }
        catch (Exception ex) { log.AppendLine("ERROR: " + ex); }
        finally { File.WriteAllText(file, log.ToString()); ExitApp(); }
    }

    static double TakeCost;
    [System.Runtime.InteropServices.DllImport("kernel32.dll")] static extern IntPtr GetCurrentThread();
    [System.Runtime.InteropServices.DllImport("kernel32.dll")] static extern bool GetThreadTimes(IntPtr h, out long made, out long gone, out long kernel, out long user);

    void BoostTest(string dir)
    {
        _timer!.Stop();
        Directory.CreateDirectory(dir);
        var log = new StringBuilder();
        static string State(System.Diagnostics.Process p)
        {
            p.Refresh();
            return string.Join(",", p.Threads.Cast<System.Diagnostics.ProcessThread>().Take(3)
                .Select(t => t.ThreadState == System.Diagnostics.ThreadState.Wait ? t.WaitReason.ToString() : t.ThreadState.ToString()));
        }
        var game = System.Diagnostics.Process.Start(new System.Diagnostics.ProcessStartInfo("waitfor.exe", "VitrioBoostTest /t 60") { CreateNoWindow = true, UseShellExecute = false })!;
        var pad = System.Diagnostics.Process.Start(new System.Diagnostics.ProcessStartInfo("ping.exe", "-t 127.0.0.1") { CreateNoWindow = true, UseShellExecute = false })!;
        Thread.Sleep(1500);
        var s = new Settings { BoostEnabled = true, BoostPriority = false, BoostFreezeDownloaders = false, BoostFreezeApps = new() { "PING" } };
        var boost = new GameBoost(s);
        log.AppendLine("before: " + State(pad));
        log.AppendLine("start msg: " + boost.Update(game.Id, Array.Empty<Dictionary<int, (long, long)>>()));
        log.AppendLine("frozen: " + string.Join(",", boost.FrozenNames) + " → " + State(pad));
        log.AppendLine("end msg: " + boost.End());
        log.AppendLine("after: " + State(pad));
        log.AppendLine("leftover file exists: " + File.Exists(Path.Combine(Path.GetDirectoryName(Settings.FilePath)!, "frozen.json")));
        try { pad.Kill(); game.Kill(); } catch { }
        File.WriteAllText(Path.Combine(dir, "boosttest.txt"), log.ToString());
        ExitApp();
    }

    // ---------- Live wallpapers ----------

    [DllImport("user32.dll")] static extern IntPtr RegisterPowerSettingNotification(IntPtr hwnd, in Guid what, uint flags);
    static readonly Guid DisplayState = new("6fe69556-704a-47a0-8f24-c28d936fda47");

    /// <summary>Their two keys are taken from other programs only while there is a wallpaper.</summary>
    void WallKeys()
    {
        bool want = _settings.Wall.On && !_testRun;
        if (want == _wallKeys || _overlay == null) return;
        _wallKeys = want;
        if (want)
        {
            Native.RegisterHotKey(_overlay.Handle, HK_WALL, Native.MOD_CONTROL | Native.MOD_SHIFT | Native.MOD_NOREPEAT, 0x78);     // F9
            Native.RegisterHotKey(_overlay.Handle, HK_WALLNEXT, Native.MOD_CONTROL | Native.MOD_SHIFT | Native.MOD_NOREPEAT, 0x79); // F10
        }
        else foreach (var id in new[] { HK_WALL, HK_WALLNEXT }) Native.UnregisterHotKey(_overlay.Handle, id);
    }

    // ---------- Exit ----------

    public void ExitApp()
    {
        Cleanup();
        Shutdown();
    }

    bool _cleanedUp;

    /// <summary>
    /// Everything that must happen before Vitrio goes away — also when Windows shuts down or logs off
    /// (then there's no "exit" click): unfreeze apps and downloads, save the session and play time,
    /// give Windows its proxy settings back.
    /// </summary>
    /// <summary>Lightning on the PC's lights, once per boot, when Vitrio starts with Windows.</summary>
    static void StartWelcomeLight()
    {
        if (Environment.TickCount64 > 10 * 60_000) return;   // not a fresh start (e.g. restarted after an update)
        string mark = Path.Combine(Path.GetTempPath(), "Vitrio-welcome.txt");
        string boot = DateTime.Now.AddMilliseconds(-Environment.TickCount64).ToString("yyyyMMddHHmm");
        try { if (File.Exists(mark) && File.ReadAllText(mark) == boot) return; File.WriteAllText(mark, boot); } catch { }
        _ = Task.Run(() => WelcomeLight.Play(true));
    }

    void Cleanup()
    {
        // Never leave the fans stuck at a fixed speed with nobody running the curve.
        try { if (_gpu is { FansOurs: true }) _gpu.FansAuto(); } catch { }
        try { _stress.Stop(); } catch { }
        // A clean exit: whatever was on the card didn't bring the PC down.
        if (!_testRun) GpuTuner.ClearPending();
        foreach (var w in _widgets.Values) try { w.Close(); } catch { }
        _widgets.Clear();
        if (_cleanedUp) return;
        _cleanedUp = true;
        _timer?.Stop();
        try { _panel?.Close(); } catch { }
        if (_overlay != null)
            foreach (var id in new[] { HK_MODE, HK_DETAILS, HK_GAME, HK_LAYOUT, HK_PANEL, HK_LAB, HK_AI, HK_WALL, HK_WALLNEXT })
                Native.UnregisterHotKey(_overlay.Handle, id);
        if (_tray != null) { _tray.Visible = false; _tray.Dispose(); }
        try { _walls?.Dispose(); } catch { }      // the desktop gets Windows' own picture back
        try { _boost?.End(); } catch { }          // never leave apps frozen
        try { _sessions?.Finish(); } catch { }    // keep the session in the history
        try { _dual?.Stop(); } catch { }          // give Windows its proxy settings back
        try { if (!_testRun) _play?.Stop(); } catch { }        // count the last minutes of play
        try { _downloads?.ResumeAll(); } catch { } // never leave a launcher frozen
        try { _tunnel?.Stop(); } catch { }
        try { _phone?.Stop(); } catch { }
        try { _batteries.Dispose(); } catch { }
        try { _etw.Dispose(); } catch { }
        try { _net?.Dispose(); } catch { }
        try { _hw?.Dispose(); } catch { }
    }

    protected override void OnSessionEnding(SessionEndingCancelEventArgs e)
    {
        Cleanup(); // Windows is shutting down / logging off
        base.OnSessionEnding(e);
    }

    protected override void OnExit(ExitEventArgs e)
    {
        Cleanup();
        if (Missing is { IsEmpty: false } && Environment.GetEnvironmentVariable("VITRIO_LANGLOG") is { Length: > 0 } log) File.AppendAllLines(log, Missing.Keys.Select(k => Code + " " + k.Replace("\n", "\\n")));
        base.OnExit(e);
    }
}

/// <summary>Dark, roomy tray menu that matches the control panel.</summary>
sealed class DarkMenuRenderer : Forms.ToolStripProfessionalRenderer
{
    static Drawing.Color Of(string key) { var c = App.Shade(key); return Drawing.Color.FromArgb(c.R, c.G, c.B); }
    static Drawing.Color Bg => Of("Card");
    static Drawing.Color Hover => Of("Hover");
    static Drawing.Color Line => Of("Stroke");
    static Drawing.Color Text => Of("Text");
    static Drawing.Color Accent => Of("Accent");

    public DarkMenuRenderer() : base(new DarkColors()) { RoundedEdges = true; }

    protected override void OnRenderToolStripBackground(Forms.ToolStripRenderEventArgs e)
    {
        using var b = new Drawing.SolidBrush(Bg);
        e.Graphics.FillRectangle(b, e.AffectedBounds);
    }

    protected override void OnRenderToolStripBorder(Forms.ToolStripRenderEventArgs e)
    {
        using var p = new Drawing.Pen(Line);
        e.Graphics.DrawRectangle(p, 0, 0, e.AffectedBounds.Width - 1, e.AffectedBounds.Height - 1);
    }

    protected override void OnRenderMenuItemBackground(Forms.ToolStripItemRenderEventArgs e)
    {
        if (!e.Item.Selected || !e.Item.Enabled) return;
        var r = new Drawing.Rectangle(4, 1, e.Item.Width - 8, e.Item.Height - 2);
        e.Graphics.SmoothingMode = Drawing.Drawing2D.SmoothingMode.AntiAlias;
        using var path = new Drawing.Drawing2D.GraphicsPath();
        int d = 10;
        path.AddArc(r.Left, r.Top, d, d, 180, 90); path.AddArc(r.Right - d, r.Top, d, d, 270, 90);
        path.AddArc(r.Right - d, r.Bottom - d, d, d, 0, 90); path.AddArc(r.Left, r.Bottom - d, d, d, 90, 90);
        path.CloseFigure();
        using var b = new Drawing.SolidBrush(Hover);
        e.Graphics.FillPath(b, path);
    }

    protected override void OnRenderItemText(Forms.ToolStripItemTextRenderEventArgs e)
    {
        e.TextColor = e.Item.Enabled ? Text : Of("Dim");
        base.OnRenderItemText(e);
    }

    protected override void OnRenderItemCheck(Forms.ToolStripItemImageRenderEventArgs e)
    {
        e.Graphics.SmoothingMode = Drawing.Drawing2D.SmoothingMode.AntiAlias;
        var r = e.ImageRectangle;
        using var b = new Drawing.SolidBrush(Accent);
        e.Graphics.FillEllipse(b, r.X + r.Width / 2 - 4, r.Y + r.Height / 2 - 4, 8, 8);
    }

    protected override void OnRenderSeparator(Forms.ToolStripSeparatorRenderEventArgs e)
    {
        using var p = new Drawing.Pen(Line);
        int y = e.Item.Height / 2;
        e.Graphics.DrawLine(p, 8, y, e.Item.Width - 8, y);
    }

    sealed class DarkColors : Forms.ProfessionalColorTable
    {
        public override Drawing.Color ToolStripDropDownBackground => Bg;
        public override Drawing.Color ImageMarginGradientBegin => Bg;
        public override Drawing.Color ImageMarginGradientMiddle => Bg;
        public override Drawing.Color ImageMarginGradientEnd => Bg;
        public override Drawing.Color MenuBorder => Line;
        public override Drawing.Color MenuItemBorder => Drawing.Color.Transparent;
        public override Drawing.Color MenuItemSelected => Hover;
        public override Drawing.Color SeparatorDark => Line;
        public override Drawing.Color SeparatorLight => Line;
    }
}
