using System.IO;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using System.Windows.Threading;

namespace FragClips.App.Views;

public partial class CaptureView : UserControl
{
    private readonly DispatcherTimer positionTimer = new() { Interval = TimeSpan.FromMilliseconds(200) };
    private bool draggingSeek;
    private bool isPlaying;
    private bool muted;
    private bool updatingSeek;
    private double lastVolume = 0.85;
    private string? loadedPath;

    public CaptureView()
    {
        InitializeComponent();
        positionTimer.Tick += UpdatePosition;
    }

    private MainViewModel? Model => DataContext as MainViewModel;

    public void LoadAndPlay(string path)
    {
        if (!File.Exists(path)) return;
        loadedPath = path;
        Player.Stop();
        Player.Source = new Uri(Path.GetFullPath(path), UriKind.Absolute);
        Player.Volume = muted ? 0 : VolumeSlider.Value;
        Player.Play();
        isPlaying = true;
        positionTimer.Start();
    }

    public void TogglePlayPause()
    {
        if (Model?.SelectedClip is null) return;
        if (isPlaying) { PauseMedia(); return; }
        PlayClip(this, new RoutedEventArgs());
    }

    public void PauseMedia()
    {
        Player.Pause();
        isPlaying = false;
        positionTimer.Stop();
    }

    public void CloseMedia()
    {
        positionTimer.Stop();
        isPlaying = false;
        loadedPath = null;
        Player.Stop();
        Player.Close();
        Player.Source = null;
    }

    private void ClipSelected(object sender, SelectionChangedEventArgs e)
    {
        var window = Window.GetWindow(this);
        // Never spin up video decoding in the background while user is playing a game with the window minimized.
        if (window is not null && (!window.IsVisible || window.WindowState == WindowState.Minimized))
            return;
        if (Model?.SelectedClip is { } clip && File.Exists(clip.Path))
        {
            if (string.Equals(loadedPath, clip.Path, StringComparison.OrdinalIgnoreCase)) return;
            loadedPath = clip.Path;
            Player.Stop();
            Player.Source = new Uri(Path.GetFullPath(clip.Path), UriKind.Absolute);
            Player.Volume = muted ? 0 : VolumeSlider.Value;
            SetSeekValue(0);
            TimeReadout.Text = "00:00 / 00:00";
            isPlaying = false;
            positionTimer.Stop();
        }
    }

    private void PlayClip(object sender, RoutedEventArgs e)
    {
        if (Model?.SelectedClip is not { } clip || !File.Exists(clip.Path)) return;
        if (!string.Equals(loadedPath, clip.Path, StringComparison.OrdinalIgnoreCase) || Player.Source is null)
        {
            loadedPath = clip.Path;
            Player.Source = new Uri(Path.GetFullPath(clip.Path), UriKind.Absolute);
        }
        Player.Volume = muted ? 0 : VolumeSlider.Value;
        Player.Play();
        isPlaying = true;
        positionTimer.Start();
    }

    private void PauseClip(object sender, RoutedEventArgs e) => PauseMedia();

    private void PlayerMediaOpened(object sender, RoutedEventArgs e)
    {
        if (Player.NaturalDuration.HasTimeSpan)
        {
            SeekSlider.Maximum = Math.Max(0.1, Player.NaturalDuration.TimeSpan.TotalSeconds);
            UpdateTimeText(Player.Position, Player.NaturalDuration.TimeSpan);
        }
    }

    private void PlayerMediaEnded(object sender, RoutedEventArgs e)
    {
        isPlaying = false;
        positionTimer.Stop();
        Player.Position = TimeSpan.Zero;
        SetSeekValue(0);
    }

    private void UpdatePosition(object? sender, EventArgs e)
    {
        if (draggingSeek || !Player.NaturalDuration.HasTimeSpan) return;
        SetSeekValue(Player.Position.TotalSeconds);
        UpdateTimeText(Player.Position, Player.NaturalDuration.TimeSpan);
    }

    private void UpdateTimeText(TimeSpan current, TimeSpan total) =>
        TimeReadout.Text = $"{current:mm\\:ss} / {total:mm\\:ss}";

    private void SeekStart(object sender, MouseButtonEventArgs e) => draggingSeek = true;

    private void SeekEnd(object sender, MouseButtonEventArgs e)
    {
        draggingSeek = false;
        if (Player.NaturalDuration.HasTimeSpan)
            Player.Position = TimeSpan.FromSeconds(SeekSlider.Value);
    }

    private void SeekChanged(object sender, RoutedPropertyChangedEventArgs<double> e)
    {
        if (updatingSeek) return;
        if (draggingSeek && Player.NaturalDuration.HasTimeSpan)
            UpdateTimeText(TimeSpan.FromSeconds(SeekSlider.Value), Player.NaturalDuration.TimeSpan);
        else if (Player.NaturalDuration.HasTimeSpan)
        {
            Player.Position = TimeSpan.FromSeconds(SeekSlider.Value);
            UpdateTimeText(Player.Position, Player.NaturalDuration.TimeSpan);
        }
    }

    private void SetSeekValue(double value)
    {
        updatingSeek = true;
        try { SeekSlider.Value = value; }
        finally { updatingSeek = false; }
    }

    private void VolumeChanged(object sender, RoutedPropertyChangedEventArgs<double> e)
    {
        if (Player is null) return;
        if (!muted) Player.Volume = VolumeSlider.Value;
        if (VolumeSlider.Value > 0) lastVolume = VolumeSlider.Value;
    }

    private void ToggleMute(object sender, RoutedEventArgs e)
    {
        muted = !muted;
        Player.Volume = muted ? 0 : lastVolume;
        MuteButton.Content = muted ? "\uE74F" : "\uE767";
    }

    private void PlaybackFailed(object sender, ExceptionRoutedEventArgs e)
    {
        isPlaying = false;
        positionTimer.Stop();
        Model?.SetPlaybackError(e.ErrorException.Message);
    }
}
