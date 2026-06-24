using NAudio.CoreAudioApi;
using NAudio.Wave;
using NAudio.Wave.SampleProviders;

namespace SoundRouter.Services;

/// <summary>
/// Routes audio from a source (process or loopback) to an output device
/// </summary>
public class AudioRouter : IDisposable
{
    private IWaveIn? _captureDevice;
    private WasapiOut? _outputDevice;
    private BufferedWaveProvider? _bufferedProvider;
    private VolumeSampleProvider? _volumeProvider;

    private WasapiCapture? _micCapture;
    private BufferedWaveProvider? _micBuffer;
    private MixingSampleProvider? _mixer;

    private bool _isRouting;
    private float _volume = 1.0f;
    private bool _mixMicrophone;
    private MMDevice? _selectedMicrophone;

    public event EventHandler<float>? AudioLevelChanged;
    public event EventHandler<string>? StatusChanged;
    public event EventHandler<Exception>? ErrorOccurred;

    public bool IsRouting => _isRouting;
    public float Volume
    {
        get => _volume;
        set
        {
            _volume = Math.Clamp(value, 0f, 1f);
            if (_volumeProvider != null)
            {
                _volumeProvider.Volume = _volume;
            }
        }
    }

    public bool MixMicrophone
    {
        get => _mixMicrophone;
        set => _mixMicrophone = value;
    }

    public void SetMicrophone(MMDevice? microphone)
    {
        _selectedMicrophone = microphone;
    }

    /// <summary>
    /// Start routing audio from a specific process to the output device
    /// </summary>
    public void StartRouting(int processId, MMDevice outputDevice)
    {
        if (_isRouting)
            throw new InvalidOperationException("Already routing");

        try
        {
            StatusChanged?.Invoke(this, "Initializing audio capture...");

            // Use system-wide loopback (most reliable)
            // Process-specific capture requires Windows 10 2004+ and has compatibility issues
            _captureDevice = new WasapiLoopbackCapture();
            StatusChanged?.Invoke(this, "Capturing all system audio (select only Chrome for isolated capture)");

            InitializeRouting(outputDevice);
            _isRouting = true;
            StatusChanged?.Invoke(this, $"Audio routing active - routing to {outputDevice.FriendlyName}");
        }
        catch (Exception ex)
        {
            Cleanup();
            ErrorOccurred?.Invoke(this, ex);
            throw;
        }
    }

    private void InitializeRouting(MMDevice outputDevice)
    {
        var captureFormat = _captureDevice!.WaveFormat;

        // Create buffer for captured audio
        _bufferedProvider = new BufferedWaveProvider(captureFormat)
        {
            BufferLength = captureFormat.AverageBytesPerSecond * 2,
            DiscardOnBufferOverflow = true
        };

        // Convert to sample provider for volume control
        var sampleProvider = _bufferedProvider.ToSampleProvider();

        // Add volume control
        _volumeProvider = new VolumeSampleProvider(sampleProvider)
        {
            Volume = _volume
        };

        ISampleProvider finalProvider = _volumeProvider;

        // Setup microphone mixing if enabled
        if (_mixMicrophone && _selectedMicrophone != null)
        {
            SetupMicrophoneMixing(captureFormat, ref finalProvider);
        }

        // Setup output
        _outputDevice = new WasapiOut(outputDevice, AudioClientShareMode.Shared, true, 50);

        // Handle different sample rates
        if (_outputDevice.OutputWaveFormat.SampleRate != captureFormat.SampleRate)
        {
            var resampler = new WdlResamplingSampleProvider(finalProvider, _outputDevice.OutputWaveFormat.SampleRate);
            _outputDevice.Init(resampler);
        }
        else
        {
            _outputDevice.Init(finalProvider);
        }

        // Wire up events
        _captureDevice.DataAvailable += OnDataAvailable;
        _captureDevice.RecordingStopped += OnRecordingStopped;

        // Start
        _captureDevice.StartRecording();
        _outputDevice.Play();
    }

