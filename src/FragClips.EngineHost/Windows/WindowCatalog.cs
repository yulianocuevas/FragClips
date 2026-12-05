using System.Runtime.InteropServices;
using System.Text;

namespace FragClips.EngineHost.Windows;

internal sealed record CaptureWindow(string Handle, string Title, uint ProcessId);

internal static class WindowCatalog
{
    private delegate bool EnumWindowProc(nint window, nint parameter);
    [DllImport("user32.dll", SetLastError = true)]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static extern bool EnumWindows(EnumWindowProc callback, nint parameter);
    [DllImport("user32.dll")]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static extern bool IsWindowVisible(nint window);
    [DllImport("user32.dll", CharSet = CharSet.Unicode)]
    private static extern int GetWindowTextW(nint window, StringBuilder title, int length);
    [DllImport("user32.dll")]
    private static extern uint GetWindowThreadProcessId(nint window, out uint processId);

    public static IReadOnlyList<CaptureWindow> Enumerate()
    {
        var windows = new List<CaptureWindow>();
        var ok = EnumWindows((window, _) =>
        {
            if (!IsWindowVisible(window)) return true;
            var title = new StringBuilder(512);
            if (GetWindowTextW(window, title, title.Capacity) == 0) return true;
            GetWindowThreadProcessId(window, out var process);
            windows.Add(new CaptureWindow($"0x{window:X}", title.ToString(), process));
            return true;
        }, 0);
        if (!ok) throw new System.ComponentModel.Win32Exception(Marshal.GetLastWin32Error());
        return windows;
    }
}
