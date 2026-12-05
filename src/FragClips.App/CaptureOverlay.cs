using System.Runtime.InteropServices;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Interop;
using System.Windows.Media;

namespace FragClips.App;

/// <summary>Separate, non-activating indicator. No hooks, injection, or capture of other windows.</summary>
internal sealed class CaptureOverlay : Window
{
    private readonly TextBlock text = new() { Foreground = Brushes.White, FontSize = 12, FontFamily = new FontFamily("Segoe UI"), MaxWidth = 340 };
    [StructLayout(LayoutKind.Sequential)] private struct NativeRect { public int Left, Top, Right, Bottom; }
    [DllImport("user32.dll")] private static extern nint GetForegroundWindow();
    [DllImport("user32.dll")] [return: MarshalAs(UnmanagedType.Bool)] private static extern bool GetWindowRect(nint window, out NativeRect rect);
    [DllImport("user32.dll", EntryPoint = "GetWindowLongPtrW")] private static extern nint GetWindowLong(nint window, int index);
    [DllImport("user32.dll", EntryPoint = "SetWindowLongPtrW")] private static extern nint SetWindowLong(nint window, int index, nint value);
    [DllImport("user32.dll")] [return: MarshalAs(UnmanagedType.Bool)] private static extern bool SetWindowDisplayAffinity(nint window, uint affinity);
    public CaptureOverlay()
    {
        Title = "FragClips · indicador";
        WindowStyle = WindowStyle.None; ResizeMode = ResizeMode.NoResize;
        AllowsTransparency = true; Background = Brushes.Transparent;
        ShowInTaskbar = false; ShowActivated = false; Focusable = false; Topmost = true;
        SizeToContent = SizeToContent.WidthAndHeight;
        Content = new Border { Background = new SolidColorBrush(Color.FromArgb(235, 18, 18, 25)),
            BorderBrush = new SolidColorBrush(Color.FromRgb(139, 92, 246)), BorderThickness = new Thickness(1),
            CornerRadius = new CornerRadius(8), Padding = new Thickness(12, 8, 12, 8), Child = text };
        SourceInitialized += (_, _) => {
            var handle = new WindowInteropHelper(this).Handle;
            SetWindowLong(handle, -20, GetWindowLong(handle, -20) | 0x08000000 | 0x00000020 | 0x00000080);
            SetWindowDisplayAffinity(handle, 0x11);
        };
    }
    public void Refresh(MainViewModel model)
    {
        var handle = (nint)model.CapturedWindowHandle;
        if (!model.ShowCaptureOverlay || !model.Busy || handle == 0 || GetForegroundWindow() != handle || !GetWindowRect(handle, out var rect))
        { if (IsVisible) Hide(); return; }
        text.Text = model.IsRecording ? "● GRABANDO  ·  " + model.Elapsed + "\n" + model.RecordingShortcutLabel + " finalizar"
            : "● FRAGCLIPS  ·  " + model.Elapsed + "\n" + model.ShortcutLabel + " guardar clip";
        if (!IsVisible) Show();
        var transform = PresentationSource.FromVisual(this)?.CompositionTarget?.TransformFromDevice ?? Matrix.Identity;
        var point = transform.Transform(new Point(rect.Left + 24, rect.Top + 40));
        Left = point.X; Top = point.Y;
    }
}
