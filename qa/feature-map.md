# Feature Map: SnipRec

- App path: `<project-root>`
- Platform: Windows desktop, x64
- Build / version mapped: December 15, 2026 source and isolated QA build. The QA copy exposes named windows to the automation harness, adds Alt to both global hotkeys, and uses separate preferences, recordings, and single-instance names.
- Last mapped: 2026-12-15 (fresh)
- Launch steps: Run `build.ps1` from the project folder to compile with .NET Framework 4.8. Keep `NAudio.dll` beside the executable and `ffmpeg.exe` on PATH. For visual QA, launch `%TEMP%\SnipRec-QA-31065bc7\SnipRec.exe` with `Start-Process`. The QA shortcuts are Ctrl+Shift+Alt+R and Ctrl+Shift+Alt+P even where on-screen tooltips still show production keys.
- Test account: none

## Summary

- Screens: 7 (confirmed in app: 5, code only: 2, app only: 0)
- Controls: 49 across screens and dialogs
- Dialogs / menus / notifications: 5 (confirmed in app: 1, code only: 4)
- UNKNOWN items: 0
- In code but unreachable: 1 status string in ordinary use
- On screen but not in code: 0

## Navigation overview

- Launch opens the empty selection (S02). Start with `--tray` to stay idle (S01). Launch again while idle to open a selection in the running instance.
- Drag to select a region (S03). The delay menu (D01) opens from its clock control. Record opens the countdown (S04), which then starts recording (S05).
- Pause opens S06. Resume returns to S05. Stop on either state saves (S07) and returns to S01. The tray menu (D02) provides the same recording actions and opens the recordings folder.
- Saving or shortcut/settings feedback can produce a tray balloon (D05). Recording failures open D03. Exit during recording, pause, movement or save can open D04.

## Screens

### S01: Idle tray

- Source: `Bar.cs` (`Main`, constructor, `Shortcut`, `Open`, `Reset`)
- Reach it: Launch with `--tray`, cancel selection/countdown, or finish saving.
- Purpose: Keep SnipRec available for another recording.
- Status: code only for tray interaction. Return to idle was observed when the recording toolbar and overlay disappeared after Stop.

| ID | Control | Type | Action | Expected result |
|---|---|---|---|---|
| S01-C01 | SnipRec tray icon | icon | Left-click | Starts a new selection when idle. Stops when live, paused or moving. Cancels selection or countdown. |
| S01-C02 | SnipRec tray icon | icon | Right-click | Opens D02. The tooltip can identify recording or paused mode. |
| S01-C03 | Ctrl+Shift+R | global hotkey | Press | Behaves like the tray left-click. |
| S01-C04 | Ctrl+Shift+P | global hotkey | Press | Pauses/resumes capture. During a grip drag it toggles whether capture resumes on release. Idle, selection, countdown, pausing and saving ignore it. |

Edge states:

- Empty: No selection or capture windows. Open recordings creates the folder if needed.
- Loading: n/a.
- Error: A busy Ctrl+Shift+R registration can display D05. The tray offers the same action. Ctrl+Shift+P has no registration-failure notification.
- Offline: All actions are local.
- Permission denied: n/a for tray controls. See Permissions for folder access.

### S02: Empty selection

- Source: `Bar.cs` (`Begin`, `Build`, `Cancel`), `Selection.cs`
- Reach it: Launch normally or start a new selection from S01.
- Purpose: Begin choosing a fresh capture rectangle.
- Status: confirmed in app.

| ID | Control | Type | Action | Expected result |
|---|---|---|---|---|
| S02-C01 | Dimmed desktop | drag surface | Drag from one corner to the opposite corner | Opens S03 after a valid rectangle is drawn. Both dimensions round down to even numbers and need at least 16 pixels. |
| S02-C02 | Open recordings | folder button | Click | Cancels selection and opens recordings in Explorer. If the last saved clip still exists, Explorer selects it. |
| S02-C03 | Cancel | × button | Click | Clears the selection overlay and toolbar, returning to S01. |
| S02-C04 | Esc | keyboard shortcut | Press | Same as Cancel. |
| S02-C05 | Dimmed desktop | context gesture | Right-click | Same as Cancel. |
| S02-C06 | Enter | keyboard shortcut | Press | Leaves the empty selection active. |

Edge states:

- Empty: Toolbar reads “SnipRec”, “Drag to select an area”, and “Esc”; folder and Cancel are available.
- Loading: n/a.
- Error: A click, accidental small movement or box below the minimum stays empty.
- Offline: Selection is local.
- Permission denied: n/a for geometry.

