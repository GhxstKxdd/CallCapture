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
    private readonly ObservableCollection<RecordingRow> _history = new();
    private readonly DispatcherTimer _timer = new() { Interval = TimeSpan.FromSeconds(1) };
    private readonly DispatcherTimer _driveRetryTimer = new() { Interval = TimeSpan.FromMinutes(1) };
    private readonly string _localRoot = Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.MyDocuments), "CallCapture", "Recordings");
    private readonly string _settingsPath = Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData), "CallCapture", "settings.json");
    private RecordingService? _recorder;
    private AudioFileReader? _playingReader;
    private WaveOutEvent? _player;
    private DateTime _startedAt;
    private string? _activeWavPath;
    private bool _syncRunning;

    public MainWindow()
    {
        InitializeComponent();
        HistoryList.ItemsSource = _history;
        LocalPathText.Text = _localRoot;
        Directory.CreateDirectory(_localRoot);
        LoadSettings();
        LoadHistory();
        _timer.Tick += (_, _) => TimerText.Text = (DateTime.Now - _startedAt).ToString(@"hh\:mm\:ss");
        _driveRetryTimer.Tick += async (_, _) => await SyncPendingCopiesAsync();
        _driveRetryTimer.Start();
        ShowDefaultDevices();
    }

    private async void Start_Click(object sender, RoutedEventArgs e)
    {
        StartButton.IsEnabled = false;
        try
        {
            var now = DateTime.Now;
            var workstation = Sanitize(Environment.MachineName);
            var folder = Path.Combine(_localRoot, now.ToString("yyyy"), now.ToString("MM"), workstation);
            Directory.CreateDirectory(folder);
            var wavPath = Path.Combine(folder, $"Recording_{now:yyyyMMdd_HHmmss}_{workstation}.wav");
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
            SessionText.Text = "Microphone + system audio · Saving locally";
            StartButton.IsEnabled = false;
            StopButton.IsEnabled = true;
            _timer.Start();
        }
        catch (Exception ex)
        {
            _recorder?.Dispose(); _recorder = null;
            StartButton.IsEnabled = true;
            MessageBox.Show(this, $"Could not start audio capture. Check that a microphone and playback device are available.\n\n{ex.Message}", "CallCapture", MessageBoxButton.OK, MessageBoxImage.Error);
        }
    }

    private async void Stop_Click(object sender, RoutedEventArgs e)
    {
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
            var driveCopied = TryCopyToDrive(mp3, DrivePathBox.Text.Trim(), IsDriveSyncReady());
            AddHistory(mp3, elapsed, driveCopied);
            StatusText.Text = "●  Recording saved";
            SessionText.Text = driveCopied ? "Saved locally and copied to the Google Drive sync folder" : "Saved locally · Drive sync folder unavailable or not configured";
            MessageBox.Show(this, driveCopied ? $"Recording saved and copied to the configured Google Drive sync folder.\n\n{mp3}" : $"Recording saved on this computer. It remains available locally until the Drive folder is configured and accessible.\n\n{mp3}", "Recording saved", MessageBoxButton.OK, MessageBoxImage.Information);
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
            _recorder?.Dispose(); _recorder = null; _activeWavPath = null;
            StartButton.IsEnabled = true; StopButton.IsEnabled = false;
        }
    }

    private bool TryCopyToDrive(string mp3, string? driveOverride = null, bool driveReady = true)
    {
        var drive = (driveOverride ?? DrivePathBox.Text).Trim();
        if (!driveReady || drive.Length == 0 || !Directory.Exists(drive)) return false;
        var date = File.GetCreationTime(mp3);
        var targetDir = Path.Combine(drive, date.ToString("yyyy"), date.ToString("MM"), Sanitize(Environment.MachineName));
        var target = Path.Combine(targetDir, Path.GetFileName(mp3));
        var pending = target + ".pending";
        try
        {
            Directory.CreateDirectory(targetDir);
            if (File.Exists(target)) return true;
            File.Copy(mp3, pending, overwrite: true);
            File.Move(pending, target, overwrite: false);
            return true;
        }
        catch (IOException) { try { if (File.Exists(pending)) File.Delete(pending); } catch { } return File.Exists(target); }
        catch (UnauthorizedAccessException) { try { if (File.Exists(pending)) File.Delete(pending); } catch { } return false; }
    }

    private void LoadHistory()
    {
        foreach (var file in Directory.EnumerateFiles(_localRoot, "*.mp3", SearchOption.AllDirectories).Concat(Directory.EnumerateFiles(_localRoot, "*.wav", SearchOption.AllDirectories)).OrderByDescending(File.GetCreationTime).Take(100)) AddHistory(file, TimeSpan.Zero, false, refresh: false);
        RefreshHistoryCount();
    }
    private void AddHistory(string path, TimeSpan duration, bool driveCopied, bool refresh = true)
    {
        var status = Path.GetExtension(path).Equals(".wav", StringComparison.OrdinalIgnoreCase) ? "Recovery WAV · review" : driveCopied ? "Copied to Drive folder" : "Saved locally";
        _history.Insert(0, new RecordingRow(Path.GetFileName(path), File.GetCreationTime(path).ToString("yyyy-MM-dd HH:mm"), duration == TimeSpan.Zero ? "—" : duration.ToString(@"hh\:mm\:ss"), status, path));
        if (_history.Count > 100) _history.RemoveAt(_history.Count - 1);
        if (refresh) RefreshHistoryCount();
    }
    private void RefreshHistoryCount() => HistoryCountText.Text = $"  ·  {_history.Count} recordings";
    private void HistoryList_SelectionChanged(object sender, System.Windows.Controls.SelectionChangedEventArgs e)
    {
        PlayRecordingButton.IsEnabled = _player is null && HistoryList.SelectedItem is RecordingRow;
    }
    private void HistoryList_MouseDoubleClick(object sender, System.Windows.Input.MouseButtonEventArgs e) => PlayRecording_Click(sender, e);
    private void PlayRecording_Click(object sender, RoutedEventArgs e)
    {
        if (HistoryList.SelectedItem is not RecordingRow row) return;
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
        PlayRecordingButton.IsEnabled = HistoryList.SelectedItem is RecordingRow;
        StopPlaybackButton.IsEnabled = false;
        if (player is not null) { try { player.Stop(); } catch { } player.Dispose(); }
        reader?.Dispose();
        if (StatusText.Text == "●  Playing recording")
        {
            StatusText.Text = "●  Ready to record";
            SessionText.Text = "Recording playback stopped.";
        }
    }
    private void LoadSettings()
    {
        try { if (File.Exists(_settingsPath)) { using var json = System.Text.Json.JsonDocument.Parse(File.ReadAllText(_settingsPath)); DrivePathBox.Text = json.RootElement.TryGetProperty("drivePath", out var p) ? p.GetString() ?? "" : ""; DriveFolderConfirmed.IsChecked = json.RootElement.TryGetProperty("driveFolderConfirmed", out var confirmed) && confirmed.GetBoolean(); } } catch { DrivePathBox.Text = ""; DriveFolderConfirmed.IsChecked = false; }
        UpdateDriveStatus();
    }
    private void SaveDrive_Click(object sender, RoutedEventArgs e)
    {
        var path = DrivePathBox.Text.Trim();
        if (path.Length > 0 && !Directory.Exists(path)) { MessageBox.Show(this, "That folder is not currently accessible. Existing recordings remain saved locally.", "Folder unavailable", MessageBoxButton.OK, MessageBoxImage.Warning); UpdateDriveStatus(); return; }
        if (path.Length > 0 && !IsGoogleDriveForDesktopRunning()) { MessageBox.Show(this, "Google Drive for Desktop is not running on this computer. Install it, sign into the Google account that should receive recordings, and choose a folder from its Drive location. Recordings will remain local until Drive is available.", "Google Drive not connected", MessageBoxButton.OK, MessageBoxImage.Warning); UpdateDriveStatus(); return; }
        if (path.Length > 0 && DriveFolderConfirmed.IsChecked != true) { MessageBox.Show(this, "Confirm that you signed into the intended Google account and selected a folder inside its Google Drive for Desktop location. An ordinary folder on this PC will not sync to Google Drive.", "Confirm Google Drive folder", MessageBoxButton.OK, MessageBoxImage.Warning); UpdateDriveStatus(); return; }
        Directory.CreateDirectory(Path.GetDirectoryName(_settingsPath)!);
        File.WriteAllText(_settingsPath, System.Text.Json.JsonSerializer.Serialize(new { drivePath = path, driveFolderConfirmed = DriveFolderConfirmed.IsChecked == true }));
        UpdateDriveStatus();
        _ = SyncPendingCopiesAsync();
    }
    private void BrowseDrive_Click(object sender, RoutedEventArgs e)
    {
        var dialog = new OpenFolderDialog { Title = "Choose the Google Drive for Desktop sync folder", Multiselect = false };
        if (Directory.Exists(DrivePathBox.Text.Trim())) dialog.InitialDirectory = DrivePathBox.Text.Trim();
        if (dialog.ShowDialog(this) == true) { DrivePathBox.Text = dialog.FolderName; DriveFolderConfirmed.IsChecked = false; UpdateDriveStatus(); }
    }
    private static bool IsGoogleDriveForDesktopRunning()
    {
        try
        {
            var processes = Process.GetProcessesByName("GoogleDriveFS");
            var found = processes.Length > 0;
            foreach (var process in processes) process.Dispose();
            return found;
        }
        catch { return false; }
    }
    private bool IsDriveSyncReady() => IsGoogleDriveForDesktopRunning() && DriveFolderConfirmed.IsChecked == true && Directory.Exists(DrivePathBox.Text.Trim());
    private void UpdateDriveStatus()
    {
        if (string.IsNullOrWhiteSpace(DrivePathBox.Text)) DriveStatusText.Text = IsGoogleDriveForDesktopRunning() ? "Drive for Desktop detected · choose a folder inside the signed-in account's Drive location" : "Google Drive for Desktop not detected · recordings stay local";
        else if (!IsGoogleDriveForDesktopRunning()) DriveStatusText.Text = "Drive for Desktop is not running · no Google account sync; recordings stay local";
        else if (!Directory.Exists(DrivePathBox.Text.Trim())) DriveStatusText.Text = "Selected Drive folder is unavailable · recordings stay local";
        else if (DriveFolderConfirmed.IsChecked != true) DriveStatusText.Text = "Confirm this is a folder in the intended signed-in Google Drive account";
        else DriveStatusText.Text = "Drive for Desktop is running · files copy to the selected folder; check its tray status for cloud upload completion";
    }
    private void ShowDefaultDevices()
    {
        try { using var device = WasapiCapture.GetDefaultCaptureDevice(); MicText.Text = device?.FriendlyName ?? "Default input device"; } catch { MicText.Text = "Default input device"; }
        try { using var device = WasapiLoopbackCapture.GetDefaultLoopbackCaptureDevice(); SystemText.Text = device?.FriendlyName ?? "Default playback device"; } catch { SystemText.Text = "Default playback device"; }
    }
    private void OpenLocal_Click(object sender, RoutedEventArgs e) { Directory.CreateDirectory(_localRoot); Process.Start(new ProcessStartInfo("explorer.exe", _localRoot) { UseShellExecute = true }); }
    private static string Sanitize(string value) { foreach (var c in Path.GetInvalidFileNameChars()) value = value.Replace(c, '_'); return value; }
    private async Task SyncPendingCopiesAsync()
    {
        UpdateDriveStatus();
        if (_syncRunning || !IsDriveSyncReady()) return;
        _syncRunning = true;
        try
        {
            var files = Directory.EnumerateFiles(_localRoot, "*.mp3", SearchOption.AllDirectories).ToArray();
            var drive = DrivePathBox.Text.Trim();
            var copied = await Task.Run(() => files.Count(file => TryCopyToDrive(file, drive, driveReady: true)));
            DriveStatusText.Text = $"{copied} recording(s) are in the selected Google Drive for Desktop folder. Check its tray status to confirm cloud upload; local originals are retained.";
        }
        catch { UpdateDriveStatus(); }
        finally { _syncRunning = false; }
    }
    protected override void OnClosed(EventArgs e) { _timer.Stop(); _driveRetryTimer.Stop(); StopPlayback(); _recorder?.Dispose(); base.OnClosed(e); }
    private sealed record RecordingRow(string Name, string Date, string Duration, string Status, string Path);
}
