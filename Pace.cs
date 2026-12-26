using System.Diagnostics;
using System.Runtime.InteropServices;

namespace GameHUD;

/// <summary>
/// How important we are to Windows. Whatever its start task starts runs as less important than every other program, with the disk
/// and the memory last in line too: on a busy PC the panel's pages and menus came late. So we say it ourselves: like any program,
/// and only behind the others while a game runs and none of our windows is being used.
/// </summary>
static class Pace
{
    [DllImport("kernel32.dll")] static extern bool SetProcessInformation(nint process, int what, in int value, int size);
    [DllImport("ntdll.dll")] static extern int NtSetInformationProcess(nint process, int what, in int value, int size);
    [DllImport("ntdll.dll")] static extern int NtQueryInformationProcess(nint process, int what, out int value, int size, nint back);

    static bool? _behind;

    public static void Set(bool behind)
    {
        if (_behind == behind) return;
        try
        {
            using var me = Process.GetCurrentProcess();
            if (_behind == null)
            {
                NtSetInformationProcess(me.Handle, 33 /* disk */, 2 /* normal */, 4);
                SetProcessInformation(me.Handle, 0 /* memory */, 5 /* normal */, 4);
            }
            me.PriorityClass = behind ? ProcessPriorityClass.BelowNormal : ProcessPriorityClass.Normal;
            _behind = behind;
        }
        catch (Exception ex) { App.Note(ex); _behind = behind; }
    }

    /// <summary>For the tests: as Windows' start task would run us.</summary>
    internal static void AsStartTask()
    {
        using var me = Process.GetCurrentProcess();
        me.PriorityClass = ProcessPriorityClass.BelowNormal;
        NtSetInformationProcess(me.Handle, 33, 1, 4);
        SetProcessInformation(me.Handle, 0, 2, 4);
        _behind = null;
    }

    internal static (ProcessPriorityClass Class, int Disk, int Memory) Now()
    {
        using var me = Process.GetCurrentProcess();
        NtQueryInformationProcess(me.Handle, 33, out int disk, 4, 0);
        NtQueryInformationProcess(me.Handle, 39, out int memory, 4, 0);
        return (me.PriorityClass, disk, memory);
    }
}
