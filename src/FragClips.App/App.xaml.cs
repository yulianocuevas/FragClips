using System.Windows;

namespace FragClips.App;

public partial class App : Application
{
    private Mutex? instance;
    private EventWaitHandle? showSignal;
    private CancellationTokenSource? signalCts;

    protected override void OnStartup(StartupEventArgs e)
    {
        var mutexName = @"Local\FragClips.Desktop." + Environment.UserName;
        var eventName = @"Local\FragClips.ShowWindow." + Environment.UserName;

        instance = new Mutex(true, mutexName, out var owned);
        if (!owned)
        {
            // Wake the running background/tray instance instead of showing a blocking dialog.
            try
            {
                using var existing = EventWaitHandle.OpenExisting(eventName);
                existing.Set();
            }
            catch
            {
                MessageBox.Show(
                    "FragClips ya está abierto. Usa el icono de la bandeja o su ventana para configurar o guardar clips.",
                    "FragClips", MessageBoxButton.OK, MessageBoxImage.Information);
            }
            Shutdown();
            return;
        }

        base.OnStartup(e);
        AccessibilityTheme.Apply(Resources, SystemParameters.HighContrast);
        SystemParameters.StaticPropertyChanged += OnSystemAppearanceChanged;

        var startInBackground = e.Args.Any(a =>
            a.Equals("--background", StringComparison.OrdinalIgnoreCase)
            || a.Equals("--tray", StringComparison.OrdinalIgnoreCase));

        var window = new MainWindow(startInBackground);
        MainWindow = window;

        showSignal = new EventWaitHandle(false, EventResetMode.AutoReset, eventName);
        signalCts = new CancellationTokenSource();
        var token = signalCts.Token;
        var waitHandle = showSignal;
        _ = Task.Run(() =>
        {
            var handles = new WaitHandle[] { waitHandle, token.WaitHandle };
            while (!token.IsCancellationRequested)
            {
                var signaled = WaitHandle.WaitAny(handles);
                if (signaled != 0) break;
                Dispatcher.BeginInvoke(() => window.RestoreFromTray());
            }
        }, token);

        if (startInBackground)
            window.InitializeHidden();
        else
            window.Show();
    }

    protected override void OnExit(ExitEventArgs e)
    {
        SystemParameters.StaticPropertyChanged -= OnSystemAppearanceChanged;
        signalCts?.Cancel();
        signalCts?.Dispose();
        showSignal?.Dispose();
        instance?.Dispose();
        base.OnExit(e);
    }
    private void OnSystemAppearanceChanged(object? sender, System.ComponentModel.PropertyChangedEventArgs e)
    {
        if (e.PropertyName == nameof(SystemParameters.HighContrast))
            Dispatcher.BeginInvoke(() => AccessibilityTheme.Apply(Resources, SystemParameters.HighContrast));
    }
}
