# MicMute

[![GitHub Release](https://img.shields.io/github/v/release/itsnateai/MicMute)](https://github.com/itsnateai/MicMute/releases)
[![License: MIT](https://img.shields.io/badge/License-MIT-blue.svg)](LICENSE)
[![.NET 10](https://img.shields.io/badge/.NET-10.0-purple)](https://dotnet.microsoft.com/)
[![Windows](https://img.shields.io/badge/platform-Windows%2010%2F11-0078D6)](https://github.com/itsnateai/MicMute)
[![GitHub Downloads](https://img.shields.io/github/downloads/itsnateai/MicMute/total)](https://github.com/itsnateai/MicMute/releases)

Global hotkey microphone mute/unmute with push to talk for Windows.

**Try it in your browser:** [itsnateai.github.io](https://itsnateai.github.io/#micmute)

A lightweight system tray utility that lets you mute and unmute your microphone from anywhere using a hotkey or tray icon click. Works at the Windows audio level — affects all apps at once (Zoom, Discord, Teams, etc.).

## Features

- **Global hotkey**: `Win + Shift + Ctrl + A` (configurable) toggles mic mute system-wide
- **Push-to-Talk mode**: Hold key to unmute, release to re-mute. Fullscreen-safe and accepts bare modifier keys (Right-Ctrl alone, etc.) the way Discord does — no keyboard hook, nothing for game anti-cheat to flag. You can also bind a **mouse side button** (back/forward) or the **middle button** as your PTT key. (Mouse buttons are Push-to-Talk only — Windows can't register them as a toggle/deafen hotkey — and a few games that read the mouse directly may not surface the side buttons.)
- **Sticky PTT**: Left-click the tray in Push-to-Talk mode to hold the mic open without holding the hotkey. A persistent "mic listening" bubble stays on screen so you can't forget. Click again to resume normal PTT.
- **Deafen mode**: Mute both mic and speakers simultaneously (separate hotkey)
- **Tray icon**: Green = active, Red = muted. Left-click to toggle.
- **On-screen display**: Floating dark bubble above the taskbar shows mute state, optionally for as long as you are muted
- **Mute Lock**: Reverts external mute changes within about a second. Catches drive-by changes from meeting apps or OS sound settings.
- **Idle auto-mute during calls**: Optionally mute your mic after a few idle minutes while a call app (Discord, Teams, Zoom, …) is using it. Warns 15 seconds first so you can move the mouse to stay live. Toggle mode only, off by default.
- **Always-on status indicator**: A small mic icon or coloured dot that stays on top of other apps (games included) showing mute state. Click-through, never takes focus from your app, and its position is saved per app so it dodges each game's HUD. Drag it via the tray menu or `Win+Ctrl+Shift+I`.
- **Mic source selection**: Follow the Windows default (including the separate default for calls), pick one microphone, or mute **all microphones** at once
- **Sound feedback**: Audible tone on mute/unmute with adjustable volume (custom .wav support)
- **Custom icons**: Replace default tray icons with your own .ico files
- **Run at startup**: One-click toggle via Settings
- **Startup state control**: Start muted, unmuted, or remember last session
- **Explorer restart recovery**: Tray icon survives Explorer crashes
- **Auto-detect**: Follows the Windows default when it changes, stays muted across the switch, and reconnects when a mic comes back

## Screenshots

| Active (Unmuted) | Muted | Tray Menu | Settings |
|:---:|:---:|:---:|:---:|
| ![Active](screenshots/micicon1.png) | ![Muted](screenshots/micicon2.png) | ![Menu](screenshots/micmutemenu.png) | ![Settings](screenshots/micmutesettings.png) |

## Requirements

- Windows 10/11

## Installation

### Option 1: Download

Grab **[MicMute.exe](https://github.com/itsnateai/MicMute/releases/latest)** from the latest release — single file, self-contained, no .NET runtime needed.

**MicMute-small.exe** on the same page is the same app at under 1 MB, for PCs that already have the [.NET 10 Desktop Runtime](https://dotnet.microsoft.com/download/dotnet/10.0) (x64). The in-app **Update** button replaces it with the full version. If you're not sure, take `MicMute.exe`.

### Option 2: WinGet (recommended)

```powershell
winget install itsnateai.MicMute
winget upgrade itsnateai.MicMute   # later, to update
```

WinGet installs stay current automatically. The in-app **Update** button detects WinGet installs and points you back at `winget upgrade` instead of trying to overwrite the managed binary.

### Option 3: Build from source

```bash
git clone https://github.com/itsnateai/MicMute.git
cd MicMute

# Framework-dependent (~280KB, requires .NET 10 runtime)
dotnet publish -c Release -r win-x64

# Self-contained single-file (~147MB, no runtime needed) — matches the release exe
dotnet publish -c Release --self-contained true -r win-x64 -p:PublishSingleFile=true
```

Output: `bin/Release/net10.0-windows/win-x64/publish/MicMute.exe`

### Self-update integrity

Releases publish a `SHA256SUMS` file alongside the exe. The in-app **Update** button downloads it, verifies the hash, and fails closed if anything is missing or doesn't match. Unverified updates never land on disk.

## Usage

### Modes

**Toggle** (default): Press the hotkey to mute, press again to unmute. Left-click the tray for the same effect.

**Push-to-Talk**: Hold the hotkey to unmute. Release to re-mute. Switch in Settings, from the tray menu, or by middle-clicking the icon. Push-to-Talk always starts muted at launch. On a new install the talk key is Right Ctrl; if you updated, it is still the hotkey you had. It can be a keyboard key or a mouse button (side back/forward, or middle) — to set a mouse button, open Settings, set Mode to Push-to-Talk, click the Push to Talk box, and press the button.

**Sticky PTT**: In Push-to-Talk mode, left-click the tray icon to unmute and pause the hotkey. A persistent indicator stays on screen until you left-click again to re-mute. Useful for holding the mic open during a long conversation without holding a key.

**Deafen**: Assign a separate hotkey in Settings. Mutes both mic and speakers. Press again to put both back as they were. In Push-to-Talk, the mic goes back to off until you hold the key.

### Tray Menu

Right-click the tray icon for the full menu:
- Toggle mute
- Current hotkey combo (click to change — combo shorthand: `#` Win, `^` Ctrl, `!` Alt, `+` Shift)
- Switch between Toggle and Push-to-Talk modes
- Select mic source
- Open Settings, Help, Sound Settings
- Reinitialise mic (if device changed)

## Customization

Settings are stored in `MicMute.ini` (auto-created next to the exe). Exit MicMute before you edit it: the file is only read at startup, and saving settings overwrites it.

```ini
[General]
Hotkey=#^+a
PttHotkey=RCtrl
SoundFeedback=0
SoundVolume=50
Mode=toggle
OSD_Enabled=0
OSD_WhileMuted=0
OSD_Duration=800
MuteLock=0
MiddleClickToggle=1
StartMuted=no
DeafenHotkey=
```

| Key | Default | Description |
|-----|---------|-------------|
| `Hotkey` | `#^+a` | Hotkey in Toggle mode (`#`=Win, `^`=Ctrl, `!`=Alt, `+`=Shift) |
| `PttHotkey` | `RCtrl` | Hotkey in Push-to-Talk mode; can also be a single key or a mouse button. Updating from 2.5.0 or older keeps the hotkey you had |
| `SoundFeedback` | `0` | Play tone on mute/unmute |
| `SoundVolume` | `50` | Feedback volume in percent (5-100). Compressed .wav files, and files over 20 MB, play at their own volume |
| `Mode` | `toggle` | `toggle` or `push-to-talk` |
| `OSD_Enabled` | `0` | Show on-screen mute indicator |
| `OSD_WhileMuted` | `0` | Keep the indicator up while the mic is muted |
| `OSD_Duration` | `800` | OSD display time in ms |
| `MuteLock` | `0` | Revert external mute changes within about a second |
| `AutoMute_Enabled` | `0` | Auto-mute after idle minutes while a call app uses the mic (toggle mode only) |
| `AutoMute_Minutes` | `2` | Idle minutes before auto-mute (1-120) |
| `AutoMute_Apps` | *(see INI)* | Comma-separated call-app names that arm auto-mute |
| `AutoMute_Sound` | `1` | Play the warning and mute sounds for auto-mute |
| `Indicator_Enabled` | `0` | Show the always-on status indicator |
| `Indicator_ShowWhenLive` | `0` | Keep the indicator visible while the mic is live (not only when muted) |
| `Indicator_Style` | `icon` | `icon` (mic icon) or `dot` (plain coloured dot) |
| `Indicator_Size` | `18` | Indicator size in logical pixels: 6-64 for the dot, 24-64 for the icon (a lower number shows the icon at 24) |
| `Indicator_EditHotkey` | `#^+i` | Hotkey to move/save the indicator (`Win+Ctrl+Shift+I`) |
| `MiddleClickToggle` | `1` | Middle-click tray to switch modes |
| `StartMuted` | `no` | `no`, `yes`, `unmuted`, or `last` |
| `DeafenHotkey` | *(empty)* | Hotkey for deafen mode |
| `DeviceId` | *(empty)* | Specific mic device (empty = system default, `*` = all microphones) |
| `IconMuted` / `IconActive` | *(empty)* | Custom .ico file paths |
| `MuteSound` / `UnmuteSound` | *(empty)* | Custom .wav file paths |

## How It Works

MicMute uses the Windows Core Audio COM APIs (`IAudioEndpointVolume`) to control microphone mute state directly — no dependencies on any specific app. Global hotkeys are registered via `RegisterHotKey` and the tray icon is built using WinForms `NotifyIcon`.

A once-a-second check follows external mute changes and default-mic switches, and enforces Mute Lock when enabled. While a full-screen app is in front, the hotkey is also read directly, because some games turn off registered hotkeys.

## Project Structure

| Path | Description |
|------|-------------|
| `MicMute.csproj` | .NET 10 project file |
| `Program.cs` | Entry point — single-instance enforcement |
| `TrayApp.cs` | Main app — tray icon, hotkeys, mute logic, menus |
| `AudioManager.cs` | Core Audio COM interop — mute, enumerate, speaker control |
| `Tones.cs` | Feedback sounds and their volume |
| `Config.cs` | INI config reader/writer with hotkey parsing |
| `OsdForm.cs` | On-screen display overlay (click-through, auto-dismiss) |
| `SettingsDialog.cs` | Settings GUI — includes inline hotkey capture |
| `HelpWindow.cs` | Help text window |
| `NativeMethods.cs` | Win32 P/Invoke declarations |
| `ShortcutHelper.cs` | Windows .lnk shortcut creation for startup |
| `mic_on.ico` / `mic_off.ico` | Tray icons (embedded as resources) |

## Supporting This Project

This app is free and open source. If it saves you time, consider supporting continued development:

<p>
  <a href="https://buymeacoffee.com/itsnateai"><img src="https://img.shields.io/badge/Buy%20Me%20a%20Coffee-FFDD00?style=for-the-badge&logo=buy-me-a-coffee&logoColor=black" alt="Buy Me a Coffee"></a>
</p>

- **[Buy Me a Coffee](https://buymeacoffee.com/itsnateai)** — one-time support

You can also build from source for free — see the build instructions above.

---

## License

[MIT](LICENSE)
