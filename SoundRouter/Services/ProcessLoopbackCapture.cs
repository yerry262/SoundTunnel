using System.Runtime.InteropServices;
using NAudio.CoreAudioApi;
using NAudio.CoreAudioApi.Interfaces;
using NAudio.Wave;

namespace SoundRouter.Services;

/// <summary>
/// Captures audio from a specific process using Windows Application Loopback API
/// Available in Windows 10 2004 (build 19041) and later
/// </summary>
public class ProcessLoopbackCapture : IWaveIn
{
    private readonly int _processId;
    private IAudioClient? _audioClient;
    private IAudioCaptureClient? _captureClient;
    private WaveFormat? _waveFormat;
    private Thread? _captureThread;
    private volatile bool _isCapturing;
    private readonly int _bufferMilliseconds = 100;
    private AutoResetEvent? _frameEventWaitHandle;

    public event EventHandler<WaveInEventArgs>? DataAvailable;
    public event EventHandler<StoppedEventArgs>? RecordingStopped;

    public WaveFormat WaveFormat
    {
        get => _waveFormat ?? new WaveFormat(48000, 16, 2);
        set => _waveFormat = value;
    }

    public ProcessLoopbackCapture(int processId)
    {
        _processId = processId;
    }

    public void StartRecording()
    {
        if (_isCapturing)
            throw new InvalidOperationException("Already recording");

        InitializeCapture();
        _isCapturing = true;

        _captureThread = new Thread(CaptureThread)
        {
            IsBackground = true,
            Priority = ThreadPriority.Highest,
            Name = "ProcessLoopbackCapture"
        };
        _captureThread.Start();
    }

    public void StopRecording()
    {
        _isCapturing = false;
        _frameEventWaitHandle?.Set();
        _captureThread?.Join(2000);
        Cleanup();
        RecordingStopped?.Invoke(this, new StoppedEventArgs());
    }

    private void InitializeCapture()
    {
        // Create activation parameters for process-specific loopback
        var activationParams = new AUDIOCLIENT_ACTIVATION_PARAMS
        {
            ActivationType = AUDIOCLIENT_ACTIVATION_TYPE.PROCESS_LOOPBACK,
            ProcessLoopbackParams = new AUDIOCLIENT_PROCESS_LOOPBACK_PARAMS
            {
                TargetProcessId = (uint)_processId,
                ProcessLoopbackMode = PROCESS_LOOPBACK_MODE.INCLUDE_TARGET_PROCESS_TREE
            }
        };

        // Create PROPVARIANT with blob data
        var paramsSize = Marshal.SizeOf<AUDIOCLIENT_ACTIVATION_PARAMS>();
        var paramsPtr = Marshal.AllocHGlobal(paramsSize);
        Marshal.StructureToPtr(activationParams, paramsPtr, false);

        var propVariant = new PROPVARIANT
        {
            vt = (ushort)VarEnum.VT_BLOB,
            blobVal = new BLOB
            {
                cbSize = (uint)paramsSize,
                pBlobData = paramsPtr
            }
        };

        var completionHandler = new ActivateAudioInterfaceCompletionHandler();

        try
        {
            var hr = ActivateAudioInterfaceAsync(
                VIRTUAL_AUDIO_DEVICE_PROCESS_LOOPBACK,
                IID_IAudioClient,
                ref propVariant,
                completionHandler,
                out _);

            Marshal.ThrowExceptionForHR(hr);

            // Wait for activation to complete (with timeout)
            if (!completionHandler.WaitForCompletion(TimeSpan.FromSeconds(5)))
                throw new TimeoutException("Audio interface activation timed out");

            Marshal.ThrowExceptionForHR(completionHandler.ActivateResult);

            _audioClient = completionHandler.AudioClient
                ?? throw new InvalidOperationException("Failed to get audio client");

            // Get the mix format
            _audioClient.GetMixFormat(out var mixFormatPtr);
            _waveFormat = WaveFormat.MarshalFromPtr(mixFormatPtr);
            Marshal.FreeCoTaskMem(mixFormatPtr);

            // Create event handle for capture notifications
            _frameEventWaitHandle = new AutoResetEvent(false);

            // Initialize audio client
            var bufferDuration = (long)(_bufferMilliseconds * 10000); // Convert to 100-nanosecond units
            hr = _audioClient.Initialize(
                AudioClientShareMode.Shared,
                AudioClientStreamFlags.Loopback | AudioClientStreamFlags.EventCallback,
                bufferDuration,
                0,
                _waveFormat,
                Guid.Empty);
            Marshal.ThrowExceptionForHR(hr);

            // Set event handle
            _audioClient.SetEventHandle(_frameEventWaitHandle.SafeWaitHandle.DangerousGetHandle());

            // Get capture client
            var captureClientGuid = typeof(IAudioCaptureClient).GUID;
            _audioClient.GetService(captureClientGuid, out var captureClientObj);
            _captureClient = (IAudioCaptureClient)captureClientObj;
        }
        finally
        {
            Marshal.FreeHGlobal(paramsPtr);
        }
    }

