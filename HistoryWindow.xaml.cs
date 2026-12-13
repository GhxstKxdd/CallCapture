using System.Collections.ObjectModel;
using System.Collections.Specialized;
using System.IO;
using System.Windows;
using System.Windows.Input;
using NAudio.Wave;

namespace CallCapture;

public partial class HistoryWindow : Window
{
    private AudioFileReader? _reader;
    private WaveOutEvent? _player;
    private ObservableCollection<RecordingEntry>? _recordings;
    private NotifyCollectionChangedEventHandler? _recordingsChanged;

    internal HistoryWindow(ObservableCollection<RecordingEntry> recordings)
    {
        InitializeComponent();
        _recordings = recordings;
        RecordingsList.ItemsSource = recordings;
        UpdateCount();
        _recordingsChanged = (_, _) => UpdateCount();
        recordings.CollectionChanged += _recordingsChanged;
    }

    private void UpdateCount()
    {
        if (_recordings is not null) HistoryCountText.Text = $"{_recordings.Count} recordings · stored on this computer";
    }

    private void RecordingsList_SelectionChanged(object sender, System.Windows.Controls.SelectionChangedEventArgs e)
        => PlayButton.IsEnabled = _player is null && RecordingsList.SelectedItem is RecordingEntry;

    private void RecordingsList_MouseDoubleClick(object sender, MouseButtonEventArgs e) => Play_Click(sender, e);

    private void Play_Click(object sender, RoutedEventArgs e)
    {
        if (RecordingsList.SelectedItem is not RecordingEntry recording) return;
        if (!File.Exists(recording.Path))
        {
            MessageBox.Show(this, "This recording file is no longer available.", "CallCapture", MessageBoxButton.OK, MessageBoxImage.Warning);
            return;
        }
        StopPlayback();
        try
        {
            _reader = new AudioFileReader(recording.Path);
            var player = new WaveOutEvent();
            _player = player;
            player.PlaybackStopped += (_, _) => Dispatcher.BeginInvoke(() =>
            {
                if (ReferenceEquals(_player, player)) StopPlayback();
            });
            player.Init(_reader);
            player.Play();
            PlayButton.IsEnabled = false;
            StopButton.IsEnabled = true;
            PlaybackStatusText.Text = $"Playing: {recording.Name}";
        }
        catch (Exception ex)
        {
            StopPlayback();
            MessageBox.Show(this, $"CallCapture could not play this file. It may be incomplete or damaged.\n\n{ex.Message}", "Playback error", MessageBoxButton.OK, MessageBoxImage.Error);
        }
    }

    private void Stop_Click(object sender, RoutedEventArgs e) => StopPlayback();

    private void StopPlayback()
    {
        var player = _player;
        var reader = _reader;
        _player = null;
        _reader = null;
        if (player is not null) { try { player.Stop(); } catch { } player.Dispose(); }
        reader?.Dispose();
        PlayButton.IsEnabled = RecordingsList.SelectedItem is RecordingEntry;
        StopButton.IsEnabled = false;
        PlaybackStatusText.Text = "Select a recording to play it.";
    }

    protected override void OnClosed(EventArgs e)
    {
        StopPlayback();
        if (_recordings is not null && _recordingsChanged is not null) _recordings.CollectionChanged -= _recordingsChanged;
        _recordings = null;
        base.OnClosed(e);
    }
}

