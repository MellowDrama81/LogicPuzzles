using System.Runtime.InteropServices;

namespace Gate.Rendering;

/// <summary>
/// The games are Windows apps, so they open no console window of their own. Started from a terminal (dotnet run,
/// --selftest), they write their output to that terminal instead; output sent to a file or pipe is left as it is.
/// Call it first, before anything touches Console.
/// </summary>
public static partial class ParentConsole
{
    const int STD_OUTPUT_HANDLE = -11, ATTACH_PARENT_PROCESS = -1;

    public static void Attach()
    {
        if (!OperatingSystem.IsWindows()) return;
        nint h = GetStdHandle(STD_OUTPUT_HANDLE);
        if (h != 0 && h != -1) return;              // already has somewhere to write (a redirect)
        AttachConsole(ATTACH_PARENT_PROCESS);       // fails quietly when started from Explorer
    }

    [LibraryImport("kernel32.dll")]
    private static partial nint GetStdHandle(int which);

    [LibraryImport("kernel32.dll")]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static partial bool AttachConsole(int processId);
}