    private void CaptureThread()
    {
        Exception? exception = null;

        try
        {
            _audioClient?.Start();
            var bytesPerFrame = _waveFormat?.BlockAlign ?? 4;

            while (_isCapturing)
            {
                // Wait for data (with timeout to allow checking _isCapturing)
                if (!_frameEventWaitHandle!.WaitOne(500))
                    continue;

                if (!_isCapturing || _captureClient == null)
                    break;

                // Read all available packets
                _captureClient.GetNextPacketSize(out var packetSize);

                while (packetSize > 0 && _isCapturing)
                {
                    _captureClient.GetBuffer(
                        out var dataPtr,
                        out var numFramesAvailable,
                        out var flags,
                        out _,
                        out _);

                    try
                    {
                        if ((flags & (int)AudioClientBufferFlags.Silent) == 0)
                        {
                            var bytesAvailable = (int)(numFramesAvailable * bytesPerFrame);
                            var audioData = new byte[bytesAvailable];
                            Marshal.Copy(dataPtr, audioData, 0, bytesAvailable);
                            DataAvailable?.Invoke(this, new WaveInEventArgs(audioData, bytesAvailable));
                        }
                    }
                    finally
                    {
                        _captureClient.ReleaseBuffer(numFramesAvailable);
                    }

                    _captureClient.GetNextPacketSize(out packetSize);
                }
            }
        }
        catch (Exception ex)
        {
            exception = ex;
        }
        finally
        {
            try { _audioClient?.Stop(); } catch { }
            RecordingStopped?.Invoke(this, new StoppedEventArgs(exception));
        }
    }

    private void Cleanup()
    {
        if (_captureClient != null)
        {
            Marshal.ReleaseComObject(_captureClient);
            _captureClient = null;
        }

        if (_audioClient != null)
        {
            Marshal.ReleaseComObject(_audioClient);
            _audioClient = null;
        }

        _frameEventWaitHandle?.Dispose();
        _frameEventWaitHandle = null;
    }

    public void Dispose()
    {
        if (_isCapturing)
            StopRecording();
        else
            Cleanup();
    }

    #region Native Interop

    private const string VIRTUAL_AUDIO_DEVICE_PROCESS_LOOPBACK = "VAD\\Process_Loopback";
    private static readonly Guid IID_IAudioClient = new("1CB9AD4C-DBFA-4c32-B178-C2F568A703B2");

    [DllImport("Mmdevapi.dll", ExactSpelling = true, PreserveSig = true)]
    private static extern int ActivateAudioInterfaceAsync(
        [MarshalAs(UnmanagedType.LPWStr)] string deviceInterfacePath,
        [MarshalAs(UnmanagedType.LPStruct)] Guid riid,
        ref PROPVARIANT activationParams,
        [MarshalAs(UnmanagedType.Interface)] IActivateAudioInterfaceCompletionHandler completionHandler,
        out IntPtr activationOperation);

    [ComImport]
    [Guid("41D949AB-9862-444A-80F6-C261334DA5EB")]
    [InterfaceType(ComInterfaceType.InterfaceIsIUnknown)]
    private interface IActivateAudioInterfaceCompletionHandler
    {
        void ActivateCompleted([MarshalAs(UnmanagedType.Interface)] IActivateAudioInterfaceAsyncOperation activateOperation);
    }

    [ComImport]
    [Guid("72A22D78-CDE4-431D-B8CC-843A71199B6D")]
    [InterfaceType(ComInterfaceType.InterfaceIsIUnknown)]
    private interface IActivateAudioInterfaceAsyncOperation
    {
        void GetActivateResult(
            out int activateResult,
            [MarshalAs(UnmanagedType.IUnknown)] out object activatedInterface);
    }

    private class ActivateAudioInterfaceCompletionHandler : IActivateAudioInterfaceCompletionHandler
    {
        private readonly ManualResetEventSlim _completionEvent = new(false);

        public int ActivateResult { get; private set; }
        public IAudioClient? AudioClient { get; private set; }

        public void ActivateCompleted(IActivateAudioInterfaceAsyncOperation activateOperation)
        {
            try
            {
                activateOperation.GetActivateResult(out var result, out var intf);
                ActivateResult = result;
                AudioClient = intf as IAudioClient;
            }
            finally
            {
                _completionEvent.Set();
            }
        }

        public bool WaitForCompletion(TimeSpan timeout) => _completionEvent.Wait(timeout);
    }

    private enum AUDIOCLIENT_ACTIVATION_TYPE
    {
        DEFAULT = 0,
        PROCESS_LOOPBACK = 1
    }

    private enum PROCESS_LOOPBACK_MODE
    {
        INCLUDE_TARGET_PROCESS_TREE = 0,
        EXCLUDE_TARGET_PROCESS_TREE = 1
    }

    [StructLayout(LayoutKind.Sequential)]
    private struct AUDIOCLIENT_PROCESS_LOOPBACK_PARAMS
    {
        public uint TargetProcessId;
        public PROCESS_LOOPBACK_MODE ProcessLoopbackMode;
    }

    [StructLayout(LayoutKind.Sequential)]
    private struct AUDIOCLIENT_ACTIVATION_PARAMS
    {
        public AUDIOCLIENT_ACTIVATION_TYPE ActivationType;
        public AUDIOCLIENT_PROCESS_LOOPBACK_PARAMS ProcessLoopbackParams;
    }

    [StructLayout(LayoutKind.Sequential)]
    private struct BLOB
    {
        public uint cbSize;
        public IntPtr pBlobData;
    }

    [StructLayout(LayoutKind.Explicit)]
    private struct PROPVARIANT
    {
        [FieldOffset(0)] public ushort vt;
        [FieldOffset(8)] public BLOB blobVal;
    }

    #endregion
}

/// <summary>
/// IAudioCaptureClient interface for low-level audio capture
/// </summary>
[ComImport]
[Guid("C8ADBD64-E71E-48a0-A4DE-185C395CD317")]
[InterfaceType(ComInterfaceType.InterfaceIsIUnknown)]
internal interface IAudioCaptureClient
{
    int GetBuffer(
        out IntPtr dataPtr,
        out uint numFramesAvailable,
        out int flags,
        out ulong devicePosition,
        out ulong qpcPosition);

    int ReleaseBuffer(uint numFramesRead);

    int GetNextPacketSize(out uint packetSize);
}
