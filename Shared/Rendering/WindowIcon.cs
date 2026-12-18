using System.Reflection;
using System.Runtime.InteropServices;
using Silk.NET.Core;
using Silk.NET.Windowing;

namespace Gate.Rendering;

/// <summary>
/// Gives a window the game's icon: the icon-NN.rgba images (raw RGBA, NN pixels square) that Shared\Icons\make_icons.py
/// draws into the game's Icon folder and Rendering.props embeds. The .exe gets icon.ico from the same folder.
/// On Windows the icons also go on the window's class: the taskbar shows the class icon, which GLFW otherwise leaves as
/// Windows' default.
/// </summary>
public static partial class WindowIcon
{
    public static void Apply(IWindow window)
    {
        var asm = Assembly.GetEntryAssembly();
        if (asm is null) return;
        var images = new List<RawImage>();
        foreach (int n in new[] { 16, 32, 48, 64 })
        {
            using var s = asm.GetManifestResourceStream($"icon-{n}.rgba");
            if (s is null || s.Length != n * n * 4) continue;
            var bytes = new byte[n * n * 4];
            s.ReadExactly(bytes);
            images.Add(new RawImage(n, n, bytes));
        }
        if (images.Count == 0) return;
        try
        {
            window.SetWindowIcon(images.ToArray());
            if (OperatingSystem.IsWindows() && window.Native?.Win32 is { } win32) SetClassIcons(win32.Hwnd);
        }
        catch (Exception e) { Console.WriteLine($"Couldn't set the window icon ({e.Message})."); }
    }

    const int WM_GETICON = 0x7F, ICON_SMALL = 0, ICON_BIG = 1, GCLP_HICON = -14, GCLP_HICONSM = -34;

    /// <summary>Copies the icons GLFW gave the window (WM_SETICON) onto its class, where the taskbar looks.</summary>
    static void SetClassIcons(nint hwnd)
    {
        nint big = SendMessageW(hwnd, WM_GETICON, ICON_BIG, 0), small = SendMessageW(hwnd, WM_GETICON, ICON_SMALL, 0);
        if (big != 0) SetClassLongPtrW(hwnd, GCLP_HICON, big);
        if (small != 0) SetClassLongPtrW(hwnd, GCLP_HICONSM, small);
    }

    [LibraryImport("user32.dll")]
    private static partial nint SendMessageW(nint hwnd, int msg, nint wParam, nint lParam);

    [LibraryImport("user32.dll")]
    private static partial nint SetClassLongPtrW(nint hwnd, int index, nint value);
}
