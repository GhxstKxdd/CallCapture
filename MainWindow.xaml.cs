using System.Collections.ObjectModel;
using System.Diagnostics;
using System.IO;
using System.Windows;
using System.Windows.Threading;
using Microsoft.Win32;
using NAudio.CoreAudioApi;
using NAudio.Wave;

namespace CallCapture;

public partial class MainWindow : Window
{
    private readonly ObservableCollection<RecordingEntry> _history = new();
    private readonly DispatcherTimer _timer = new() { Interval = TimeSpan.FromSeconds(1) };
    private readonly DispatcherTimer _zoomMonitor = new() { Interval = TimeSpan.FromSeconds(1) };
    private readonly ZoomAudioActivityDetector _zoomDetector = new();
    private readonly string _localRoot = Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.MyDocuments), "CallCapture", "Recordings");
    private readonly string _settingsPath = Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData), "CallCapture", "settings.json");
    private readonly GoogleDriveService _googleDrive = new();
    private RecordingService? _recorder;
    private AudioFileReader? _playingReader;
    private WaveOutEvent? _player;
    private HistoryWindow? _historyWindow;
    private bool _autoStartedRecording;
    private int _zoomActivityTicks;
    private DateTime _lastZoomActivity;
    private DateTime _lastAutomaticStartAttempt;
    private DateTime _startedAt;
    private string? _activeWavPath;

    public MainWindow()
    {
        InitializeComponent();
        HistoryList.ItemsSource = _history;
        LocalPathText.Text = _localRoot;
        Directory.CreateDirectory(_localRoot);
        LoadHistory();
        AgentNameBox.Text = LoadAgentNameSetting();
        AutoZoomCheck.IsChecked = LoadAutoZoomSetting();
        GoogleAutoUploadCheck.IsChecked = LoadAutoUploadSetting();
        _timer.Tick += (_, _) => TimerText.Text = (DateTime.Now - _startedAt).ToString(@"hh\:mm\:ss");
        _zoomMonitor.Tick += ZoomMonitor_Tick;
        ShowDefaultDevices();
        UpdateDriveStatus();
    }

    private async void Start_Click(object sender, RoutedEventArgs e)
        => await StartRecordingAsync(automatic: false);

    private async Task StartRecordingAsync(bool automatic)
    {
        var agentName = AgentNameBox.Text.Trim();
        if (agentName.Length == 0)
        {
            if (!automatic) MessageBox.Show(this, "Enter and save this workstation's agent name before recording.", "Agent name required", MessageBoxButton.OK, MessageBoxImage.Information);
            else SessionText.Text = "Set an agent name before automatic recording can start.";
            if (!automatic) AgentNameBox.Focus();
            return;
        }
        agentName = Sanitize(agentName);
        AgentNameBox.Text = agentName;
        SaveAgentName(agentName);
        StartButton.IsEnabled = false;
        try
        {
            var now = DateTime.Now;
            var workstation = Sanitize(Environment.MachineName);
            var folder = Path.Combine(_localRoot, now.ToString("yyyy"), now.ToString("MM"), workstation);
            Directory.CreateDirectory(folder);
            var wavPath = Path.Combine(folder, $"Recording_{now:yyyyMMdd_HHmmss}_{agentName}_{workstation}.wav");
            _activeWavPath = wavPath;
            _recorder = new RecordingService();
            _recorder.CaptureInterrupted += message => Dispatcher.BeginInvoke(() =>
            {
                StatusText.Text = "●  Audio device interruption";
                StatusText.Foreground = new System.Windows.Media.SolidColorBrush(System.Windows.Media.Color.FromRgb(190, 55, 55));
                SessionText.Text = $"Capture interrupted: {message} · stop to save the recovery WAV";
            });
            await _recorder.StartAsync(wavPath);
            _startedAt = DateTime.Now;
            TimerText.Text = "00:00:00";
            StatusText.Text = "●  Recording in progress";
            StatusText.Foreground = new System.Windows.Media.SolidColorBrush(System.Windows.Media.Color.FromRgb(190, 55, 55));
            _autoStartedRecording = automatic;
            SessionText.Text = automatic ? "Auto-recording Zoom audio activity · ending after 60 seconds of silence" : "Microphone + system audio · Saving locally";
            StartButton.IsEnabled = false;
            StopButton.IsEnabled = true;
            _timer.Start();
        }
        catch (Exception ex)
        {
            _recorder?.Dispose(); _recorder = null;
            StartButton.IsEnabled = true;
            if (!automatic) MessageBox.Show(this, $"Could not start audio capture. Check that a microphone and playback device are available.\n\n{ex.Message}", "CallCapture", MessageBoxButton.OK, MessageBoxImage.Error);
            else SessionText.Text = $"Automatic recording could not start: {ex.Message}";
        }
    }

    private async void Stop_Click(object sender, RoutedEventArgs e)
        => await StopRecordingAsync(automatic: false);

    private async Task StopRecordingAsync(bool automatic)
    {
        if (_recorder is null) return;
        StopButton.IsEnabled = false;
        var elapsed = DateTime.Now - _startedAt;
        try
        {
            _timer.Stop();
            StopPlayback();
            var wav = await _recorder!.StopAsync();
            if (_recorder.CaptureError is { } captureError)
            {
                AddHistory(wav, elapsed, false);
                StatusText.Text = "●  Recovery audio saved";
                SessionText.Text = "Capture interrupted; retained a WAV recovery file that may contain gaps.";
                MessageBox.Show(this, $"Recording was interrupted and the recovery WAV may contain gaps. It was kept locally so you can review or play it.\n\n{wav}\n\n{captureError.Message}", "Recording interrupted", MessageBoxButton.OK, MessageBoxImage.Warning);
                return;
            }
            _recorder.Dispose(); _recorder = null;
            var mp3 = Path.ChangeExtension(wav, ".mp3");
            await Task.Run(() => RecordingService.ConvertToMp3(wav, mp3));
            var driveCopied = false;
            string? uploadProblem = null;
            if (GoogleAutoUploadCheck.IsChecked == true && _googleDrive.IsConnected)
            {
                try { await _googleDrive.UploadRecordingAsync(mp3); driveCopied = true; }
                catch (Exception ex) { uploadProblem = ex.Message; }
            }
            AddHistory(mp3, elapsed, driveCopied);
            StatusText.Text = "●  Recording saved";
            SessionText.Text = driveCopied ? "Saved locally and uploaded to Google Drive" : uploadProblem is null ? "Saved locally · connect Google to upload recordings" : "Saved locally · Google upload needs attention";
            UpdateDriveStatus(uploadProblem);
            if (uploadProblem is not null)
                MessageBox.Show(this, $"Recording saved locally, but Google Drive upload failed.\n\n{uploadProblem}\n\nThe local file is safe at:\n{mp3}", "Google Drive upload failed", MessageBoxButton.OK, MessageBoxImage.Warning);
            TimerText.Text = elapsed.ToString(@"hh\:mm\:ss");
        }
        catch (Exception ex)
        {
            StatusText.Text = "●  Save needs attention";
            SessionText.Text = "A recovery WAV was retained locally if capture data was available.";
            if (_activeWavPath is not null && File.Exists(_activeWavPath)) AddHistory(_activeWavPath, elapsed, false);
            MessageBox.Show(this, $"Recording finalization failed. Any recovery WAV has been retained locally.\n\n{ex.Message}", "CallCapture save error", MessageBoxButton.OK, MessageBoxImage.Error);
        }
        finally
        {
            _recorder?.Dispose(); _recorder = null; _activeWavPath = null; _autoStartedRecording = false;
            StartButton.IsEnabled = true; StopButton.IsEnabled = false;
        }
    }

    private void LoadHistory()
    {
        foreach (var file in Directory.EnumerateFiles(_localRoot, "*.mp3", SearchOption.AllDirectories).Concat(Directory.EnumerateFiles(_localRoot, "*.wav", SearchOption.AllDirectories)).OrderByDescending(File.GetCreationTime)) AddHistory(file, TimeSpan.Zero, false, refresh: false);
        RefreshHistoryCount();
    }
    private void AddHistory(string path, TimeSpan duration, bool driveCopied, bool refresh = true)
    {
        var status = Path.GetExtension(path).Equals(".wav", StringComparison.OrdinalIgnoreCase) ? "Recovery WAV · review" : driveCopied ? "Uploaded to Google Drive" : "Saved locally";
        _history.Insert(0, new RecordingEntry(Path.GetFileName(path), File.GetCreationTime(path).ToString("yyyy-MM-dd HH:mm"), duration == TimeSpan.Zero ? "—" : duration.ToString(@"hh\:mm\:ss"), status, path));
        if (refresh) RefreshHistoryCount();
    }
    private void RefreshHistoryCount() => HistoryCountText.Text = $"  ·  {_history.Count} recordings";
    private void HistoryList_SelectionChanged(object sender, System.Windows.Controls.SelectionChangedEventArgs e)
    {
        PlayRecordingButton.IsEnabled = _player is null && HistoryList.SelectedItem is RecordingEntry;
    }
    private void HistoryList_MouseDoubleClick(object sender, System.Windows.Input.MouseButtonEventArgs e) => PlayRecording_Click(sender, e);
    private void PlayRecording_Click(object sender, RoutedEventArgs e)
    {
        if (HistoryList.SelectedItem is not RecordingEntry row) return;
        if (!File.Exists(row.Path)) { MessageBox.Show(this, "This recording file is no longer available.", "CallCapture", MessageBoxButton.OK, MessageBoxImage.Warning); return; }
        StopPlayback();
        try
        {
            _playingReader = new AudioFileReader(row.Path);
            var player = new WaveOutEvent();
            _player = player;
            player.PlaybackStopped += (_, _) => Dispatcher.BeginInvoke(() =>
            {
                if (ReferenceEquals(_player, player)) StopPlayback();
            });
            player.Init(_playingReader);
            player.Play();
            PlayRecordingButton.IsEnabled = false;
            StopPlaybackButton.IsEnabled = true;
            StatusText.Text = "●  Playing recording";
            SessionText.Text = row.Name;
        }
        catch (Exception ex)
        {
            StopPlayback();
            MessageBox.Show(this, $"CallCapture could not play this file. It may be incomplete or damaged.\n\n{ex.Message}", "Playback error", MessageBoxButton.OK, MessageBoxImage.Error);
        }
    }
    private void StopPlayback_Click(object sender, RoutedEventArgs e) => StopPlayback();
    private void StopPlayback()
    {
        var player = _player;
        var reader = _playingReader;
        _player = null;
        _playingReader = null;
        PlayRecordingButton.IsEnabled = HistoryList.SelectedItem is RecordingEntry;
        StopPlaybackButton.IsEnabled = false;
        if (player is not null) { try { player.Stop(); } catch { } player.Dispose(); }
        reader?.Dispose();
        if (StatusText.Text == "●  Playing recording")
        {
            StatusText.Text = "●  Ready to record";
            SessionText.Text = "Recording playback stopped.";
        }
    }
    private bool LoadAutoUploadSetting()
    {
        try
        {
            if (!File.Exists(_settingsPath)) return true;
            using var json = System.Text.Json.JsonDocument.Parse(File.ReadAllText(_settingsPath));
            return !json.RootElement.TryGetProperty("autoUpload", out var value) || value.GetBoolean();
        }
        catch { return true; }
    }
    private string LoadAgentNameSetting()
    {
        try
        {
            if (!File.Exists(_settingsPath)) return string.Empty;
            using var json = System.Text.Json.JsonDocument.Parse(File.ReadAllText(_settingsPath));
            return json.RootElement.TryGetProperty("agentName", out var value) ? value.GetString() ?? string.Empty : string.Empty;
        }
        catch { return string.Empty; }
    }
    private bool LoadAutoZoomSetting()
    {
        try
        {
            if (!File.Exists(_settingsPath)) return false;
            using var json = System.Text.Json.JsonDocument.Parse(File.ReadAllText(_settingsPath));
            return json.RootElement.TryGetProperty("autoZoomDetection", out var value) && value.GetBoolean();
        }
        catch { return false; }
    }
    private void SaveAgentName_Click(object sender, RoutedEventArgs e)
    {
        var value = AgentNameBox.Text.Trim();
        if (value.Length == 0)
        {
            MessageBox.Show(this, "Enter an agent name to use in recording filenames.", "Agent name required", MessageBoxButton.OK, MessageBoxImage.Information);
            AgentNameBox.Focus();
            return;
        }
        value = Sanitize(value);
        AgentNameBox.Text = value;
        SaveAgentName(value);
        SessionText.Text = $"Agent name saved: {value}";
    }
    private void SaveAgentName(string agentName)
    {
        Directory.CreateDirectory(Path.GetDirectoryName(_settingsPath)!);
        File.WriteAllText(_settingsPath, System.Text.Json.JsonSerializer.Serialize(new { autoUpload = GoogleAutoUploadCheck.IsChecked == true, agentName, autoZoomDetection = AutoZoomCheck.IsChecked == true }));
    }
    private void SaveAutoUploadSetting()
    {
        Directory.CreateDirectory(Path.GetDirectoryName(_settingsPath)!);
        File.WriteAllText(_settingsPath, System.Text.Json.JsonSerializer.Serialize(new { autoUpload = GoogleAutoUploadCheck.IsChecked == true, agentName = AgentNameBox.Text.Trim(), autoZoomDetection = AutoZoomCheck.IsChecked == true }));
    }
    private void AutoZoom_Changed(object sender, RoutedEventArgs e)
    {
        if (!IsInitialized) return;
        SaveAutoZoomSetting();
        if (AutoZoomCheck.IsChecked == true)
        {
            _zoomActivityTicks = 0;
            _zoomMonitor.Start();
            SessionText.Text = "Monitoring Zoom audio activity · experimental automatic detection";
        }
        else
        {
            _zoomMonitor.Stop();
            _zoomActivityTicks = 0;
            if (_autoStartedRecording) _ = StopRecordingAsync(automatic: true);
            else if (_recorder is null) SessionText.Text = "Automatic Zoom detection is off.";
        }
    }
    private void SaveAutoZoomSetting()
    {
        Directory.CreateDirectory(Path.GetDirectoryName(_settingsPath)!);
        File.WriteAllText(_settingsPath, System.Text.Json.JsonSerializer.Serialize(new { autoUpload = GoogleAutoUploadCheck.IsChecked == true, agentName = AgentNameBox.Text.Trim(), autoZoomDetection = AutoZoomCheck.IsChecked == true }));
    }
    private async void ZoomMonitor_Tick(object? sender, EventArgs e)
    {
        bool active;
        try { active = _zoomDetector.HasZoomAudioActivity(); }
        catch (Exception ex)
        {
            StatusText.Text = "●  Zoom detection unavailable";
            SessionText.Text = $"Could not inspect Zoom audio activity: {ex.Message}";
            return;
        }

        if (active)
        {
            _lastZoomActivity = DateTime.Now;
            _zoomActivityTicks++;
            if (_recorder is null && _zoomActivityTicks >= 2 && DateTime.Now - _lastAutomaticStartAttempt >= TimeSpan.FromSeconds(15))
            {
                _lastAutomaticStartAttempt = DateTime.Now;
                await StartRecordingAsync(automatic: true);
            }
            return;
        }

        _zoomActivityTicks = 0;
        if (_autoStartedRecording && _recorder is not null && DateTime.Now - _lastZoomActivity >= TimeSpan.FromSeconds(60))
        {
            SessionText.Text = "No Zoom audio activity for 60 seconds · saving this recording.";
            await StopRecordingAsync(automatic: true);
            SessionText.Text = "Recording ended after Zoom audio became quiet.";
        }
    }
    private void OpenHistory_Click(object sender, RoutedEventArgs e)
    {
        if (_historyWindow is null)
        {
            _historyWindow = new HistoryWindow(_history);
            _historyWindow.Owner = this;
            _historyWindow.Closed += (_, _) => _historyWindow = null;
            _historyWindow.Show();
            return;
        }
        _historyWindow.Activate();
    }
    private void GoogleAutoUpload_Changed(object sender, RoutedEventArgs e)
    {
        if (!IsInitialized) return;
        SaveAutoUploadSetting();
        UpdateDriveStatus();
    }
    private async void ConnectGoogle_Click(object sender, RoutedEventArgs e)
    {
        ConnectGoogleButton.IsEnabled = false;
        try
        {
            if (!_googleDrive.HasClientSecret)
            {
                var clientJsonDialog = new OpenFileDialog
                {
                    Title = "Choose the Google OAuth client JSON downloaded from Cloud Console",
                    Filter = "OAuth client JSON (*.json)|*.json|All files (*.*)|*.*",
                    CheckFileExists = true,
                    Multiselect = false
                };
                if (clientJsonDialog.ShowDialog(this) != true) return;
                await _googleDrive.ImportClientJsonAsync(clientJsonDialog.FileName);
            }
            DriveStatusText.Text = "Waiting for Google sign-in in your browser…";
            await _googleDrive.ConnectAsync();
            UpdateDriveStatus("Connected. New recordings will upload to the selected Drive folder when automatic upload is enabled.");
        }
        catch (Exception ex) { UpdateDriveStatus(ex.Message); }
        finally { ConnectGoogleButton.IsEnabled = true; }
    }
    private async void DisconnectGoogle_Click(object sender, RoutedEventArgs e)
    {
        if (MessageBox.Show(this, "Disconnect Google Drive from CallCapture? New recordings will stay on this computer.", "Disconnect Google account", MessageBoxButton.YesNo, MessageBoxImage.Question) != MessageBoxResult.Yes) return;
        try { await _googleDrive.DisconnectAsync(); UpdateDriveStatus("Google account disconnected."); }
        catch (Exception ex) { UpdateDriveStatus(ex.Message); }
    }
    private void UpdateDriveStatus(string? detail = null)
    {
        DisconnectGoogleButton.IsEnabled = _googleDrive.IsConnected;
        ConnectGoogleButton.Content = _googleDrive.IsConnected ? "Change Drive folder" : "Connect Google Drive";
        DriveStatusText.Text = detail ?? (_googleDrive.IsConnected
            ? $"Connected to '{_googleDrive.DestinationName}'{(_googleDrive.IsSharedDriveDestination ? " in a Shared Drive" : " in My Drive")}. New recordings upload here."
            : "No Google Drive folder connected · recordings stay on this computer");
    }
    private void ShowDefaultDevices()
    {
        try { using var device = WasapiCapture.GetDefaultCaptureDevice(); MicText.Text = device?.FriendlyName ?? "Default input device"; } catch { MicText.Text = "Default input device"; }
        try { using var device = WasapiLoopbackCapture.GetDefaultLoopbackCaptureDevice(); SystemText.Text = device?.FriendlyName ?? "Default playback device"; } catch { SystemText.Text = "Default playback device"; }
    }
    private void OpenLocal_Click(object sender, RoutedEventArgs e) { Directory.CreateDirectory(_localRoot); Process.Start(new ProcessStartInfo("explorer.exe", _localRoot) { UseShellExecute = true }); }
    private static string Sanitize(string value) { foreach (var c in Path.GetInvalidFileNameChars()) value = value.Replace(c, '_'); return value; }
    protected override void OnClosed(EventArgs e) { _timer.Stop(); _zoomMonitor.Stop(); StopPlayback(); _recorder?.Dispose(); _historyWindow?.Close(); base.OnClosed(e); }
}

