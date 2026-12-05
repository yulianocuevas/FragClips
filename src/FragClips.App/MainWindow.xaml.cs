using System.ComponentModel;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using System.Windows.Interop;
using System.Windows.Threading;
using FragClips.Core.Input;

namespace FragClips.App;

public partial class MainWindow : Window
{
    private readonly MainViewModel model;
    private readonly bool startInBackground;
    private bool closing;
    private bool finalClose;
    private bool forceExit;
    private bool backgroundNoticeShown;
    private GlobalShortcut? shortcut;
    private GlobalShortcut? recordingShortcut;
    private readonly CaptureOverlay overlay = new();
    private SystemTrayHost? trayHost;
    private readonly DispatcherTimer gameTimer = new() { Interval = TimeSpan.FromSeconds(1) };
    private Task workspaceInitialization = Task.CompletedTask;

    public MainWindow() : this(false) { }

    public MainWindow(bool startInBackground) : this(startInBackground, null) { }
    internal MainWindow(bool startInBackground, AppPaths? appPaths)
    {
        this.startInBackground = startInBackground;
        InitializeComponent();
        ClampToWorkArea();

        model = appPaths is null ? new MainViewModel() : new MainViewModel(appPaths);
        DataContext = model;
        Closing += OnClosing;
        SourceInitialized += InitializeAutomation;

        model.ProjectChanged += () => EditorSection.ResetPreview();
        model.ClipSaved += OnClipSaved;
        model.ClipSaveRejected += OnClipSaveRejected;
        model.GameArmed += OnGameArmed;
        model.UpdateDiscovered += OnUpdateDiscovered;
        model.ShutdownForUpdateRequested += () => { forceExit = true; Close(); return Task.CompletedTask; };
        model.PropertyChanged += OnModelPropertyChanged;

        LibrarySection.PlayRequested += path =>
        {
            WorkspaceTabs.SelectedIndex = 0;
            CaptureSection.LoadAndPlay(path);
        };
        LibrarySection.AddedToEditor += () => WorkspaceTabs.SelectedIndex = 2;
        SettingsSection.ShortcutApplyRequested += ApplyShortcut;
        SettingsSection.RecordingShortcutApplyRequested += ApplyRecordingShortcut;

        gameTimer.Tick += async (_, _) => { await model.PollGamesAsync(); if (!closing) overlay.Refresh(model); };
    }

    internal void InitializeHidden()
    {
        ShowInTaskbar = false;
        Visibility = Visibility.Hidden;
        _ = new WindowInteropHelper(this).EnsureHandle();
    }

    private void ClampToWorkArea()
    {
        var work = SystemParameters.WorkArea;
        MinWidth = Math.Min(MinWidth, Math.Max(480, work.Width - 24));
        MinHeight = Math.Min(MinHeight, Math.Max(360, work.Height - 24));
        if (Width > work.Width) Width = Math.Max(MinWidth, work.Width - 24);
        if (Height > work.Height) Height = Math.Max(MinHeight, work.Height - 24);
    }

    private async void InitializeAutomation(object? sender, EventArgs e)
    {
        await model.InitializeCaptureSettingsAsync();
        await model.InitializeAutomationAsync();
        if (closing) return;

        var hwnd = new WindowInteropHelper(this).Handle;
        shortcut = new GlobalShortcut(hwnd, () =>
        {
            if (SettingsSection.IsCapturingShortcut)
            {
                SettingsSection.CapturePendingFromCurrent();
                return;
            }
            model.SaveFromShortcut();
        });
        var ready = shortcut.TryAssign(model.SaveShortcut, out var message);
        model.SetShortcutRegistration(ready, message);
        SettingsSection.SyncShortcutDisplay(model.ShortcutLabel);
        recordingShortcut = new GlobalShortcut(hwnd, () => {
            if (SettingsSection.IsCapturingShortcut) SettingsSection.CapturePendingFromCurrent();
            else model.ToggleRecording();
        }, 0x6201);
        if (!recordingShortcut.TryAssign(model.RecordingShortcut, out var recordingMessage)) model.SetShortcutStatus(recordingMessage);
        SettingsSection.SyncRecordingShortcut(model.RecordingShortcutLabel);

        if (!model.IsDiagnostic) trayHost = new SystemTrayHost(
            hwnd,
            onShow: RestoreFromTray,
            onSave: () => model.SaveFromShortcut(),
            onStop: () => _ = model.StopAsync(),
            onToggleAutoDetect: () => model.AutoDetect = !model.AutoDetect,
            onExit: () => { forceExit = true; Close(); },
            stateProvider: () => (model.Busy, model.AutoDetect, model.ShortcutLabel));
        trayHost?.UpdateTooltip(model.TrayWatcherTooltip);

        if (startInBackground && model.AutoDetect)
        {
            trayHost?.ShowNotification("FragClips listo en segundo plano",
                $"Vigilando tus juegos. Al abrir uno, pulsa {model.ShortcutLabel} para guardar clips.");
        }

        gameTimer.Start();
        _ = model.RefreshSourcesAsync(silent: true);
        workspaceInitialization = model.InitializeWorkspaceAsync();
        await workspaceInitialization;

        if (!closing && model.AutoCheckUpdates && !string.IsNullOrWhiteSpace(model.UpdateRepository))
        {
            _ = Task.Run(async () =>
            {
                try { await Task.Delay(5000); } catch { return; }
                if (!closing) await Dispatcher.InvokeAsync(() => _ = model.CheckForUpdatesAsync(silent: true));
            });
        }
    }

