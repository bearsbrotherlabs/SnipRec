# SnipRec

Launch SnipRec.exe or the desktop shortcut. Drag a rectangle, then move it or resize with the handles. Drag outside it to start over. The toolbar shows the capture size in pixels.

- Choose system sound, microphone and pointer visibility. Mint means on. Both audio sources start off. Audio, pointer, frame rate and delay choices are saved automatically in %LOCALAPPDATA%\SnipRec\settings.txt. Each capture starts with a fresh selection.
- Click the frame rate to switch between 30 and 60 fps. The clock menu offers no delay or 1, 3, 5 or 10 seconds.
- Click Record or press Enter. Esc cancels selection or countdown.
- A thin mint outline marks the area while recording or paused. Clicks pass through it, and the outline sits outside the saved video.
- Drag the mint grip on the outline to move the recording area. Capture pauses while you drag and continues at the new position when you release. If you were already paused, it stays paused. The result saves as one MP4.
- To change the capture size, pause and drag the white corner or edge handles, then click **Resume**. The final MP4 keeps the largest recorded width and height, with black padding around smaller segments.
- Ctrl + Shift + P pauses and resumes. Ctrl + Shift + R stops and saves, or starts a new selection when idle. Shortcuts work while SnipRec is running and available.
- If the toolbar would appear inside the video, it can hide during recording. Use the shortcuts or the tray icon. Right-click the tray icon to open recordings or exit.

MP4 files are saved in Videos\SnipRec. A failed recording may leave recoverable video and WAV files in a .session folder there. A selection spanning monitors may include empty space between them. Each dimension rounds down to an even number, with a minimum of 16 pixels.

## Build and test

This Windows x64 app uses .NET Framework 4.8, NAudio 1.10.0 (see NAudio-License.txt), and the installed ffmpeg.exe on PATH with gdigrab and libx264. Keep NAudio.dll next to the executable.

Run build.ps1 in PowerShell to rebuild. For a developer smoke test, exit SnipRec, run tests\smoke.ps1 then Smoke.exe. The test briefly displays a colored window, records a small region, exercises pause and resume, and tests audio muxing using synthetic samples. Results go into test-output and test.log.

