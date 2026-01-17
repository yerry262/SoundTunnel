using System.Windows;
using System.Windows.Controls;
using System.Windows.Threading;
using NAudio.CoreAudioApi;
using SoundRouter.Services;

namespace SoundRouter;

public partial class MainWindow : Window
{
    private readonly AudioSessionService _sessionService;
    private readonly AudioRouter _router;
    private readonly DispatcherTimer _levelTimer;

    private List<MMDevice> _outputDevices = new();
    private List<MMDevice> _inputDevices = new();
    private List<AudioSessionInfo> _audioSessions = new();
    private MMDevice? _selectedOutputDevice;
    private AudioSessionInfo? _selectedApp;

    public MainWindow()
    {
        InitializeComponent();

        _sessionService = new AudioSessionService();
        _router = new AudioRouter();

        // Wire up router events
        _router.StatusChanged += (s, status) => Dispatcher.Invoke(() => StatusText.Text = status);
        _router.AudioLevelChanged += (s, level) => Dispatcher.Invoke(() => AudioLevelBar.Value = level);
        _router.ErrorOccurred += (s, ex) => Dispatcher.Invoke(() =>
        {
            MessageBox.Show($"Error: {ex.Message}", "Audio Routing Error", MessageBoxButton.OK, MessageBoxImage.Error);
            UpdateButtonState();
        });

        // Timer for level decay
        _levelTimer = new DispatcherTimer
        {
            Interval = TimeSpan.FromMilliseconds(50)
        };
        _levelTimer.Tick += (s, e) =>
        {
            if (AudioLevelBar.Value > 0)
            {
                AudioLevelBar.Value = Math.Max(0, AudioLevelBar.Value - 5);
            }
        };
        _levelTimer.Start();

        // Load initial data
        Loaded += MainWindow_Loaded;
        Closing += MainWindow_Closing;
    }

    private void MainWindow_Loaded(object sender, RoutedEventArgs e)
    {
        LoadOutputDevices();
        LoadInputDevices();
        RefreshAudioSessions();

        // Try to auto-select VB-Cable
        AutoSelectVBCable();
    }

    private void MainWindow_Closing(object? sender, System.ComponentModel.CancelEventArgs e)
    {
        // Stop routing first to stop audio polling
        if (_router.IsRouting)
        {
            _router.StopRouting();
        }

        _router.Dispose();
        _sessionService.Dispose();
        _levelTimer.Stop();
    }

    private void LoadOutputDevices()
    {
        _outputDevices = _sessionService.GetOutputDevices();
        OutputDeviceComboBox.Items.Clear();

        foreach (var device in _outputDevices)
        {
            OutputDeviceComboBox.Items.Add(device.FriendlyName);
        }

        if (_outputDevices.Count > 0)
        {
            OutputDeviceComboBox.SelectedIndex = 0;
        }
    }

    private void LoadInputDevices()
    {
        _inputDevices = _sessionService.GetInputDevices();
        MicrophoneComboBox.Items.Clear();

        foreach (var device in _inputDevices)
        {
            MicrophoneComboBox.Items.Add(device.FriendlyName);
        }

        if (_inputDevices.Count > 0)
        {
            MicrophoneComboBox.SelectedIndex = 0;
        }
    }

    private void AutoSelectVBCable()
    {
        // Try to find and select VB-Cable
        for (int i = 0; i < _outputDevices.Count; i++)
        {
            var name = _outputDevices[i].FriendlyName;
            if (name.Contains("VB-Cable", StringComparison.OrdinalIgnoreCase) ||
                name.Contains("VB-Audio", StringComparison.OrdinalIgnoreCase) ||
                name.Contains("CABLE Input", StringComparison.OrdinalIgnoreCase))
            {
                OutputDeviceComboBox.SelectedIndex = i;
                StatusText.Text = "VB-Cable detected and selected";
                break;
            }
        }

        // Check if VB-Cable was found
        if (_selectedOutputDevice == null ||
            (!_selectedOutputDevice.FriendlyName.Contains("VB-Cable", StringComparison.OrdinalIgnoreCase) &&
             !_selectedOutputDevice.FriendlyName.Contains("CABLE", StringComparison.OrdinalIgnoreCase)))
        {
            StatusText.Text = "VB-Cable not found. Please install VB-Cable or select an output device.";
        }
    }

    private void RefreshAudioSessions()
    {
        _audioSessions = _sessionService.GetActiveAudioSessions();
        AppListBox.ItemsSource = null;
        AppListBox.ItemsSource = _audioSessions;

        if (_audioSessions.Count == 0)
        {
            StatusText.Text = "No applications playing audio. Play some audio and click Refresh.";
        }
        else
        {
            StatusText.Text = $"Found {_audioSessions.Count} application(s) playing audio";
        }

        UpdateButtonState();
    }

