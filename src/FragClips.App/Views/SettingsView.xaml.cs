using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using FragClips.Core.Input;

namespace FragClips.App.Views;

public partial class SettingsView : UserControl
{
    private void OpenThirdPartyNotices(object sender, RoutedEventArgs e) { Model?.OpenThirdPartyNotices(); }
    private void ChooseCaptureStorage(object sender, RoutedEventArgs e)
    {
        if (Model is null) return;
        var dialog = new Microsoft.Win32.OpenFolderDialog { Title = "Unidad o carpeta para el trabajo privado de FragClips" };
        if (dialog.ShowDialog(Window.GetWindow(this)) == true) Model.ChooseCaptureStorage(dialog.FolderName);
    }
    private async void RefreshAudioDevices(object sender, RoutedEventArgs e)
    { if (Model is not null) await Model.RefreshAudioDevicesAsync(); }
    private async void OrganizeLegacyStorage(object sender, RoutedEventArgs e)
    { if (DataContext is MainViewModel model) await model.OrganizeLegacyStorageAsync(); }
    private void OpenInternalStorage(object sender, RoutedEventArgs e)
    { if (DataContext is MainViewModel model) model.OpenInternalStorage(); }
    private Shortcut? candidate;
    private Shortcut? recordingCandidate;
    public event Func<Shortcut, (bool Assigned, string Message)>? ShortcutApplyRequested;
    public event Func<Shortcut, (bool Assigned, string Message)>? RecordingShortcutApplyRequested;

    public SettingsView() => InitializeComponent();

    private MainViewModel? Model => DataContext as MainViewModel;

    public bool IsCapturingShortcut => ShortcutInput.IsKeyboardFocused || RecordingShortcutInput.IsKeyboardFocused;
    public void SyncRecordingShortcut(string label) { RecordingShortcutInput.Text = label; recordingCandidate = null; }
    private void CaptureRecordingShortcut(object sender, KeyEventArgs e)
    {
        if (Model is null) return;
        var key = e.Key == Key.System ? e.SystemKey : e.Key;
        if (key == Key.Tab) return;
        e.Handled = true;
        if (key == Key.Escape) { SyncRecordingShortcut(Model.RecordingShortcutLabel); return; }
        if (key is Key.LeftAlt or Key.RightAlt or Key.LeftCtrl or Key.RightCtrl or Key.LeftShift or Key.RightShift or Key.LWin or Key.RWin) return;
        var pending = new Shortcut((uint)Keyboard.Modifiers, (uint)KeyInterop.VirtualKeyFromKey(key));
        try { pending.Validate(); recordingCandidate = pending; RecordingShortcutInput.Text = GlobalShortcut.Display(pending); }
        catch (ArgumentException ex) { Model.SetShortcutStatus(ex.Message); }
    }
    private void ApplyRecordingShortcut(object sender, RoutedEventArgs e)
    {
        if (Model is null || recordingCandidate is null || RecordingShortcutApplyRequested is null) return;
        var (assigned, message) = RecordingShortcutApplyRequested(recordingCandidate);
        if (assigned) { Model.AssignRecordingShortcut(recordingCandidate, message); SyncRecordingShortcut(Model.RecordingShortcutLabel); }
        else Model.SetShortcutStatus(message);
    }

    public void SyncShortcutDisplay(string label)
    {
        ShortcutInput.Text = label;
        candidate = null;
        ApplyShortcutButton.IsEnabled = false;
    }

    public void CapturePendingFromCurrent()
    {
        if (Model is null) return;
        if (RecordingShortcutInput.IsKeyboardFocused) {
            recordingCandidate = Model.RecordingShortcut;
            RecordingShortcutInput.Text = Model.RecordingShortcutLabel;
            return;
        }
        candidate = Model.SaveShortcut;
        ShortcutInput.Text = Model.ShortcutLabel;
        ApplyShortcutButton.IsEnabled = true;
    }

