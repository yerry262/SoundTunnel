# CLAUDE.md - Sound Tunnel

This file provides guidance to Claude Code (claude.ai/claude-code) when working with this codebase.

## Project Overview

Sound Tunnel is a Windows WPF application that routes audio from specific applications (like Chrome) to a virtual microphone (VB-Cable) so that Discord and other voice chat apps can use it as microphone input. This allows users to share soundboard audio with friends.

## Tech Stack

- **Framework**: .NET 8.0 WPF (Windows Presentation Foundation)
- **Audio Library**: NAudio 2.2.1
- **Target Platform**: Windows 10/11

## Project Structure

```
SoundAppWin11/
├── SoundRouter.sln           # Solution file
├── README.md                 # User documentation
├── LICENSE                   # MIT License
├── CLAUDE.md                 # This file
├── .gitignore
└── SoundRouter/
    ├── SoundRouter.csproj    # Project file with dependencies
    ├── app.manifest          # Windows app manifest
    ├── icon.ico              # Application icon
    ├── App.xaml              # Application entry point
    ├── App.xaml.cs
    ├── MainWindow.xaml       # Main UI (dark theme)
    ├── MainWindow.xaml.cs    # UI logic and event handlers
    └── Services/
        ├── AudioSessionService.cs    # Enumerates apps playing audio
        ├── AudioRouter.cs            # Routes audio between devices
        └── ProcessLoopbackCapture.cs # Per-process audio capture (Win10 2004+)
```

## Key Components

### AudioSessionService
- Uses Windows Core Audio API (MMDevice, AudioSessionManager)
- Enumerates all applications currently playing audio
- Extracts process icons for display in UI
- Filters out the Sound Tunnel app itself from the list

### AudioRouter
- Uses NAudio's WasapiLoopbackCapture for system audio capture
- Routes captured audio to selected output device (VB-Cable)
- Supports volume control
- Optional microphone mixing (for voice + soundboard)

### ProcessLoopbackCapture
- Implements per-application audio capture using Windows Application Loopback API
- Requires Windows 10 version 2004 (build 19041) or later
- Falls back to system-wide loopback on older versions

## Build Commands

```bash
# Restore and build
dotnet restore
dotnet build

# Run the application
dotnet run --project SoundRouter

# Build release version
dotnet publish -c Release
```

## Common Development Tasks

### Adding a new audio feature
1. Modify `AudioRouter.cs` for audio processing changes
2. Update `MainWindow.xaml.cs` to wire up UI controls
3. Update `MainWindow.xaml` for any UI changes

### Modifying the dark theme
- All styles are defined in `MainWindow.xaml` under `<Window.Resources>`
- Color constants are in `App.xaml` as `SolidColorBrush` resources

### Testing audio routing
1. Install VB-Cable from https://vb-audio.com/Cable/
2. Run the app and select "CABLE Input" as output device
3. Play audio in any application (Chrome, Spotify, etc.)
4. Click Refresh to see the app in the list
5. Select the app and click Start Routing

## Dependencies

- **NAudio**: Core audio functionality (WASAPI, audio capture, playback)
- **VB-Cable**: External virtual audio cable (user must install separately)

## Notes

- The app uses WASAPI loopback to capture audio, which copies (not redirects) audio
- Users still hear their audio normally while it's being routed to VB-Cable
- Discord should be configured to use "CABLE Output" as its microphone input
