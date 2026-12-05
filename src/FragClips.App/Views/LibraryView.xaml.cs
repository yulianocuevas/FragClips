using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;

namespace FragClips.App.Views;

public partial class LibraryView : UserControl
{
    public event Action<string>? PlayRequested;
    public event Action? AddedToEditor;

    public LibraryView() => InitializeComponent();

    private MainViewModel? Model => DataContext as MainViewModel;

    public void FocusSearch()
    {
        SearchBox.Focus();
        SearchBox.SelectAll();
    }

    private async void ImportClips(object sender, RoutedEventArgs e)
    {
        if (Model is null) return;
        var dialog = new Microsoft.Win32.OpenFileDialog
        {
            Title = "Importar clips a la biblioteca",
            Filter = "Video|*.mp4;*.mkv;*.mov;*.webm;*.avi;*.m4v",
            Multiselect = true
        };
        if (dialog.ShowDialog(Window.GetWindow(this)) == true)
            await Model.ImportClipsAsync(dialog.FileNames);
    }

    private void ClearSearch(object sender, RoutedEventArgs e) => Model?.ClearSearch();

    private async void SearchKeyDown(object sender, KeyEventArgs e)
    {
        if (e.Key == Key.Enter && Model is not null)
        {
            e.Handled = true;
            await Model.SearchLibraryAsync();
        }
    }

    private async void FilterLibrary(object sender, RoutedEventArgs e)
    {
        if (Model is not null) await Model.SearchLibraryAsync();
    }

    private async void RenameClip(object sender, RoutedEventArgs e) { if (Model is not null) await Model.RenameClipAsync(); }
    private async void FavoriteClip(object sender, RoutedEventArgs e) { if (Model is not null) await Model.FavoriteClipAsync(); }
    private async void ForgetClip(object sender, RoutedEventArgs e) { if (Model is not null) await Model.ForgetClipAsync(); }
    private void RevealClip(object sender, RoutedEventArgs e) => Model?.RevealInExplorer(Model.SelectedLibraryClip?.Path);

    private void PlayLibraryClip(object sender, RoutedEventArgs e)
    {
        if (Model is not null && Model.PlayLibraryClip() && Model.SelectedClip is { } clip)
            PlayRequested?.Invoke(clip.Path);
    }

    private void ClipDoubleClicked(object sender, MouseButtonEventArgs e)
    {
        if (Model is not null && Model.HasPlayableLibraryClip && Model.PlayLibraryClip() && Model.SelectedClip is { } clip)
            PlayRequested?.Invoke(clip.Path);
    }

    private void AddToProject(object sender, RoutedEventArgs e)
    {
        if (Model is not null && Model.AddToProject())
            AddedToEditor?.Invoke();
    }
}