    private void CaptureShortcut(object sender, KeyEventArgs e)
    {
        if (Model is null) return;
        var key = e.Key == Key.System ? e.SystemKey : e.Key;
        if (key == Key.Tab && Keyboard.Modifiers == ModifierKeys.None) return;
        e.Handled = true;
        if (key == Key.Escape)
        {
            SyncShortcutDisplay(Model.ShortcutLabel);
            return;
        }
        if (key is Key.LeftAlt or Key.RightAlt or Key.LeftCtrl or Key.RightCtrl or Key.LeftShift or Key.RightShift or Key.LWin or Key.RWin)
            return;

        var pending = new Shortcut((uint)Keyboard.Modifiers, (uint)KeyInterop.VirtualKeyFromKey(key));
        try
        {
            pending.Validate();
            candidate = pending;
            ShortcutInput.Text = GlobalShortcut.Display(pending);
            ApplyShortcutButton.IsEnabled = true;
            Model.SetShortcutStatus("Pulsa Aplicar atajo para registrar la combinación.");
        }
        catch (ArgumentException ex)
        {
            candidate = null;
            ApplyShortcutButton.IsEnabled = false;
            Model.SetShortcutStatus(ex.Message);
        }
    }

    private void ApplyShortcut(object sender, RoutedEventArgs e)
    {
        if (Model is null || candidate is null || ShortcutApplyRequested is null) return;
        var (assigned, message) = ShortcutApplyRequested(candidate);
        if (assigned)
        {
            Model.AssignShortcut(candidate, message);
            SyncShortcutDisplay(Model.ShortcutLabel);
        }
        else
        {
            Model.SetShortcutStatus(message + " Sigue activo el atajo anterior si estaba registrado.");
        }
    }

    private void AddGame(object sender, RoutedEventArgs e)
    {
        if (Model is null) return;
        var dialog = new Microsoft.Win32.OpenFileDialog
        {
            Title = "Selecciona el ejecutable del juego, no el launcher",
            Filter = "Ejecutable del juego (*.exe)|*.exe",
            CheckFileExists = true
        };
        if (dialog.ShowDialog(Window.GetWindow(this)) == true) Model.AddGame(dialog.FileName);
    }

    private async void DiscoverPcGames(object sender, RoutedEventArgs e)
    {
        if (Model is not null) await Model.DiscoverAllPcGamesAsync();
    }

    private async void DiscoverFolder(object sender, RoutedEventArgs e)
    {
        if (Model is null) return;
        var dialog = new Microsoft.Win32.OpenFolderDialog { Title = "Selecciona una carpeta o disco con juegos instalados" };
        if (dialog.ShowDialog(Window.GetWindow(this)) == true)
            await Model.DiscoverFolderGamesAsync(dialog.FolderName);
    }

    private void RemoveGame(object sender, RoutedEventArgs e) => Model?.RemoveGame();

    private void ApplyMaxQuality(object sender, RoutedEventArgs e) => Model?.ApplyQualityPreset("max");
    private void ApplyUltraQuality(object sender, RoutedEventArgs e) => Model?.ApplyQualityPreset("ultra");
    private void ApplyBalancedQuality(object sender, RoutedEventArgs e) => Model?.ApplyQualityPreset("balanced");

    private async void CheckUpdates(object sender, RoutedEventArgs e)
    {
        if (Model is not null) await Model.CheckForUpdatesAsync(silent: false);
    }

    private async void InstallUpdate(object sender, RoutedEventArgs e)
    {
        if (Model is not null) await Model.DownloadAndInstallUpdateAsync();
    }

    private void OpenUpdatePage(object sender, RoutedEventArgs e) => Model?.OpenUpdateReleasePage();

    private void ChooseFolder(object sender, RoutedEventArgs e)
    {
        if (Model is null) return;
        var dialog = new Microsoft.Win32.OpenFolderDialog { Title = "Carpeta de clips de FragClips" };
        if (dialog.ShowDialog(Window.GetWindow(this)) == true) Model.ChooseFolder(dialog.FolderName);
    }
}
