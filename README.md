<p align="center"><img src="assets/icon.png" width="96" alt="Trackpad Switch icon"></p>

<h1 align="center">Trackpad Switch</h1>

<p align="center"><b>Your Apple Magic Trackpad follows your KVM switch between a Windows PC and a Mac, over Bluetooth.</b></p>

A Magic Trackpad only remembers one computer at a time, so sharing one between a PC and a Mac usually means re-pairing it
by hand or moving a cable. Trackpad Switch does the re-pairing for you every time you switch your KVM. It takes about
2 to 5 seconds, and you don't touch the trackpad.

## What you need

- A **Magic Trackpad** (developed with the USB-C model).
- A **KVM switch** that moves at least one USB device between your computers, such as a keyboard, dock or webcam.
- **Bluetooth** on both computers.
- **On the PC:** Windows 10 or 11, and the free
  [Magic Trackpad driver](https://github.com/vitoplantamura/MagicTrackpad2ForWindows/releases) for scrolling and gestures.
- **On the Mac:** [Homebrew](https://brew.sh).

## Install

**On the PC**

1. Unplug the trackpad's cable. If it's paired with your Mac, remove it there (*System Settings → Bluetooth → ⓘ → Forget
   This Device*), then turn the trackpad off and on.
2. Download and run **[TrackpadSwitch.exe](https://github.com/shaheershoaib/trackpad-switch/releases/latest/download/TrackpadSwitch.exe)**
   ([ARM version](https://github.com/shaheershoaib/trackpad-switch/releases/latest/download/TrackpadSwitch-arm64.exe)).
3. The setup window finds your trackpad, then asks you to switch your KVM away and back so it can recognise it.
4. Copy the command it shows for your Mac, then click **Install and start**.

> Windows SmartScreen may warn about an unrecognised app, because the exe isn't code-signed. Choose *More info → Run anyway*,
> or build it yourself (below).

**On the Mac**

Paste the command into Terminal. The first time you switch to the Mac, macOS asks whether Trackpad Switch can use Bluetooth:
click **Allow**.

That's it. Switch your KVM and the trackpad follows.

## If something goes wrong

- **The trackpad doesn't respond on either computer:** turn it off and on. If it's released and the other computer doesn't
  take it within a few minutes (because that computer is off or asleep, for example), it stops answering until you do.
- **It stays on one computer:** on the PC, right-click the tray icon and choose *Release trackpad* or *Connect trackpad to
  this PC*.
- **Nothing happens on the Mac:** check *System Settings → Privacy & Security → Bluetooth* and the log at
  `~/Library/Application Support/TrackpadSwitch/log.txt`.
- **You need the trackpad right now:** plug in its cable. Trackpad Switch leaves it alone while it's plugged in.

Not tested yet: a MacBook with its lid closed, Lightning trackpads, and sharing between two PCs or two Macs. Reports are welcome.

## Update and uninstall

| | PC | Mac |
|---|---|---|
| Update | Run the latest `TrackpadSwitch.exe` | `bash -c "$(curl -fsSL https://raw.githubusercontent.com/shaheershoaib/trackpad-switch/main/mac/install.sh)"` |
| Uninstall | *Settings → Apps → Installed apps* | `bash -c "$(curl -fsSL https://raw.githubusercontent.com/shaheershoaib/trackpad-switch/main/mac/install.sh)" trackpad-switch uninstall` |

Updates keep your settings.

## How it works

Both computers run a small background app that checks whether a USB device the KVM moves is connected. When it appears, the
app pairs the trackpad by its Bluetooth address. When it disappears, the app unpairs the trackpad, which makes it available
to the other computer. The computers never talk to each other, and no data leaves them.

If the KVM goes to a computer that can't take the trackpad (it's off, asleep or restarting), a released trackpad would stop
answering after about a minute. So the computer that released it checks 25 s later: if it can pair it again, nobody took it,
and it releases it again 3 s later. It keeps that up every 25 s, for up to 10 minutes, until another computer has it. (Windows
app for now.)

The Windows app uses Windows' own Bluetooth functions. The Mac script uses [blueutil](https://github.com/toy/blueutil) from
inside a small app, so macOS has something to give Bluetooth access to. Both only ever pair or unpair the trackpad you chose.

## Build from source

With the [.NET 9 SDK](https://dotnet.microsoft.com/download) on Windows:

```powershell
git clone https://github.com/shaheershoaib/trackpad-switch
cd trackpad-switch
dotnet publish -c Release -r win-x64 -o out   # -> out\TrackpadSwitch.exe
```

`bash mac/test.sh` tests the Mac script's switching logic without touching Bluetooth.

## Credits

- [blueutil](https://github.com/toy/blueutil) for Bluetooth on the Mac
- [Magic Trackpad driver for Windows](https://github.com/vitoplantamura/MagicTrackpad2ForWindows) by Vito Plantamura, based on
  [mac-precision-touchpad](https://github.com/imbushuo/mac-precision-touchpad)
- Goes well with [SpaceSwipe](https://github.com/shaheershoaib/SpaceSwipe), macOS-style three-finger swipes for Windows

Not affiliated with Apple or Microsoft. [MIT license](LICENSE).
