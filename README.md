# Trackpad Switch

Makes one Apple Magic Trackpad follow a KVM switch between a Windows PC and a Mac over Bluetooth, with no cable.

A Magic Trackpad only remembers one computer at a time, so each side runs a small background app. When the KVM arrives,
it pairs the trackpad. When the KVM leaves, it lets the trackpad go so the other computer can take it. Both apps notice
the KVM by watching for a USB device it moves between the computers (a Plugable DisplayLink dock, USB vendor `17E9`).

## Windows

Needs the [.NET 9 SDK](https://dotnet.microsoft.com/download) to build, and the
[Magic Trackpad driver](https://github.com/vitoplantamura/MagicTrackpad2ForWindows) for gestures.

```powershell
dotnet build -c Release
.\bin\Release\net9.0-windows\TrackpadSwitch.exe
```

It shows a tray icon with the current state and manual controls. Log and settings: `%LOCALAPPDATA%\TrackpadSwitch`.

## Mac

Needs [Homebrew](https://brew.sh); the script installs `blueutil` with it.

```bash
bash mac/install-trackpad-switch.sh              # install or update
bash mac/install-trackpad-switch.sh uninstall    # remove
bash mac/test.sh                                 # test the switching logic with stand-ins (changes nothing)
```

Log: `~/Library/Application Support/TrackpadSwitch/log.txt`.

The trackpad's Bluetooth address and the KVM's USB vendor are set at the top of the install script. On Windows they're in
`config.json`.
