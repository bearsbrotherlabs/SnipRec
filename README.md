<p align="center">
  <img src="assets/icon.png" width="96" alt="SnapJaw icon">
</p>
<h1 align="center">SnapJaw</h1>
<p align="center"><strong>Lightweight Windows screenshot &amp; screen recorder with instant annotations.</strong></p>
<p align="center">
  <a href="https://github.com/bearsbrotherlabs/SnapJaw/releases/latest"><img alt="Release v0.99" src="https://img.shields.io/badge/Release-v0.99-38BDF8?style=flat-square"></a>
  <img alt="Platform Windows 10/11 x64" src="https://img.shields.io/badge/Platform-Windows%2010%2F11%20x64-1E293B?style=flat-square">
  <a href="LICENSE"><img alt="License Apache 2.0" src="https://img.shields.io/badge/License-Apache%202.0-58657A?style=flat-square"></a>
</p>

![Snap mode with a selected dashboard, a circled change, a boxed metric, an arrow pointing to a traffic peak, and the Ice Bloom Snap toolbar](assets/snap-showcase.png)

## Why SnapJaw?

- **Instant Snap mode.** The screen freezes when you start a Snap. Drag at 60 fps to crop, mark it up, then click outside the box (or press `Ctrl + C`) to copy and dismiss. Every crop and edit updates the clipboard automatically. Include the pointer, save a PNG, or set a one-shot delay (1, 3, 5, 10s, or a custom timer up to 300s) to catch menus.
- **Region recording at 30 or 60 fps.** Switch to **Rec**, drag a region, and click **Start** (or press `Enter`). Drag the glowing grip to move the frame mid-recording, or pause to resize with the handles and resume. SnapJaw combines segments into one MP4 and pads smaller segments to fit.
- **Annotations in Snap and live video.** Draw freehand, drag an arrow from tail to tip, or outline a box or circle via the color-synced **Shapes** menu. Hold `Shift` to constrain shapes. Pick red, blue, black, or any color in the built-in dark color picker (`+`), then erase individual strokes, undo, or clear all.
- **System audio and microphone.** Record desktop sound through WASAPI loopback. Use the mic picker’s live level meters to check your input before recording.
- **Lightweight, single-file, with automatic update notifications.** A single native Windows executable built on .NET Framework 4.8 with NAudio embedded inside. Customize the global capture shortcut in **Settings**, view the built-in **Help** tab anytime, and update in one click from GitHub Releases when the Settings gear shows a new version dot. No telemetry.

For video, SnapJaw first tries zero-copy GPU capture with `ddagrab` + `h264_nvenc`. It falls back to `ddagrab` + `libx264`, then `gdigrab` + `libx264`.

## Toolbar & controls

Set audio, pointer visibility, frame rate, and countdown delay (presets or custom) before recording. An ice-white glow indicates an active control, and once a region is drawn in **Rec** mode, the **Rec** tab morphs into **Start**. Turn on **Draw** to annotate live while recording.

![Record toolbar with morphing Snap and Start pill, mic level, 60 fps, and a three-second delay, followed by the live toolbar with Pause, Stop, and Draw](assets/record-toolbar.png)

Pick a drawing tool in **Shapes** (icons automatically tint to your active ink color). Open **Settings** to change the capture shortcut, startup behavior, save folder, or switch to the **Help** tab for a quick controls reference.

<p align="center">
  <img src="assets/menus-preview.png" width="640" alt="Shapes menu with color-synced icons and Arrow selected, alongside Settings and Help tabs showing the default capture shortcut, save folders, and version 0.99">
</p>

## Download & requirements

**Windows 10 or 11 x64** · .NET Framework 4.8

1. Download `SnapJaw.exe` from the [latest release](https://github.com/bearsbrotherlabs/SnapJaw/releases/latest). No extra DLLs or installer required.
2. Launch `SnapJaw.exe`, drag to select a region, and choose **Snap** or **Rec**. Press `Enter` to save the PNG or click **Start** to begin recording.
3. **Snap works out of the box.** Video recording uses FFmpeg: if `ffmpeg.exe` isn't already installed, SnapJaw offers a one-click `winget` install the first time you start a recording.

> **Upgrading from SnipRec (`v0.98` or earlier)?** Because the app was renamed from SnipRec to SnapJaw, download `SnapJaw.exe` once manually from the latest release. Future updates will work automatically in-app.

## Keyboard shortcuts

| Default shortcut | Action |
| --- | --- |
| `Ctrl + Shift + Space` | Start a capture or stop and save a recording. Customize in Settings. |
| `Ctrl + Shift + P` | Pause or resume recording |
| `Ctrl + Shift + D` | Toggle live drawing |
| `Enter` | Save a Snap or start recording |
| `Ctrl + S` | Save a Snap as PNG |
| `Ctrl + C` | Copy the Snap and dismiss the selection |
| `Ctrl + Z` | Undo the last Snap stroke |
| `Shift` + drag | Snap arrows to 45° increments or draw a square or perfect circle |
| `Esc` | Cancel the selection or countdown |

## Build & test from source

Run PowerShell from the repository root on Windows x64 with .NET Framework 4.8 and `NAudio.dll` present. Exit SnapJaw before rebuilding or testing.

```powershell
.\build.ps1
```

**Smoke test** requires FFmpeg and records a small screen region. Run it on a clean test desktop. The script compiles the test, then the executable exercises recording, pause/resume and audio muxing. Check `test-output\smoke.log` and `test-output` for results.

```powershell
.\tests\smoke.ps1
.\Smoke.exe
```

**State-machine tests** cover capture fallback, movement, audio, annotations, window lifecycle and embedded `NAudio.dll` loading. The runner builds into `%TEMP%` and runs on an isolated hidden desktop so it won't interrupt your screen (pass `-Visible` to run on the active desktop):

```powershell
.\tests\run.ps1
```

## License

SnapJaw is licensed under the [Apache License 2.0](LICENSE). See [NOTICE](NOTICE) for attribution.

NAudio 1.10.0 is distributed under the [Microsoft Public License (Ms-PL)](NAudio-License.txt).
