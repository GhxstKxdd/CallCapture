using System.IO;
using System.Diagnostics;
using NAudio.Wave;
using NAudio.Wave.SampleProviders;
using NAudio.CoreAudioApi;

namespace CallCapture;

/// <summary>Captures the default Windows microphone and WASAPI playback loopback and mixes them in real time.</summary>
internal sealed class RecordingService : IDisposable
{
    private const int MixRate = 48000;
    private WasapiCapture? _microphone;
    private WasapiLoopbackCapture? _loopback;
    private BufferedWaveProvider? _micBuffer;
    private BufferedWaveProvider? _systemBuffer;
    private MediaFoundationResampler? _micResampler;
    private MediaFoundationResampler? _systemResampler;
    private WaveFileWriter? _writer;
    private CancellationTokenSource? _cancel;
    private Task? _pump;
    private string? _wavPath;
    private Exception? _captureError;
    private bool _stopping;

    public Exception? CaptureError => _captureError;
    public event Action<string>? CaptureInterrupted;

    public async Task StartAsync(string wavPath)
    {
        _wavPath = wavPath;
        _microphone = new WasapiCapture();
        _loopback = new WasapiLoopbackCapture();
        _micBuffer = MakeBuffer(_microphone.WaveFormat);
        _systemBuffer = MakeBuffer(_loopback.WaveFormat);
        _microphone.DataAvailable += (_, e) => Push(_micBuffer, e.Buffer, e.BytesRecorded);
        _loopback.DataAvailable += (_, e) => Push(_systemBuffer, e.Buffer, e.BytesRecorded);
        _microphone.RecordingStopped += CaptureStopped;
        _loopback.RecordingStopped += CaptureStopped;

        var outputFormat = new WaveFormat(MixRate, 16, 2);
        var floatFormat = WaveFormat.CreateIeeeFloatWaveFormat(MixRate, 2);
        _micResampler = new MediaFoundationResampler(_micBuffer, floatFormat) { ResamplerQuality = 60 };
        _systemResampler = new MediaFoundationResampler(_systemBuffer, floatFormat) { ResamplerQuality = 60 };
        var mixer = new MixingSampleProvider(new ISampleProvider[] { _micResampler.ToSampleProvider(), _systemResampler.ToSampleProvider() }) { ReadFully = true };
        var output = new SampleToWaveProvider16(mixer);
        _writer = new WaveFileWriter(wavPath, outputFormat);
        _cancel = new CancellationTokenSource();
        try
        {
            _loopback.StartRecording();
            _microphone.StartRecording();
            _pump = Task.Run(() => PumpAsync(output, _writer, _cancel.Token));
            await Task.Yield();
        }
        catch
        {
            await StopCapturesAsync();
            _writer.Dispose(); _writer = null;
            throw;
        }
    }

    public async Task<string> StopAsync()
    {
        await StopCapturesAsync();
        await Task.Delay(50);
        _cancel?.Cancel();
        if (_pump is not null) await _pump;
        _writer?.Dispose(); _writer = null;
        return _wavPath ?? throw new InvalidOperationException("Recording was not started.");
    }

    private async Task StopCapturesAsync()
    {
        _stopping = true;
        var stops = new List<Task>();
        if (_microphone is { } mic) { try { mic.StopRecording(); } catch { } stops.Add(Task.Delay(150)); }
        if (_loopback is { } sys) { try { sys.StopRecording(); } catch { } stops.Add(Task.Delay(150)); }
        if (stops.Count > 0) await Task.WhenAll(stops);
    }

    private static BufferedWaveProvider MakeBuffer(WaveFormat format) => new(format)
    {
        BufferDuration = TimeSpan.FromSeconds(30),
        DiscardOnBufferOverflow = false,
        ReadFully = true
    };

    private void Push(BufferedWaveProvider? target, byte[] data, int count)
    {
        if (target is null || count == 0) return;
        try { target.AddSamples(data, 0, count); }
        catch (Exception ex)
        {
            var error = new IOException("Audio buffer full; some audio may be missing from the recovery WAV.", ex);
            if (Interlocked.CompareExchange(ref _captureError, error, null) is null)
            {
                CaptureInterrupted?.Invoke(error.Message);
            }
        }
    }

    private void CaptureStopped(object? sender, StoppedEventArgs e)
    {
        if (_stopping) return;
        var message = e.Exception is null ? "An audio endpoint stopped unexpectedly." : $"Audio endpoint stopped: {e.Exception.Message}";
        Interlocked.CompareExchange(ref _captureError, new IOException(message, e.Exception), null);
        CaptureInterrupted?.Invoke(message);
    }

    private static async Task PumpAsync(IWaveProvider mixer, WaveFileWriter writer, CancellationToken token)
    {
        const int blocksPerSecond = 100;
        var block = new byte[mixer.WaveFormat.AverageBytesPerSecond / blocksPerSecond]; // 10 ms at 48 kHz stereo
        var periodTicks = Stopwatch.Frequency / blocksPerSecond;
        var nextBlockAt = Stopwatch.GetTimestamp();
        while (!token.IsCancellationRequested)
        {
            var count = mixer.Read(block, 0, block.Length);
            if (count > 0) writer.Write(block, 0, count);
            nextBlockAt += periodTicks;
            var remainingTicks = nextBlockAt - Stopwatch.GetTimestamp();
            if (remainingTicks > 0)
            {
                var remainingMilliseconds = remainingTicks * 1000d / Stopwatch.Frequency;
                if (remainingMilliseconds >= 2)
                    await Task.Delay(TimeSpan.FromMilliseconds(remainingMilliseconds - 1)).ConfigureAwait(false);
                else
                    await Task.Yield();
            }
        }
    }

    public static void ConvertToMp3(string wavPath, string mp3Path)
    {
        // Close the WAV reader before deleting the intermediate file. With a
        // using declaration, disposal happens at method exit, after the delete,
        // which causes a Windows sharing violation on the source WAV.
        using (var input = new WaveFileReader(wavPath))
            MediaFoundationEncoder.EncodeToMp3(input, mp3Path, 192000);
        // Keep the WAV until MP3 encoding succeeds; then remove the larger recovery intermediate.
        File.Delete(wavPath);
    }

    public void Dispose()
    {
        try { _cancel?.Cancel(); _pump?.Wait(TimeSpan.FromSeconds(2)); } catch { }
        _writer?.Dispose(); _micResampler?.Dispose(); _systemResampler?.Dispose();
        _microphone?.Dispose(); _loopback?.Dispose(); _cancel?.Dispose();
    }
}

