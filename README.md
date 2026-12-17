<p align="center">
  <img src="assets/icon.png" width="96" alt="SnipRec icon">
</p>
<h1 align="center">SnipRec</h1>
<p align="center"><strong>Lightweight Windows screenshot &amp; screen recorder with instant annotations.</strong></p>
<p align="center">
  <a href="https://github.com/bearsbrotherlabs/SnipRec/releases/latest"><img alt="Release v0.97" src="https://img.shields.io/badge/Release-v0.97-68E6C3?style=flat-square"></a>
  <img alt="Platform Windows 10/11 x64" src="https://img.shields.io/badge/Platform-Windows%2010%2F11%20x64-3578D4?style=flat-square">
  <a href="LICENSE"><img alt="License Apache 2.0" src="https://img.shields.io/badge/License-Apache%202.0-58657A?style=flat-square"></a>
</p>

![Snap mode with a selected dashboard, a circled change, a boxed metric and an arrow pointing to a traffic peak](assets/snap-showcase.png)

## Why SnipRec?

- **Instant Snap mode.** The screen freezes when you start a Snap. Drag to crop, mark it up, then paste. Every crop and edit updates the clipboard. Include the pointer, save a PNG, or set a one-shot delay of 1, 3, 5 or 10 seconds to catch a menu.
- **Region recording at 30 or 60 fps.** Drag the mint grip to move the frame mid-recording. Pause to resize with the handles, then resume. SnipRec combines the segments into one MP4 and pads smaller segments to fit.
- **Annotations in Snap and live video.** Draw freehand, drag an arrow from tail to tip, or outline a box or circle. Hold `Shift` to constrain shapes. Choose red, blue, black or a custom color, then erase individual strokes, undo or clear all.
- **System audio and microphone.** Record desktop sound through WASAPI loopback. Use the mic picker’s live level meters to check your input before recording.
- **Lightweight, single-file, with one-click updates.** A single native Windows executable built on .NET Framework 4.8 with NAudio embedded inside. Customize the global capture shortcut in Settings and choose **Check for updates** to update from GitHub Releases. No background telemetry.

For video, SnipRec first tries zero-copy GPU capture with `ddagrab` + `h264_nvenc`. It falls back to `ddagrab` + `libx264`, then `gdigrab` + `libx264`.

## Toolbar & controls

Set audio, pointer visibility, frame rate and delay before recording. Mint indicates an active control. Turn on **Draw** to annotate while recording.

![Record toolbar with mic level, 60 fps and a three-second delay, followed by the live toolbar with Pause, Stop and Draw](assets/record-toolbar.png)

Pick a drawing tool in **Shapes**. Open **Settings** to change the capture shortcut, startup behavior or save folder.

<p align="center">
  <img src="assets/menus-preview.png" width="640" alt="Shapes menu with Arrow selected and Settings showing the default capture shortcut, save folders and version 0.95">
</p>

## Download & requirements

**Windows 10 or 11 x64** · .NET Framework 4.8

1. Download `SnipRec.exe` from the [latest release](https://github.com/bearsbrotherlabs/SnipRec/releases/latest). No extra DLLs or installer required.
2. Launch `SnipRec.exe`, drag to select a region and choose **Snap** or **Record**. Press `Enter` to save the PNG or start recording.
3. **Snap works out of the box.** Video recording uses FFmpeg: if `ffmpeg.exe` isn't already installed, SnipRec offers a one-click `winget` install the first time you hit **Record**.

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

Run PowerShell from the repository root on Windows x64 with .NET Framework 4.8 and `NAudio.dll` present. Exit SnipRec before rebuilding or testing.

```powershell
.\build.ps1
```

**Smoke test** requires FFmpeg and records a small screen region. Run it on a clean test desktop. The script compiles the test, then the executable exercises recording, pause/resume and audio muxing. Check `test-output` and `test.log` for results.

```powershell
.\tests\smoke.ps1
.\Smoke.exe
```

**State-machine tests** cover capture fallback, movement, audio, annotations and window lifecycle. Compile the test entry point alongside the app sources and run it in an interactive Windows session.

```powershell
$fw = "$env:windir\Microsoft.NET\Framework64\v4.0.30319"
$refs = "PresentationFramework.dll,WindowsBase.dll,PresentationCore.dll,System.Xaml.dll,System.Windows.Forms.dll,System.Drawing.dll,NAudio.dll,System.Web.Extensions.dll"
& "$fw\csc.exe" /nologo /out:StateMachineTest.exe /main:StateMachineTest `
    /lib:"$fw\WPF" /r:$refs tests\StateMachineTest.cs Bar.cs Selection.cs Recorder.cs Annotation.cs
if ($LASTEXITCODE) { throw "Compilation failed" }
.\StateMachineTest.exe
```

## License

SnipRec is licensed under the [Apache License 2.0](LICENSE). See [NOTICE](NOTICE) for attribution.

NAudio 1.10.0 is distributed under the [Microsoft Public License (Ms-PL)](NAudio-License.txt).