    private void SetupMicrophoneMixing(WaveFormat targetFormat, ref ISampleProvider provider)
    {
        try
        {
            _micCapture = new WasapiCapture(_selectedMicrophone);
            _micCapture.StartRecording();

            _micBuffer = new BufferedWaveProvider(_micCapture.WaveFormat)
            {
                BufferLength = _micCapture.WaveFormat.AverageBytesPerSecond * 2,
                DiscardOnBufferOverflow = true
            };

            _micCapture.DataAvailable += (s, e) =>
            {
                _micBuffer.AddSamples(e.Buffer, 0, e.BytesRecorded);
            };

            var micSample = _micBuffer.ToSampleProvider();

            // Match sample rates if needed
            if (_micCapture.WaveFormat.SampleRate != targetFormat.SampleRate)
            {
                micSample = new WdlResamplingSampleProvider(micSample, targetFormat.SampleRate);
            }

            // Match channel count if needed
            if (_micCapture.WaveFormat.Channels != targetFormat.Channels)
            {
                if (targetFormat.Channels == 2 && _micCapture.WaveFormat.Channels == 1)
                {
                    micSample = new MonoToStereoSampleProvider(micSample);
                }
                else if (targetFormat.Channels == 1 && _micCapture.WaveFormat.Channels == 2)
                {
                    micSample = new StereoToMonoSampleProvider(micSample);
                }
            }

            // Create mixer
            _mixer = new MixingSampleProvider(new[] { provider, micSample })
            {
                ReadFully = true
            };

            provider = _mixer;
            StatusChanged?.Invoke(this, "Microphone mixing enabled");
        }
        catch (Exception ex)
        {
            StatusChanged?.Invoke(this, $"Could not enable mic mixing: {ex.Message}");
        }
    }

    private void OnDataAvailable(object? sender, WaveInEventArgs e)
    {
        if (_bufferedProvider != null && e.BytesRecorded > 0)
        {
            _bufferedProvider.AddSamples(e.Buffer, 0, e.BytesRecorded);

            // Calculate audio level for visualization.
            // WasapiLoopbackCapture's WaveFormat is the device mix format, which on
            // Windows is virtually always 32-bit IEEE float; handle that explicitly
            // and fall back to 16-bit PCM for any other format.
            float max = 0;
            var format = _captureDevice?.WaveFormat;
            if (format != null && format.Encoding == WaveFormatEncoding.IeeeFloat && format.BitsPerSample == 32)
            {
                for (int i = 0; i + 4 <= e.BytesRecorded; i += 4)
                {
                    var sample = Math.Abs(BitConverter.ToSingle(e.Buffer, i));
                    if (sample > max) max = sample;
                }
            }
            else
            {
                for (int i = 0; i + 2 <= e.BytesRecorded; i += 2)
                {
                    var sample = Math.Abs(BitConverter.ToInt16(e.Buffer, i) / 32768f);
                    if (sample > max) max = sample;
                }
            }
            AudioLevelChanged?.Invoke(this, Math.Min(max, 1f) * 100);
        }
    }

    private void OnRecordingStopped(object? sender, StoppedEventArgs e)
    {
        if (e.Exception != null)
        {
            ErrorOccurred?.Invoke(this, e.Exception);
        }
    }

    public void StopRouting()
    {
        _isRouting = false;
        Cleanup();
        StatusChanged?.Invoke(this, "Audio routing stopped");
    }

    private void Cleanup()
    {
        _captureDevice?.StopRecording();
        _captureDevice?.Dispose();
        _captureDevice = null;

        _micCapture?.StopRecording();
        _micCapture?.Dispose();
        _micCapture = null;

        _outputDevice?.Stop();
        _outputDevice?.Dispose();
        _outputDevice = null;

        _bufferedProvider = null;
        _volumeProvider = null;
        _micBuffer = null;
        _mixer = null;
    }

    public void Dispose()
    {
        StopRouting();
    }
}
