using System.Runtime.CompilerServices;

namespace Vitrio;

public static class Program
{
    [STAThread]
    public static int Main(string[] args)
    {
        // The wallpapers live in a process of their own that never loads the rest of the program: it ends when a game
        // starts, and a broken video can't take the HUD down with it.
        if (args.Length > 0 && args[0] == "--wall") return WallHost.Run();
        // The same goes for the guard that gives the fans back when the rest of the program can't any more.
        if (args.Length > 0 && args[0] == "--fanguard") return FanGuard.Run(args);
        if (args.Length > 0 && args[0] == "--fanguard-start") return FanGuard.Launch(args);
        if (args.Length > 0 && args[0].StartsWith("--fantest")) return FanTest.Run(args);
        if (args.Length > 1 && args[0] == "--cputest") return FanTest.Cpu(args[1]);
        if (args.Length > 1 && args[0] == "--renametest") return Renamed.Test(args);
        if (args.Length > 0 && args[0] is "--setup-done" or "--setup-remove") return Installed.Run(args);
        if (Renamed.Usual(args) && Installed.HandOver(Environment.ProcessPath ?? "", args)) return 0;
        if (Renamed.Usual(args) && Renamed.MoveOver(Environment.ProcessPath ?? "", args)) return 0;
        return Hud();
    }

    [MethodImpl(MethodImplOptions.NoInlining)]
    static int Hud()
    {
        var app = new App();
        app.InitializeComponent();
        return app.Run();
    }
}