### S03: Selected region and setup toolbar

- Source: `Bar.cs` (`Build`, `Toggle`, `Place`, `Countdown`, `SaveSettings`), `Selection.cs`
- Reach it: Draw a valid box on S02.
- Purpose: Review and adjust the area and capture preferences.
- Status: confirmed in app.

| ID | Control | Type | Action | Expected result |
|---|---|---|---|---|
| S03-C01 | Dimmed area outside box | drag surface | Drag | Replaces the box. A too-small replacement leaves the previous box. |
| S03-C02 | Box interior | drag surface | Drag | Moves the box without changing size. The box stays in the virtual desktop bounds. |
| S03-C03 | Eight white corner and edge handles | resize targets | Drag | Adjusts the corresponding edge or corner. Dimensions stay even. An invalid sub-minimum attempt keeps the starting rectangle. |
| S03-C04 | Record / Enter | button or shortcut | Click or press | Hides the selection and starts S04. |
| S03-C05 | Width × height | status | Observe | Displays the selected capture dimensions in physical pixels. |
| S03-C06 | System audio | toggle | Click | Switches desktop audio on/off and persists it. Mint means on. |
| S03-C07 | Microphone | toggle | Click | Switches default microphone capture on/off and persists it. Mint means on. |
| S03-C08 | Show pointer | toggle | Click | Switches embedding the mouse pointer in the clip on/off and persists it. Mint means on. |
| S03-C09 | Frame rate | button | Click | Cycles 30→60→30 fps, updates the label, and persists the choice. |
| S03-C10 | Recording delay | dropdown | Click | Opens D01. Label shows Off or the selected seconds. |
| S03-C11 | Open recordings | folder button | Click | Same as S02-C02. |
| S03-C12 | Cancel / Esc / overlay right-click | button, shortcut or gesture | Actuate | Same as S02-C03. |

Edge states:

- Empty: A fresh selection is S02. Geometry is never persisted.
- Loading: The toolbar temporarily hides while the box is being dragged. It reappears and is placed near the box on release.
- Error: Failed settings writes can generate D05.
- Offline: All controls work locally.
- Permission denied: Settings write failures are reported in D05. Audio-access failures occur when recording starts.

### S04: Countdown

- Source: `Bar.cs` (`Countdown`, `Build`, `Tick`, `UpdateTime`, `Cancel`)
- Reach it: Record or Enter from S03.
- Purpose: Wait for the requested delay without keeping the dark selection active.
- Status: confirmed in app.

| ID | Control | Type | Action | Expected result |
|---|---|---|---|---|
| S04-C01 | Starting… / Starting in Ns | status | Observe | No delay starts on the next timer tick. A chosen delay counts down to recording. |
| S04-C02 | Cancel / Esc | button or shortcut | Click or press | Cancels countdown and returns to S01 without producing a capture. |

Edge states:

- Empty: n/a.
- Loading: Timer counts down, or briefly displays “Starting…”.
- Error: A recorder start failure opens D03 and returns to idle.
- Offline: Timer and capture startup are local.
- Permission denied: See Permissions.

### S05: Live recording

- Source: `Bar.cs` (`Start`, `Tick`, `Place`, `BeginMove`, `FinishMove`), `Selection.cs` (`RecordingOutline`, `RecordingGrip`), `Recorder.cs`
- Reach it: Countdown expires, Resume, or release the grip after moving a live recording.
- Purpose: Record the selected region while showing where capture is happening.
- Status: confirmed in app for the toolbar. Guide and grip mapped from production source and README.

| ID | Control | Type | Action | Expected result |
|---|---|---|---|---|
| S05-C01 | Recording dot and time | status | Observe | Shows an advancing HH:MM:SS recording time. |
| S05-C02 | Pause | button | Click | Finishes the current segment and opens S06. |
| S05-C03 | Stop | button | Click | Ends the current segment and proceeds to S07. |
| S05-C04 | Mint outline | click-through guide | Observe or click through | Marks the region without appearing in the saved video. Desktop interaction passes through. An edge can clip at the monitor boundary. |
| S05-C05 | Mint three-dot grip | drag target | Drag and release | Temporarily stops capture, moves the box without changing dimensions, and resumes on release. The grip uses another edge when needed and is hidden if no edge fits. |

Edge states:

