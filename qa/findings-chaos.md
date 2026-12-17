# Findings: chaos | SnipRec

- Date: 2026-12-15
- Build: December 15, 2026 isolated QA build
- Device / session: Windows x64 desktop, SnipRec-QA windows and local capture target fixture
- Feature map: qa/feature-map.md, Last mapped 2026-12-15
- Coverage: 7/7 screen states, including indirect idle observation. Skipped: notification area controls and alerts, grip movement and paused resizing, and induced pause/save failures.

### C-001: Missing FFmpeg startup warning gives no dependency name

- Screen: D03 Recording failure (D03-C01)
- Severity: minor
- Found by: chaos
- Map ref: D03-C01 expected "Dismisses a SnipRec warning with the error and available session folder. The app has reset to idle."
- Steps to reproduce:
  1. Launch the isolated QA executable with a process-only PATH that excludes the directory containing `ffmpeg.exe`. Keep the executable and its other dependencies in the staged build folder.
  2. Select a region and click Record or press Enter. If a delay is set, wait for the countdown.
- Expected: A startup warning identifies the missing encoder so the user can restore it. OK returns to idle.
- Actual: The warning reads “The system cannot find the file specified” and lists the generated session folder. It gives no indication that the missing file is `ffmpeg.exe`. OK dismisses the warning, and the next recording shortcut opens a fresh selection.
- Repro rate: 2/2
- Evidence:
  - Screenshot: qa/evidence/C-001.png
- Notes: Both trials used the same stripped-PATH QA process. The QA app was restarted with its normal PATH afterward.

## Checked OK

- S01-C03, S02-C01, S03-C04/C05/C06/C07/C10: The QA shortcut opened a fresh overlay. A tiny drag left it empty. A bottom-right to top-left drag produced a 450 × 374 selection. Enter started the capture flow; the audio toggles and delay label reflected their selected states.
- D01-C02/C06 and S04-C01/C02: Escape and a rapid double-click on the delay control left the box and delay intact. The one-second setting appeared in the toolbar and countdown. Enter immediately followed by Escape returned to idle without creating a recording.
- S01-C03/C04, S05-C01, S06-C01, S07-C01: Three quick pause/resume shortcuts ended in Paused. A further pause/resume shortcut immediately followed by the stop shortcut reached “Saving…” and returned to idle. A new selection opened afterward. FFprobe reported a 450 × 374 H.264 video, 5.932 seconds long.
- D03-C01: Both induced startup errors displayed a warning with a session directory. Dismissal returned to idle.

## UNKNOWN observations

- None.

## Not exercised

- S01-C01/C02, D02, D04, D05: The notification area could not be targeted through the available desktop automation.
- S05-C04/C05 and S06-C04/C05/C06: Live and paused guide interactions were outside this stress pass.
- D03: Only recording startup failure was induced. Pause, movement, and save failures, as well as OS permission-denied cases, were outside this pass.
