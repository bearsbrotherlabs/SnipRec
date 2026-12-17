# SnipRec QA results

- Date — 2026-12-15
- Build — Isolated Windows QA build from the current project source. It exposed named windows to the test tool, used separate preferences and recordings, and added Alt to the global shortcuts to avoid conflicts with the installed copy.
- Coverage — All seven app states. The delay menu and recording-error dialog were exercised. The Windows notification area was unavailable to the test tool.
- Findings — Two confirmed issues, one major and one minor. No crash or unreadable MP4 was observed in the completed runs.

## Bugs

| ID | Severity | Finding | Reproduction |
|---|---|---|---|
| B-001 | Major | System audio lags behind the video | Confirmed with system and microphone audio together and with system audio alone |
| B-002 | Minor | Startup warning omits the name of a missing FFmpeg executable | 2 of 2 attempts with a process-only PATH excluding FFmpeg |

### B-001 — System audio lags behind the video

1. Play a repeating sound cue with a simultaneous visual flash. This test used a Windows fixture with a 997 Hz tone and a white band every two seconds.
2. Select the flash area and turn on System audio. Record at 30 fps for several cues, pause, resume for several more cues, and stop.
3. Compare the first visible flash frame and tone onset for each cue in the MP4. Repeat with Microphone enabled alongside System audio.

The mixed-audio clip showed **212–399 ms** of lag over nine cues. The system-only clip showed **93–186 ms** over nine complete cues. Both files had lag before and after pausing. The same tone took **32–49 ms** to reach the default Windows loopback endpoint after the first cue in an independent measurement. The first cue in that baseline took 148 ms. The source buffers from a separate mixed-audio run confirmed the default Realtek microphone delivered an ambient signal on either side of a pause. [Mixed-audio markers](evidence/mixed-audio-marker-lags.txt) · [System-only markers](evidence/system-audio-marker-lags.txt) · [Playback route baseline](evidence/playback-route-baseline.txt) · [Live microphone levels](evidence/ambient-wasapi-levels.jsonl)

### B-002 — Startup warning omits the missing encoder name

Launch SnipRec with FFmpeg unavailable on its process PATH, then select a region and start recording. The warning says “The system cannot find the file specified” and lists a generated session path. It gives no indication that `ffmpeg.exe` is missing. OK dismisses the warning and the next capture shortcut opens a fresh selection. [Reproduction and screenshot details](findings-chaos.md) · [Warning screenshot](evidence/C-001.png)

## Passed

- Drew, replaced, moved and resized selections. Checked tiny and reversed drags, dimensions, keyboard and mouse cancellation, and fresh selection state.
- Clicked all five delay options and verified active choice, dismissal, countdown completion and cancellation through both Esc and the Cancel button.
- Toggled both audio sources, pointer display and frame rate. Verified the chosen values persisted and both 30 and 60 fps were reflected in saved media.
- Recorded and saved from live and paused states. Moved the guide live and while paused, resized directly with a paused corner handle, clicked through the paused guide, and used the global QA shortcuts for pause, resume and stop. A rapid-input run recovered and produced a readable capture.
- Opened recordings in Explorer and watched the red test fixture flash during playback of a saved MP4 in FFplay. Decoded all 1,768 frames of the mixed-size 60 fps recording and checked the black padding and guide exclusion. [60 fps frame audit](evidence/mixed-size-audit.jsonl) · [30 fps frame audit](evidence/video-only-audit.jsonl)

## Coverage limits

- Direct notification-area clicks, its menu commands, Exit during recording and the saved-clip notification could not be driven through the Windows test tool.
- The test tool paints a separate cursor indicator. The pointer toggle and encoder option were checked, but an independent visual comparison of the native cursor in both capture modes was inconclusive.
- Individual tests did not traverse every resize handle, cross-monitor layouts, or forced permission and save failures. The microphone was verified with live ambient input. Recognizable speech and microphone-to-video timing were outside the controlled test.

[Feature map](feature-map.md) · [Normal pass](findings-normal.md) · [Stress pass](findings-chaos.md)

## December 15 regression results

B-001 fixed for sustained startup and resume lag. Recorder.cs trims each WAV to the first gdigrab timestamp. With playback warmed up, eight 30 fps cues per mode split across pause/resume measured -17 to +81 ms system-only and +10 to +77 ms mixed. An earlier cold run had a 587 ms first cue outlier of unknown origin. Cold playback remains unverified. See [timings](evidence/retest.txt). Run qa/check.ps1 with Python, NumPy and OpenCV to repeat the live test.

B-002 fixed. Removing PATH in the test process produced "SnipRec could not find ffmpeg.exe. Install FFmpeg or add its bin folder to PATH, then restart SnipRec." Verified the exception passed to Bar.Fail, without driving the dialog.