    private (bool Assigned, string Message) ApplyShortcut(Shortcut candidate)
    {
        if (candidate == model.RecordingShortcut) return (false, "El atajo ya está asignado a grabación continua.");
        if (shortcut is null) return (false, "Controlador de atajos no inicializado.");
        var ok = shortcut.TryAssign(candidate, out var message);
        return (ok, message);
    }
    private (bool Assigned, string Message) ApplyRecordingShortcut(Shortcut candidate)
    {
        if (candidate == model.SaveShortcut) return (false, "El atajo ya está asignado a guardar clip.");
        if (recordingShortcut is null) return (false, "Atajo de grabación no inicializado.");
        var assigned = recordingShortcut.TryAssign(candidate, out var message);
        return (assigned, message);
    }

    private void OnClipSaved(ClipItem item)
    {
        if (model.SoundFeedback) FeedbackSound.PlaySaved();
        if (!IsVisible || WindowState == WindowState.Minimized || !IsActive)
            trayHost?.ShowNotification("FragClips · Clip guardado", $"{item.Title} guardado en tu biblioteca.");
    }

    private void OnClipSaveRejected(string reason)
    {
        if (model.SoundFeedback) FeedbackSound.PlayRejected();
        if (!IsVisible || WindowState == WindowState.Minimized || !IsActive)
            trayHost?.ShowNotification("FragClips · No se pudo guardar", reason);
    }

    private void OnGameArmed(string gameName)
    {
        if (model.SoundFeedback) FeedbackSound.PlayReady();
        trayHost?.UpdateTooltip(model.TrayWatcherTooltip);
        trayHost?.ShowNotification($"FragClips listo · {gameName}",
            $"Instant Replay activo. Pulsa {model.ShortcutLabel} para guardar los últimos {model.ClipSeconds} s.");
    }

    private void OnUpdateDiscovered(FragClips.Core.Updates.UpdateRelease release)
    {
        trayHost?.ShowNotification($"FragClips · Nueva versión v{release.Version}",
            "Disponible en GitHub Releases. Abre Ajustes → Atajos y sistema para actualizar.");
    }

    private void OnModelPropertyChanged(object? sender, PropertyChangedEventArgs e)
    {
        if (e.PropertyName is nameof(MainViewModel.Status) or nameof(MainViewModel.Busy) or nameof(MainViewModel.AutoDetect) or nameof(MainViewModel.ShortcutLabel))
            trayHost?.UpdateTooltip(model.TrayWatcherTooltip);
    }

    internal void RestoreFromTray()
    {
        ShowInTaskbar = true;
        Show();
        if (WindowState == WindowState.Minimized) WindowState = WindowState.Normal;
        Activate();
        Topmost = true;
        Topmost = false;
    }

