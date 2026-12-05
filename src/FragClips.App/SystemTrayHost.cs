using System.Diagnostics;
using System.Runtime.InteropServices;
using System.Windows.Interop;

namespace FragClips.App;

/// <summary>
/// Lightweight Win32 Shell_NotifyIconW system tray host with context menu and balloon notifications,
/// requiring zero WinForms dependency.
/// </summary>
internal sealed class SystemTrayHost : IDisposable
{
    private const uint WmAppTray = 0x8000 + 0x42;
    private const uint NimAdd = 0x00000000;
    private const uint NimModify = 0x00000001;
    private const uint NimDelete = 0x00000002;
    private const uint NifMessage = 0x00000001;
    private const uint NifIcon = 0x00000002;
    private const uint NifTip = 0x00000004;
    private const uint NifInfo = 0x00000010;
    private const uint NiifInfo = 0x00000001;
    private const uint WmLButtonDblClk = 0x0203;
    private const uint WmLButtonUp = 0x0202;
    private const uint WmRButtonUp = 0x0205;
    private const uint MfString = 0x00000000;
    private const uint MfSeparator = 0x00000800;
    private const uint MfGrayed = 0x00000001;
    private const uint MfChecked = 0x00000008;
    private const uint TpmReturnCmd = 0x0100;
    private const uint TpmRightButton = 0x0002;

    private const uint CmdShow = 1001;
    private const uint CmdSave = 1002;
    private const uint CmdStop = 1003;
    private const uint CmdToggleAutoDetect = 1005;
    private const uint CmdExit = 1004;

    private readonly HwndSource source;
    private readonly Action onShow;
    private readonly Action onSave;
    private readonly Action onStop;
    private readonly Action onToggleAutoDetect;
    private readonly Action onExit;
    private readonly Func<(bool Capturing, bool AutoDetect, string ShortcutLabel)> stateProvider;
    private nint iconHandle;
    private bool added;

    [StructLayout(LayoutKind.Sequential, CharSet = CharSet.Unicode)]
    private struct NotifyIconData
    {
        public uint cbSize;
        public nint hWnd;
        public uint uID;
        public uint uFlags;
        public uint uCallbackMessage;
        public nint hIcon;
        [MarshalAs(UnmanagedType.ByValTStr, SizeConst = 128)]
        public string szTip;
        public uint dwState;
        public uint dwStateMask;
        [MarshalAs(UnmanagedType.ByValTStr, SizeConst = 256)]
        public string szInfo;
        public uint uTimeoutOrVersion;
        [MarshalAs(UnmanagedType.ByValTStr, SizeConst = 64)]
        public string szInfoTitle;
        public uint dwInfoFlags;
    }

    [StructLayout(LayoutKind.Sequential)]
    private struct PointStruct { public int X, Y; }

    [DllImport("shell32.dll", CharSet = CharSet.Unicode)]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static extern bool Shell_NotifyIconW(uint dwMessage, ref NotifyIconData lpData);

    [DllImport("shell32.dll", CharSet = CharSet.Unicode)]
    private static extern nint ExtractAssociatedIconW(nint hInst, string lpIconPath, ref ushort lpiIcon);

    [DllImport("user32.dll")]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static extern bool DestroyIcon(nint hIcon);

    [DllImport("user32.dll")]
    private static extern nint CreatePopupMenu();

    [DllImport("user32.dll", CharSet = CharSet.Unicode)]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static extern bool AppendMenuW(nint hMenu, uint uFlags, nuint uIDNewItem, string? lpNewItem);

    [DllImport("user32.dll")]
    private static extern uint TrackPopupMenu(nint hMenu, uint uFlags, int x, int y, int nReserved, nint hWnd, nint prcRect);

    [DllImport("user32.dll")]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static extern bool DestroyMenu(nint hMenu);

    [DllImport("user32.dll")]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static extern bool GetCursorPos(out PointStruct lpPoint);

    [DllImport("user32.dll")]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static extern bool SetForegroundWindow(nint hWnd);