- Empty: n/a.
- Loading: Toolbar hides during a grip drag. Pause takes effect once the current segment closes.
- Error: An unexpected encoder exit attempts stop/save. Recording, pause or move failures open D03.
- Offline: Capture is local.
- Permission denied: See Permissions. If display affinity fails and the toolbar would overlap the clip, it can hide. Use tray actions or global shortcuts.

### S06: Paused recording

- Source: `Bar.cs` (`Pause`, `ShowPaused`, `UpdateBox`, `FinishMove`), `Selection.cs`
- Reach it: Use Pause, Ctrl+Shift+P or the tray menu during S05.
- Purpose: Pause capture, optionally adjust the region, and continue in the same output file.
- Status: confirmed in app for the toolbar. Paused handles and grip behavior mapped from production source and README.

| ID | Control | Type | Action | Expected result |
|---|---|---|---|---|
| S06-C01 | Paused and time | status | Observe | Shows “Paused” and the accumulated capture duration. |
| S06-C02 | Resume / Enter | button or shortcut | Click or press when toolbar has focus | Starts the next segment and hides the resize handles. |
| S06-C03 | Stop | button | Click | Saves recorded segments without adding a new one. |
| S06-C04 | Mint outline | click-through guide | Observe or click through | The outline stays visible. The desktop remains clickable away from handles and grip. |
| S06-C05 | Mint grip | drag target | Drag and release | Repositions the box without resizing it. Capture stays paused. |
| S06-C06 | Eight white corner and edge handles | resize targets | Drag | Resizes directly without dimming the desktop. Edits apply on resume. The output uses the widest recorded width and tallest recorded height, with smaller segments centered against black padding. |

Edge states:

- Empty: n/a.
- Loading: The toolbar can disappear during a drag. An invalid resize keeps the starting rectangle.
- Error: Resume/move failures open D03.
- Offline: Works locally.
- Permission denied: See Permissions when capture resumes.

### S07: Saving

- Source: `Bar.cs` (`Stop`, `Reset`, `Fail`), `Recorder.cs` (`Save`)
- Reach it: Stop a recording in S05/S06 or stop during a grip drag.
- Purpose: Close guides and use all recorded segments to produce one MP4.
- Status: code only for the transient saving toolbar. The app returned to idle and produced an MP4 in the isolated output folder.

| ID | Control | Type | Action | Expected result |
|---|---|---|---|---|
| S07-C01 | Saving… | status | Observe | If its toolbar was visible at stop, it displays a disabled saving state. When complete the toolbar closes and D05 may announce the saved clip. |

Edge states:

- Empty: n/a.
- Loading: Encoder works in the background. Stop/Pause actions in the app do not start new work while saving.
- Error: D03 shows the error and available session path. A failed save may leave MKV, WAV and error logs in a `.session-*` directory.
- Offline: Output is local.
- Permission denied: See Permissions.

## Dialogs, menus, and notifications

### D01: Recording delay menu

- Opened from: S03-C10
- Source: `Bar.cs` (`Options`, `CloseMenu`)
- Status: confirmed in app.

| ID | Control | Type | Action | Expected result |
|---|---|---|---|---|
| D01-C01 | No delay | menu item | Click | Selects zero seconds and closes. |
| D01-C02 | 1 second | menu item | Click | Selects one second and closes. |
| D01-C03 | 3 seconds | menu item | Click | Selects three seconds and closes. |
| D01-C04 | 5 seconds | menu item | Click | Selects five seconds and closes. |
| D01-C05 | 10 seconds | menu item | Click | Selects ten seconds and closes. |
| D01-C06 | Outside click or Esc | dismissal | Click or press | Closes the menu while preserving the current box and delay. The selected choice has a mint checkmark when reopened. |

### D02: Tray menu

- Opened from: S01-C02 (available in all states)
- Source: `Bar.cs` constructor
- Status: code only.

| ID | Control | Type | Action | Expected result |
|---|---|---|---|---|
| D02-C01 | New recording / Stop | menu item | Click | Same as S01-C01. |
| D02-C02 | Pause / Resume | menu item | Click | Same as S01-C04. |
| D02-C03 | Open recordings | menu item | Click | Opens Explorer. If selecting, first cancels the selection. Selects the last saved clip if present, or opens the recordings folder. |
| D02-C04 | Exit SnipRec | menu item | Click | Exits in idle/selection/countdown. Prompts with D04 when a capture still needs to finish. |

### D03: Recording failure

