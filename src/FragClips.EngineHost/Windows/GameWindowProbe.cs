using System.Runtime.InteropServices;
using System.Text;
using FragClips.Core.Games;
namespace FragClips.EngineHost.Windows;

internal static class GameWindowProbe
{
    [StructLayout(LayoutKind.Sequential)]
    private struct Rect { public int Left, Top, Right, Bottom; }

    [DllImport("user32.dll")] private static extern nint GetForegroundWindow();
    [DllImport("user32.dll")] private static extern uint GetWindowThreadProcessId(nint window,out uint processId);
    [DllImport("user32.dll")] [return:MarshalAs(UnmanagedType.Bool)] private static extern bool IsWindow(nint window);
    [DllImport("user32.dll")] [return:MarshalAs(UnmanagedType.Bool)] private static extern bool IsWindowVisible(nint window);
    [DllImport("user32.dll")] [return:MarshalAs(UnmanagedType.Bool)] private static extern bool IsIconic(nint window);
    [DllImport("user32.dll")] [return:MarshalAs(UnmanagedType.Bool)] private static extern bool GetWindowRect(nint window, out Rect rect);
    [DllImport("kernel32.dll",SetLastError=true)] private static extern nint OpenProcess(uint access,bool inherit,uint id);
    [DllImport("kernel32.dll",CharSet=CharSet.Unicode,SetLastError=true)] [return:MarshalAs(UnmanagedType.Bool)]
    private static extern bool QueryFullProcessImageNameW(nint process,uint flags,StringBuilder name,ref uint size);
    [DllImport("kernel32.dll")] [return:MarshalAs(UnmanagedType.Bool)] private static extern bool CloseHandle(nint handle);
    public static GameIdentity? Foreground()
    {
        var window=GetForegroundWindow();
        if(window==0 || !IsWindowVisible(window) || IsIconic(window))return null;
        // Skip tiny hidden/splash/bootstrapper windows so capture attaches to the real game viewport.
        if(!GetWindowRect(window, out var rect) || (rect.Right - rect.Left) < 320 || (rect.Bottom - rect.Top) < 240)
            return null;
        GetWindowThreadProcessId(window,out var id);
        if(id==0 || id==Environment.ProcessId)return null;
        var process=OpenProcess(0x1000,false,id); // PROCESS_QUERY_LIMITED_INFORMATION, no injection
        if(process==0)return null;
        try
        {
            var path=new StringBuilder(32768);uint size=(uint)path.Capacity;
            return QueryFullProcessImageNameW(process,0,path,ref size)?new GameIdentity((ulong)window,id,path.ToString()):null;
        }
        finally{CloseHandle(process);}
    }
    public static bool StillExists(GameIdentity identity)
    {
        var window=(nint)identity.Window;
        if(!IsWindow(window))return false;
        GetWindowThreadProcessId(window,out var id);
        return id==identity.ProcessId;
    }

    public static string? ExecutableForProcess(uint id)
    {
        var process = OpenProcess(0x1000, false, id);
        if (process == 0) return null;
        try
        {
            var path = new StringBuilder(32768); uint size = (uint)path.Capacity;
            return QueryFullProcessImageNameW(process, 0, path, ref size) ? path.ToString() : null;
        }
        finally { CloseHandle(process); }
    }
}