    public SystemTrayHost(
        nint windowHandle,
        Action onShow,
        Action onSave,
        Action onStop,
        Action onToggleAutoDetect,
        Action onExit,
        Func<(bool Capturing, bool AutoDetect, string ShortcutLabel)> stateProvider)
    {
        source = HwndSource.FromHwnd(windowHandle) ?? throw new InvalidOperationException("Ventana no inicializada.");
        this.onShow = onShow;
        this.onSave = onSave;
        this.onStop = onStop;
        this.onToggleAutoDetect = onToggleAutoDetect;
        this.onExit = onExit;
        this.stateProvider = stateProvider;

        var exePath = Environment.ProcessPath ?? Process.GetCurrentProcess().MainModule?.FileName ?? "";
        ushort iconIndex = 0;
        if (!string.IsNullOrEmpty(exePath))
            iconHandle = ExtractAssociatedIconW(0, exePath, ref iconIndex);

        source.AddHook(WndProc);
        var data = CreateData("FragClips · Listo");
        data.uFlags = NifMessage | NifTip | (iconHandle != 0 ? NifIcon : 0);
        added = Shell_NotifyIconW(NimAdd, ref data);
    }

    public void UpdateTooltip(string tip)
    {
        if (!added) return;
        var data = CreateData(tip);
        data.uFlags = NifTip;
        _ = Shell_NotifyIconW(NimModify, ref data);
    }

    public void ShowNotification(string title, string message)
    {
        if (!added) return;
        var data = CreateData("FragClips");
        data.uFlags = NifInfo;
        data.szInfoTitle = Truncate(title, 62);
        data.szInfo = Truncate(message, 250);
        data.dwInfoFlags = NiifInfo;
        _ = Shell_NotifyIconW(NimModify, ref data);
    }

    private NotifyIconData CreateData(string tip) => new()
    {
        cbSize = (uint)Marshal.SizeOf<NotifyIconData>(),
        hWnd = source.Handle,
        uID = 1,
        uCallbackMessage = WmAppTray,
        hIcon = iconHandle,
        szTip = Truncate(tip, 126),
        szInfo = "",
        szInfoTitle = ""
    };

    private static string Truncate(string text, int max) =>
        text.Length <= max ? text : text[..(max - 1)] + "…";

    private nint WndProc(nint hwnd, int msg, nint wparam, nint lparam, ref bool handled)
    {
        if ((uint)msg != WmAppTray) return 0;
        var mouseEvent = (uint)((long)lparam & 0xFFFF);
        if (mouseEvent is WmLButtonDblClk or WmLButtonUp)
        {
            handled = true;
            onShow();
        }
        else if (mouseEvent == WmRButtonUp)
        {
            handled = true;
            ShowContextMenu();
        }
        return 0;
    }

    private void ShowContextMenu()
    {
        var menu = CreatePopupMenu();
        if (menu == 0) return;
        try
        {
            var (capturing, autoDetect, shortcutLabel) = stateProvider();
            AppendMenuW(menu, MfString, CmdShow, "Mostrar FragClips");
            AppendMenuW(menu, MfSeparator, 0, null);
            AppendMenuW(menu, autoDetect ? MfString | MfChecked : MfString, CmdToggleAutoDetect, "Detección automática de juegos");
            AppendMenuW(menu, capturing ? MfString : MfString | MfGrayed, CmdSave, $"Guardar momento ({shortcutLabel})");
            AppendMenuW(menu, capturing ? MfString : MfString | MfGrayed, CmdStop, "Detener Instant Replay");
            AppendMenuW(menu, MfSeparator, 0, null);
            AppendMenuW(menu, MfString, CmdExit, "Salir de FragClips");

            GetCursorPos(out var pt);
            SetForegroundWindow(source.Handle);
            var selected = TrackPopupMenu(menu, TpmReturnCmd | TpmRightButton, pt.X, pt.Y, 0, source.Handle, 0);
            switch (selected)
            {
                case CmdShow: onShow(); break;
                case CmdToggleAutoDetect: onToggleAutoDetect(); break;
                case CmdSave: onSave(); break;
                case CmdStop: onStop(); break;
                case CmdExit: onExit(); break;
            }
        }
        finally
        {
            DestroyMenu(menu);
        }
    }

    public void Dispose()
    {
        source.RemoveHook(WndProc);
        if (added)
        {
            var data = CreateData("");
            _ = Shell_NotifyIconW(NimDelete, ref data);
            added = false;
        }
        if (iconHandle != 0)
        {
            DestroyIcon(iconHandle);
            iconHandle = 0;
        }
    }
}