- Opened from: Recording startup, pause, resume, movement or save error
- Source: `Bar.cs` (`Fail`), `Recorder.cs`
- Status: code only.

| ID | Control | Type | Action | Expected result |
|---|---|---|---|---|
| D03-C01 | OK | dialog button | Click | Dismisses a SnipRec warning with the error and available session folder. The app has reset to idle. |

### D04: Exit during capture

- Opened from: D02-C04 while capture, pause, movement, or save is active
- Source: `Bar.cs` constructor
- Status: code only.

| ID | Control | Type | Action | Expected result |
|---|---|---|---|---|
| D04-C01 | OK | dialog button | Click | Dismisses “Stop and save your recording before exiting.” SnipRec remains open. |

### D05: Tray notification

- Opened from: Successful save, settings write failure, or Ctrl+Shift+R registration conflict
- Source: `Bar.cs` (`Notify`, constructor, `SaveSettings`, `Stop`)
- Status: code only. Windows controls whether the balloon is presented.

| ID | Control | Type | Action | Expected result |
|---|---|---|---|---|
| D05-C01 | SnipRec notification | balloon | Click | Opens recordings in Explorer and selects the latest saved clip if present. |

## Permissions

| Permission | Requested where | Expected if granted | Expected if denied |
|---|---|---|---|
| Desktop capture via FFmpeg | Recording start and resume. No app permission prompt. | Records the selection as video. | Encoder failure can trigger D03. OS-restricted content depends on Windows. |
| Default microphone | Start or resume with microphone enabled. Uses Windows WASAPI with no app permission prompt. | Includes the default microphone signal in the MP4. | A device initialization or recording error surfaces through D03. |
| Default playback loopback | Start or resume with system audio enabled. No app permission prompt. | Includes system sound. Both enabled audio sources mix into a single track. | A device initialization or recording error surfaces through D03. |
| Recordings folder | Start/save and Open recordings. Uses the current user's Videos folder. | Stores MP4 and intermediate session files, and opens the folder through Explorer. | Recording paths can trigger D03; Open recordings contains no dedicated access-error handling. |
| Settings folder | On settings read and each setup preference change. | Restores choices across launches and saves changes immediately. | Inaccessible settings load falls back to defaults. Write errors can trigger D05. |

## Settings

| Setting | Options | Default | Expected effect |
|---|---|---|---|
| System audio | On / Off | Off | Captures Windows playback when on. |
| Microphone | On / Off | Off | Captures the default microphone when on. |
| Show pointer | On / Off | On | Embeds the pointer in the video when on. |
| Frame rate | 30 / 60 fps | 30 fps | Controls target capture and output frame rate. |
| Recording delay | No delay / 1 / 3 / 5 / 10 seconds | No delay | Waits before recording. |

Production stores these choices in `%LOCALAPPDATA%\SnipRec\settings.txt` and saves MP4s in `Videos\SnipRec`. The isolated QA build uses `SnipRec-QA` for both folder names. A selection spanning monitors can include gaps in the virtual desktop. Mixed-size output dimensions reflect segments that were actually recorded.

## Unreachable / mismatches

- In code but unreachable in ordinary use: “Pausing…” fallback label in `Bar.cs` `UpdateTime`. Pause sets the state busy without rebuilding the toolbar, and timer updates skip busy state. Visually saw the live toolbar during transition, followed by the paused toolbar.
- On screen but not found in code: none.

## UNKNOWN list

- None.

## Mapping notes

- Confirmed the empty overlay, selected toolbar, delay menu, 10-second countdown, live toolbar, paused toolbar and stop-to-MP4 transition in the isolated build. No crash during mapping.
- The window automation drag reported an unusable window before explicit overlay activation. After activation the independent toolbar showed a valid selection. Its reported 600 × 274 dimensions did not match the 240 × 180 coordinate delta supplied to the tool. The full-overlay screenshot renders the primary monitor at 1536 × 864, but the input tool scales overlay-relative coordinates to the 3072 × 1058 logical virtual desktop. The test environment also uses 125% display scaling. Input coordinates on individual toolbar screenshots matched the visible controls.
- The isolated build's hotkey text still references the production combinations. Its test window titles and taskbar exposure are deliberate instrumentation.
- Notification area actions, guides, permission/failure states and the transient “Saving…” label remain source-mapped. A clips Explorer window is an OS hand-off, outside the app screen count.

## Changelog

- 2026-12-15: Initial feature map.

