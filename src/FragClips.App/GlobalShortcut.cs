using System.Runtime.InteropServices;
using System.Windows.Input;
using System.Windows.Interop;
using FragClips.Core.Input;

namespace FragClips.App;

internal sealed class GlobalShortcut : IDisposable
{
    private readonly HwndSource source;
    private readonly Action pressed;
    private int registeredId;
    private Shortcut? current;
    private readonly int firstId;

    public GlobalShortcut(nint window, Action pressed, int firstId = 0x6101)
    {
        source = HwndSource.FromHwnd(window) ?? throw new InvalidOperationException("Ventana aún no inicializada.");
        this.pressed = pressed;
        this.firstId = firstId;
        source.AddHook(Receive);
    }

    [DllImport("user32.dll", SetLastError = true)]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static extern bool RegisterHotKey(nint window, int id, uint modifiers, uint key);

    [DllImport("user32.dll", SetLastError = true)]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static extern bool UnregisterHotKey(nint window, int id);

    public bool TryAssign(Shortcut shortcut, out string message)
    {
        try { shortcut.Validate(); }
        catch (ArgumentException ex) { message = ex.Message; return false; }
        if (current == shortcut)
        {
            message = "Atajo global activo: " + Display(shortcut);
            return true;
        }
        var nextId = registeredId == firstId ? firstId + 1 : firstId;
        // Acquire first: a rejected replacement must preserve the working shortcut.
        if (!RegisterHotKey(source.Handle, nextId, shortcut.Modifiers | 0x4000, shortcut.Key))
        {
            message = "Windows no pudo registrar " + Display(shortcut) + " (error " + Marshal.GetLastWin32Error()
                + "). Puede estar ocupado, por ejemplo por NVIDIA App. Elige otra combinación.";
            return false;
        }
        if (registeredId != 0) UnregisterHotKey(source.Handle, registeredId);
        registeredId = nextId;
        current = shortcut;
        message = "Atajo global activo: " + Display(shortcut);
        return true;
    }

    private nint Receive(nint window, int message, nint wparam, nint lparam, ref bool handled)
    {
        if (message == 0x0312 && (int)wparam == registeredId)
        {
            // Drop stale messages queued for a previous binding.
            var data = (long)lparam;
            if (current is not null && (uint)((data >> 16) & 0xffff) == current.Key && (uint)(data & 0xf) == current.Modifiers)
            {
                handled = true;
                pressed();
            }
        }
        return 0;
    }

    public static string Display(Shortcut shortcut)
    {
        var keys = new List<string>();
        if ((shortcut.Modifiers & 2) != 0) keys.Add("Ctrl");
        if ((shortcut.Modifiers & 1) != 0) keys.Add("Alt");
        if ((shortcut.Modifiers & 4) != 0) keys.Add("Mayús");
        if ((shortcut.Modifiers & 8) != 0) keys.Add("Win");
        keys.Add(FormatKeyName(KeyInterop.KeyFromVirtualKey((int)shortcut.Key)));
        return string.Join("+", keys);
    }

    private static string FormatKeyName(Key key) => key switch
    {
        >= Key.D0 and <= Key.D9 => ((char)('0' + (key - Key.D0))).ToString(),
        >= Key.NumPad0 and <= Key.NumPad9 => "Num " + (key - Key.NumPad0),
        Key.OemPlus => "+",
        Key.OemMinus => "-",
        Key.OemComma => ",",
        Key.OemPeriod => ".",
        Key.OemQuestion => "/",
        Key.OemSemicolon => ";",
        Key.OemQuotes => "'",
        Key.OemOpenBrackets => "[",
        Key.OemCloseBrackets => "]",
        Key.OemPipe => "\\",
        Key.OemTilde => "`",
        Key.Return => "Enter",
        Key.Space => "Espacio",
        Key.Back => "Retroceso",
        Key.Delete => "Supr",
        Key.Insert => "Ins",
        Key.Home => "Inicio",
        Key.End => "Fin",
        Key.Prior => "Re Pág",
        Key.Next => "Av Pág",
        Key.PrintScreen => "Impr Pant",
        _ => key.ToString()
    };

    public void Dispose()
    {
        if (registeredId != 0) UnregisterHotKey(source.Handle, registeredId);
        source.RemoveHook(Receive);
        registeredId = 0;
    }
}
