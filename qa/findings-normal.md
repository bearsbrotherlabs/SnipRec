# Findings: normal | SnipRec

- Date: 2026-12-15
- Build: December 15, 2026 isolated Windows QA build
- Device / session: Windows x64 desktop, 125% display scaling, isolated SnipRec QA instance with Capture Target fixture
- Feature map: qa/feature-map.md, Last mapped 2026-12-15
- Coverage: 7/7 screens visited; 1/5 mapped dialogs, menus, and notifications exercised. See the gaps below.

No confirmed defects in the normal pass.

## Checked OK

- S01-C03 and S01-C04. The QA shortcuts opened a fresh selection and paused and resumed a recording.
- S02-C01..C06. A valid drag produced a box, a below-minimum drag kept selection empty, Enter left it active, and Cancel, Esc, and overlay right-click closed it. Open recordings closed selection and opened the isolated folder in Explorer.
- S03-C01..C10. An outside drag replaced the box, while a tiny outside drag preserved it. Dragging inside moved the box at a fixed size. A corner drag resized it and the toolbar continued to show even physical dimensions. Record and Enter started countdown. All three toggles switched and remained set when reopening selection, and the isolated settings file held the chosen values. Frame rate cycled 30→60→30. The clock opened the delay menu and reflected each choice.
- S04-C01..C02. Saw 5 seconds count down into live recording, Escape cancel the 10-second countdown, and Off enter live capture directly.
- S05-C01..C05. The timer advanced, Pause entered the paused state, and Stop entered Saving. The mint guide and grip were visible. The live grip moved the guide while preserving its dimensions and the timer resumed advancing after release. Sampled output frames contained no mint guide or grip pixels.
- S06-C01..C06. The paused timer held at four seconds during edits. Resume restarted capture and hid the handles. Stop from pause saved successfully. Clicking across the paused outline incremented the fixture's click counter. A grip drag moved the region while the timer remained paused. Dragging the lower-right handle to the former bottom midpoint resized the region without dimming the fixture.
- S07-C01. Saw “Saving…” after Stop, then the toolbar closed and the MP4 appeared. The 60 fps mixed-size MP4 was H.264 at 380×294 with one AAC track and decoded without errors. Frame samples showed the narrower blue segment centered against black padding at both sides. The clip stopped from pause decoded without errors and was 336×300 H.264 at 30 fps with audio disabled.
- D01-C01..C06. Each of the five menu choices set the matching toolbar label. Reopening the menu showed the selected choice with a mint checkmark. Escape dismissed it with the box and delay preserved.

## UNKNOWN observations

- None.

## Not exercised

- S01-C01..C02 and D02-C01..C04. The Windows notification area was unavailable as a target in the desktop automation tool.
- S01-C03..C04 subcases. Stop or cancel via global shortcut, pause-toggle while holding a grip, and ignored hotkeys during transitions were outside this pass.
- S02-C02 subcase. Explorer opened with the latest clip present. The automation tree did not establish whether Explorer had selected it.
- S03-C03 subcases. One corner was exercised. Other handle positions, attempted sub-minimum handle resize, and dragging to virtual-desktop bounds were not exercised.
- S03-C11..C12. Checked the same controls from the empty selection only.
- S04-C02 and D01-C06 subcases. Escape was verified. The countdown Cancel button and outside-click menu dismissal were not completed.
- S05-C04 subcase. Guide visibility and sampled video exclusion were verified live. Click-through was verified while paused.
- S05-C05 subcases. Window-targeted input constrained both drag endpoints to the small grip hit target. The first short drag produced no visible shift, and a slightly longer reverse drag moved the live region and capture continued. Longer moves and alternate-edge placement were outside this pass.
- D03, D04, D05. No failure dialog occurred. Tray access was unavailable for Exit during capture and Windows did not expose an actionable save notification.
- Permission denial, system-offline, and folder failure cases were not induced. This pass left Windows settings unchanged and used only the isolated fixture and QA data.
- MP4s were decoded with FFmpeg. Playback in a Windows media player and exact audio/video synchronization were not verified in this normal pass.
