using System.IO;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using System.Windows.Threading;
using FragClips.Core.Editing;

namespace FragClips.App.Views;

public partial class EditorView : UserControl
{
    private readonly DispatcherTimer positionTimer = new() { Interval = TimeSpan.FromMilliseconds(200) };
    private bool draggingSeek;
    private bool hasPreview;
    private bool isPlaying;
    private bool updatingSeek;
    private EditSegment[] previewSegments = [];
    private int previewFps;

    public EditorView()
    {
        InitializeComponent();
        positionTimer.Tick += UpdatePosition;
    }

    private MainViewModel? Model => DataContext as MainViewModel;

    public void ResetPreview()
    {
        positionTimer.Stop();
        hasPreview = false;
        previewSegments = [];
        PreviewMarkActions.IsEnabled = false;
        isPlaying = false;
        EditorPlayer.Stop();
        EditorPlayer.Source = null;
        EditorPlaceholder.Visibility = Visibility.Visible;
        PreviewSeekSlider.IsEnabled = false;
        SetSeekValue(0);
        PlayPreviewButton.IsEnabled = false;
        PausePreviewButton.IsEnabled = false;
        PreviewTimeReadout.Text = "00:00 / 00:00";
    }

    public void PauseMedia()
    {
        EditorPlayer.Pause();
        isPlaying = false;
        positionTimer.Stop();
    }

    public void TogglePlayPause()
    {
        if (!hasPreview) return;
        if (isPlaying) PauseMedia();
        else PlayEditor(this, new RoutedEventArgs());
    }

    public void CloseMedia()
    {
        ResetPreview();
        EditorPlayer.Close();
    }

    private async void PreviewProject(object sender, RoutedEventArgs e)
    {
        if (Model is null) return;
        ResetPreview();
        var segments = Model.Timeline.Select(t => t.Segment).ToArray();
        var fps = Model.ExportFps;
        var preview = await Model.RenderProjectAsync(null);
        if (preview is not null && File.Exists(preview))
        {
            hasPreview = true;
            previewSegments = segments;
            previewFps = fps;
            EditorPlaceholder.Visibility = Visibility.Collapsed;
            EditorPlayer.Source = new Uri(Path.GetFullPath(preview), UriKind.Absolute);
            PlayPreviewButton.IsEnabled = true;
            PausePreviewButton.IsEnabled = true;
            EditorPlayer.Play();
            isPlaying = true;
            positionTimer.Start();
        }
    }

    private void PlayEditor(object sender, RoutedEventArgs e)
    {
        if (!hasPreview) return;
        EditorPlayer.Play();
        isPlaying = true;
        positionTimer.Start();
    }

    private void PauseEditor(object sender, RoutedEventArgs e) => PauseMedia();

    private void PreviewMediaOpened(object sender, RoutedEventArgs e)
    {
        if (EditorPlayer.NaturalDuration.HasTimeSpan)
        {
            PreviewSeekSlider.Maximum = Math.Max(0.1, EditorPlayer.NaturalDuration.TimeSpan.TotalSeconds);
            PreviewSeekSlider.IsEnabled = true;
            PreviewMarkActions.IsEnabled = true;
            UpdateTimeText(EditorPlayer.Position, EditorPlayer.NaturalDuration.TimeSpan);
        }
    }

    private void PreviewMediaEnded(object sender, RoutedEventArgs e)
    {
        isPlaying = false;
        positionTimer.Stop();
        EditorPlayer.Position = TimeSpan.Zero;
        SetSeekValue(0);
    }

    private void UpdatePosition(object? sender, EventArgs e)
    {
        if (draggingSeek || !EditorPlayer.NaturalDuration.HasTimeSpan) return;
        SetSeekValue(EditorPlayer.Position.TotalSeconds);
        UpdateTimeText(EditorPlayer.Position, EditorPlayer.NaturalDuration.TimeSpan);
    }

    private void UpdateTimeText(TimeSpan current, TimeSpan total) =>
        PreviewTimeReadout.Text = $"{current:mm\\:ss} / {total:mm\\:ss}";

    private void SeekStart(object sender, MouseButtonEventArgs e) => draggingSeek = true;

    private void SeekEnd(object sender, MouseButtonEventArgs e)
    {
        draggingSeek = false;
        if (EditorPlayer.NaturalDuration.HasTimeSpan)
            EditorPlayer.Position = TimeSpan.FromSeconds(PreviewSeekSlider.Value);
    }

    private void SeekChanged(object sender, RoutedPropertyChangedEventArgs<double> e)
    {
        if (updatingSeek) return;
        if (draggingSeek && EditorPlayer.NaturalDuration.HasTimeSpan)
            UpdateTimeText(TimeSpan.FromSeconds(PreviewSeekSlider.Value), EditorPlayer.NaturalDuration.TimeSpan);
        else if (hasPreview && EditorPlayer.NaturalDuration.HasTimeSpan)
        {
            EditorPlayer.Position = TimeSpan.FromSeconds(PreviewSeekSlider.Value);
            UpdateTimeText(EditorPlayer.Position, EditorPlayer.NaturalDuration.TimeSpan);
        }
    }

