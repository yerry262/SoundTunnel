using System.Diagnostics;
using System.Runtime.InteropServices;
using System.Windows.Media.Imaging;
using NAudio.CoreAudioApi;
using NAudio.CoreAudioApi.Interfaces;

namespace SoundRouter.Services;

/// <summary>
/// Represents an audio session from a running application
/// </summary>
public class AudioSessionInfo
{
    public string Name { get; set; } = string.Empty;
    public string SessionId { get; set; } = string.Empty;
    public int ProcessId { get; set; }
    public BitmapSource? Icon { get; set; }
    public AudioSessionControl? SessionControl { get; set; }
}

/// <summary>
/// Service to enumerate and manage audio sessions
/// </summary>
public class AudioSessionService : IDisposable
{
    private readonly MMDeviceEnumerator _deviceEnumerator;
    private MMDevice? _defaultDevice;

    public AudioSessionService()
    {
        _deviceEnumerator = new MMDeviceEnumerator();
    }

    /// <summary>
    /// Gets all active audio sessions (applications playing audio)
    /// </summary>
    public List<AudioSessionInfo> GetActiveAudioSessions()
    {
        var sessions = new List<AudioSessionInfo>();

        try
        {
            _defaultDevice = _deviceEnumerator.GetDefaultAudioEndpoint(DataFlow.Render, Role.Multimedia);
            var sessionManager = _defaultDevice.AudioSessionManager;

            // Refresh the session list
            var sessionEnumerator = sessionManager.Sessions;

            for (int i = 0; i < sessionEnumerator.Count; i++)
            {
                var session = sessionEnumerator[i];

                try
                {
                    var processId = (int)session.GetProcessID;
                    if (processId == 0) continue; // System sounds

                    var process = Process.GetProcessById(processId);

                    // Skip our own app
                    if (process.ProcessName.Equals("SoundRouter", StringComparison.OrdinalIgnoreCase))
                        continue;

                    var sessionInfo = new AudioSessionInfo
                    {
                        ProcessId = processId,
                        SessionId = session.GetSessionIdentifier,
                        Name = GetSessionDisplayName(session, process),
                        SessionControl = session,
                        Icon = GetProcessIcon(process)
                    };

                    // Only add if not already in list (avoid duplicates)
                    if (!sessions.Any(s => s.ProcessId == processId))
                    {
                        sessions.Add(sessionInfo);
                    }
                }
                catch (ArgumentException)
                {
                    // Process may have exited
                    continue;
                }
            }
        }
        catch (Exception ex)
        {
            Debug.WriteLine($"Error enumerating audio sessions: {ex.Message}");
        }

        return sessions.OrderBy(s => s.Name).ToList();
    }

    private string GetSessionDisplayName(AudioSessionControl session, Process process)
    {
        // Try to get display name from session first
        var displayName = session.DisplayName;

        if (!string.IsNullOrWhiteSpace(displayName) && !displayName.StartsWith("@"))
        {
            return displayName;
        }

        // Fall back to process name
        try
        {
            var mainWindowTitle = process.MainWindowTitle;
            if (!string.IsNullOrWhiteSpace(mainWindowTitle))
            {
                return mainWindowTitle;
            }
        }
        catch { }

        // Last resort: process name
        try
        {
            return process.ProcessName;
        }
        catch
        {
            return "Unknown Application";
        }
    }

    private BitmapSource? GetProcessIcon(Process process)
    {
        try
        {
            var fileName = process.MainModule?.FileName;
            if (string.IsNullOrEmpty(fileName)) return null;

            var icon = System.Drawing.Icon.ExtractAssociatedIcon(fileName);
            if (icon == null) return null;

            using var bitmap = icon.ToBitmap();
            var hBitmap = bitmap.GetHbitmap();

            try
            {
                var source = System.Windows.Interop.Imaging.CreateBitmapSourceFromHBitmap(
                    hBitmap,
                    IntPtr.Zero,
                    System.Windows.Int32Rect.Empty,
                    BitmapSizeOptions.FromEmptyOptions());
                source.Freeze();
                return source;
            }
            finally
            {
                DeleteObject(hBitmap);
            }
        }
        catch
        {
            return null;
        }
    }

    [DllImport("gdi32.dll")]
    private static extern bool DeleteObject(IntPtr hObject);

    /// <summary>
    /// Gets all audio output devices
    /// </summary>
    public List<MMDevice> GetOutputDevices()
    {
        var devices = new List<MMDevice>();

        foreach (var device in _deviceEnumerator.EnumerateAudioEndPoints(DataFlow.Render, DeviceState.Active))
        {
            devices.Add(device);
        }

        return devices;
    }

    /// <summary>
    /// Gets all audio input devices (microphones)
    /// </summary>
    public List<MMDevice> GetInputDevices()
    {
        var devices = new List<MMDevice>();

        foreach (var device in _deviceEnumerator.EnumerateAudioEndPoints(DataFlow.Capture, DeviceState.Active))
        {
            devices.Add(device);
        }

        return devices;
    }

    /// <summary>
    /// Finds a device by name (partial match)
    /// </summary>
    public MMDevice? FindDeviceByName(string name, DataFlow dataFlow)
    {
        foreach (var device in _deviceEnumerator.EnumerateAudioEndPoints(dataFlow, DeviceState.Active))
        {
            if (device.FriendlyName.Contains(name, StringComparison.OrdinalIgnoreCase))
            {
                return device;
            }
        }
        return null;
    }

    public void Dispose()
    {
        _defaultDevice?.Dispose();
        _deviceEnumerator?.Dispose();
    }
}