    private void RefreshApps_Click(object sender, RoutedEventArgs e)
    {
        // Don't refresh while routing
        if (_router.IsRouting) return;

        RefreshAudioSessions();
    }

    private void OutputDeviceComboBox_SelectionChanged(object sender, SelectionChangedEventArgs e)
    {
        // Ignore changes while routing
        if (_router.IsRouting) return;

        try
        {
            var index = OutputDeviceComboBox.SelectedIndex;
            if (index >= 0 && index < _outputDevices.Count)
            {
                _selectedOutputDevice = _outputDevices[index];
            }
            UpdateButtonState();
        }
        catch { }
    }

    private void AppListBox_SelectionChanged(object sender, SelectionChangedEventArgs e)
    {
        // Ignore changes while routing
        if (_router.IsRouting) return;

        try
        {
            _selectedApp = AppListBox.SelectedItem as AudioSessionInfo;
            UpdateButtonState();
        }
        catch { }
    }

    private void VolumeSlider_ValueChanged(object sender, RoutedPropertyChangedEventArgs<double> e)
    {
        if (!IsLoaded) return;

        var volume = (float)(e.NewValue / 100.0);
        _router.Volume = volume;
        if (VolumeText != null)
        {
            VolumeText.Text = $"{(int)e.NewValue}%";
        }
    }

    private void MixMicCheckBox_Changed(object sender, RoutedEventArgs e)
    {
        var isChecked = MixMicCheckBox.IsChecked ?? false;
        MicrophoneComboBox.Visibility = isChecked ? Visibility.Visible : Visibility.Collapsed;
        _router.MixMicrophone = isChecked;

        if (isChecked && MicrophoneComboBox.SelectedIndex >= 0)
        {
            _router.SetMicrophone(_inputDevices[MicrophoneComboBox.SelectedIndex]);
        }
        else
        {
            _router.SetMicrophone(null);
        }
    }

    
    private void StartStop_Click(object sender, RoutedEventArgs e)
    {
        if (_router.IsRouting)
        {
            StopRouting();
        }
        else
        {
            StartRouting();
        }
    }

    private void StartRouting()
    {
        if (_selectedOutputDevice == null)
        {
            MessageBox.Show("Please select an output device (VB-Cable recommended).",
                "No Output Device", MessageBoxButton.OK, MessageBoxImage.Warning);
            return;
        }

        if (_selectedApp == null)
        {
            MessageBox.Show("Please select an application to capture audio from.",
                "No Application Selected", MessageBoxButton.OK, MessageBoxImage.Warning);
            return;
        }

        try
        {
            // Set up microphone if enabled
            if (MixMicCheckBox.IsChecked == true && MicrophoneComboBox.SelectedIndex >= 0)
            {
                _router.SetMicrophone(_inputDevices[MicrophoneComboBox.SelectedIndex]);
            }

            _router.StartRouting(_selectedApp.ProcessId, _selectedOutputDevice);

            StartStopButton.Content = "Stop Routing";
            StartStopButton.Background = new System.Windows.Media.SolidColorBrush(
                System.Windows.Media.Color.FromRgb(0xED, 0x42, 0x45));

            // Disable controls while routing
            OutputDeviceComboBox.IsEnabled = false;
            AppListBox.IsEnabled = false;
            MixMicCheckBox.IsEnabled = false;
            MicrophoneComboBox.IsEnabled = false;
        }
        catch (Exception ex)
        {
            MessageBox.Show($"Failed to start routing: {ex.Message}\n\nTry refreshing the app list or selecting a different app.",
                "Error", MessageBoxButton.OK, MessageBoxImage.Error);
        }
    }

    private void StopRouting()
    {
        try
        {
            _router.StopRouting();
        }
        catch { }

        StartStopButton.Content = "Start Routing";
        StartStopButton.Background = (System.Windows.Media.Brush)FindResource("AccentBrush");

        // Re-enable controls
        OutputDeviceComboBox.IsEnabled = true;
        AppListBox.IsEnabled = true;
        MixMicCheckBox.IsEnabled = true;
        MicrophoneComboBox.IsEnabled = MixMicCheckBox.IsChecked == true;

        AudioLevelBar.Value = 0;
        StatusText.Text = "Stopped - Select an app and click Start";
    }

    private void UpdateButtonState()
    {
        StartStopButton.IsEnabled = _selectedOutputDevice != null && _selectedApp != null;
    }
}