    private void SetSeekValue(double value)
    {
        updatingSeek = true;
        try { PreviewSeekSlider.Value = value; }
        finally { updatingSeek = false; }
    }

    private void MarkAtPlayhead(Action<MainViewModel, double> mark)
    {
        if (Model is not { } model || model.SelectedSegment is not { } selected) return;
        if (!hasPreview || !EditTimeline.TryMapSourceTime(previewSegments, previewFps,
                selected.Segment.Id, EditorPlayer.Position.TotalSeconds, out var sourceSeconds))
        {
            model.SetEditorMessage("Genera una vista previa y sitúa el cursor dentro del clip seleccionado antes de marcar.");
            return;
        }
        mark(model, sourceSeconds);
    }

    private void MarkInHere(object sender, RoutedEventArgs e) => MarkAtPlayhead((m, t) => m.MarkTrimInFromPlayhead(t));
    private void MarkOutHere(object sender, RoutedEventArgs e) => MarkAtPlayhead((m, t) => m.MarkTrimOutFromPlayhead(t));
    private void MarkSplitHere(object sender, RoutedEventArgs e) => MarkAtPlayhead((m, t) => m.MarkSplitFromPlayhead(t));

    private void ApplyTrim(object sender, RoutedEventArgs e) => Model?.ApplyTrim();
    private void SplitSegment(object sender, RoutedEventArgs e) => Model?.SplitSegment();
    private void MoveEarlier(object sender, RoutedEventArgs e) => Model?.MoveSegment(-1);
    private void MoveLater(object sender, RoutedEventArgs e) => Model?.MoveSegment(1);
    private void RemoveSegment(object sender, RoutedEventArgs e) => Model?.RemoveSegment();
    private void UndoEdit(object sender, RoutedEventArgs e) => Model?.UndoEdit();
    private void RedoEdit(object sender, RoutedEventArgs e) => Model?.RedoEdit();
    private void RestoreProject(object sender, RoutedEventArgs e) => Model?.RestoreProject();
    private void ApplyExportSettings(object sender, RoutedEventArgs e) => Model?.ApplyExportSettings();
    private void ClearMusic(object sender, RoutedEventArgs e) => Model?.ClearMusic();
    private void CancelExport(object sender, RoutedEventArgs e) => Model?.CancelExport();

    private void ChooseMusic(object sender, RoutedEventArgs e)
    {
        if (Model is null) return;
        var dialog = new Microsoft.Win32.OpenFileDialog
        {
            Title = "Añadir pista de música",
            Filter = "Audio|*.mp3;*.wav;*.m4a;*.flac;*.ogg;*.aac"
        };
        if (dialog.ShowDialog(Window.GetWindow(this)) == true) Model.ChooseMusic(dialog.FileName);
    }

    private async void SaveProject(object sender, RoutedEventArgs e)
    {
        if (Model is null) return;
        var dialog = new Microsoft.Win32.SaveFileDialog
        {
            Title = "Guardar proyecto",
            Filter = "Proyecto FragClips|*.fragclips",
            DefaultExt = ".fragclips"
        };
        if (dialog.ShowDialog(Window.GetWindow(this)) == true) await Model.SaveProjectAsync(dialog.FileName);
    }

    private async void LoadProject(object sender, RoutedEventArgs e)
    {
        if (Model is null) return;
        var dialog = new Microsoft.Win32.OpenFileDialog
        {
            Title = "Abrir proyecto",
            Filter = "Proyecto FragClips|*.fragclips"
        };
        if (dialog.ShowDialog(Window.GetWindow(this)) == true) await Model.LoadProjectAsync(dialog.FileName);
    }

    private async void ExportProject(object sender, RoutedEventArgs e)
    {
        if (Model is null) return;
        var dialog = new Microsoft.Win32.SaveFileDialog
        {
            Title = "Exportar MP4 nuevo",
            Filter = "Video MP4|*.mp4",
            DefaultExt = ".mp4",
            FileName = "FragClips-" + DateTime.Now.ToString("yyyyMMdd-HHmmss")
        };
        if (dialog.ShowDialog(Window.GetWindow(this)) == true) await Model.RenderProjectAsync(dialog.FileName);
    }

    private void EditorPlaybackFailed(object sender, ExceptionRoutedEventArgs e)
    {
        isPlaying = false;
        hasPreview = false;
        PreviewMarkActions.IsEnabled = false;
        PreviewSeekSlider.IsEnabled = false;
        positionTimer.Stop();
        Model?.SetEditorPlaybackError(e.ErrorException.Message);
    }
}