    private async void OnClosing(object? sender, CancelEventArgs e)
    {
        if (finalClose) return;
        e.Cancel = true;
        if (closing) return;

        var keepWatching = model.AutoDetect && model.MinimizeToTray;
        if (!forceExit && (model.Busy || model.Exporting || keepWatching))
        {
            if (model.MinimizeToTray && trayHost is not null)
            {
                Hide();
                ShowInTaskbar = false;
                if (model.Busy || model.Exporting)
                {
                    trayHost.ShowNotification("FragClips sigue activo en segundo plano",
                        $"Usa {model.ShortcutLabel} para guardar clips o clic derecho en el icono de la bandeja para salir.");
                }
                else if (!backgroundNoticeShown)
                {
                    backgroundNoticeShown = true;
                    trayHost.ShowNotification("FragClips vigilando tus juegos",
                        $"Al abrir Call of Duty u otro juego reconocido, Instant Replay se activará solo ({model.ShortcutLabel}).");
                }
                return;
            }
            if (model.Busy || model.Exporting)
            {
                var confirm = MessageBox.Show(this,
                    "Hay una captura o exportación en curso. ¿Seguro que quieres cerrar FragClips y detenerla?",
                    "FragClips", MessageBoxButton.YesNo, MessageBoxImage.Warning);
                if (confirm != MessageBoxResult.Yes) return;
            }
        }

        closing = true;
        gameTimer.Stop();
        CaptureSection.CloseMedia();
        EditorSection.CloseMedia();
        shortcut?.Dispose();
        recordingShortcut?.Dispose();
        overlay.Close();
        trayHost?.Dispose();
        await model.ShutdownAsync();
        await workspaceInitialization;
        finalClose = true;
        Close();
    }

    private void WindowPreviewKeyDown(object sender, KeyEventArgs e)
    {
        if (SettingsSection.IsCapturingShortcut) return;
        var typingInTextBox = Keyboard.FocusedElement is TextBox;

        if (Keyboard.Modifiers == ModifierKeys.Control)
        {
            switch (e.Key)
            {
                case Key.D1: WorkspaceTabs.SelectedIndex = 0; e.Handled = true; return;
                case Key.D2: WorkspaceTabs.SelectedIndex = 1; e.Handled = true; return;
                case Key.D3: WorkspaceTabs.SelectedIndex = 2; e.Handled = true; return;
                case Key.D4: WorkspaceTabs.SelectedIndex = 3; e.Handled = true; return;
                case Key.F:
                    WorkspaceTabs.SelectedIndex = 1;
                    Dispatcher.BeginInvoke(() => LibrarySection.FocusSearch(), DispatcherPriority.Input);
                    e.Handled = true;
                    return;
                case Key.Z when WorkspaceTabs.SelectedIndex == 2 && !typingInTextBox && model.CanUndo:
                    model.UndoEdit();
                    e.Handled = true;
                    return;
                case Key.Y when WorkspaceTabs.SelectedIndex == 2 && !typingInTextBox && model.CanRedo:
                    model.RedoEdit();
                    e.Handled = true;
                    return;
            }
        }

        if (!typingInTextBox && Keyboard.Modifiers == ModifierKeys.None)
        {
            if (e.Key == Key.Space)
            {
                if (WorkspaceTabs.SelectedIndex == 0) { CaptureSection.TogglePlayPause(); e.Handled = true; }
                else if (WorkspaceTabs.SelectedIndex == 2) { EditorSection.TogglePlayPause(); e.Handled = true; }
            }
            else if (e.Key == Key.Delete && WorkspaceTabs.SelectedIndex == 2 && model.HasSelectedSegment && model.CanEdit)
            {
                model.RemoveSegment();
                e.Handled = true;
            }
        }
    }

    private void WindowStateChanged(object? sender, EventArgs e)
    {
        if (MaximizeButton is not null)
            MaximizeButton.Content = WindowState == WindowState.Maximized ? "\uE923" : "\uE922";
    }

    private void MinimizeWindow(object sender, RoutedEventArgs e) => SystemCommands.MinimizeWindow(this);

    private void ToggleMaximize(object sender, RoutedEventArgs e)
    {
        if (WindowState == WindowState.Maximized) SystemCommands.RestoreWindow(this);
        else SystemCommands.MaximizeWindow(this);
    }

    private void CloseWindow(object sender, RoutedEventArgs e) => Close();

    private void WorkspaceChanged(object sender, SelectionChangedEventArgs e)
    {
        if (model is null || !ReferenceEquals(e.Source, WorkspaceTabs)) return;
        if (WorkspaceTabs.SelectedIndex != 0) CaptureSection.PauseMedia();
        if (WorkspaceTabs.SelectedIndex != 2) EditorSection.PauseMedia();
    }
}
