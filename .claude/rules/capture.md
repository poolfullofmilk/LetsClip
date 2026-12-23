---
paths:
  - "LetsClip.Services/Capture/**"
  - "LetsClip.Services/Games/**"
  - "LetsClip.Services/Media/VideoEncoders.cs"
  - "LetsClip.Services/Media/FFmpeg.cs"
  - "LetsClip.Desktop/FFmpeg/**"
---

# Capture

**Session**
- Recording has no switch: `CaptureController` starts it at launch and after an unlock, wake or display return; only Exit ends it. Screens say Recording, never Buffering, Starting or Stopping.
- `CaptureController.StepAsync` runs alone under one semaphore and restarts only when the wanted `CaptureOptions` differ. Settings reach capture 2 s after the last change, since a restart splits the replay in two.
- A failure retries after 2, 5, 15, 30 s, then each minute, and shows after four quiet ones, or at once for what only the person can fix (`CaptureBlockedException`). A stall is 20 s without a segment. The health check runs only during a session; waiting for a game costs one look at the owners of the shown windows every 2 s (0.7 ms). An error stays shown while it is tried again.
- Holds (locked, asleep, display off, exiting) clear the replay. Any other end keeps it for its length plus 15 s (`KeptReplay`) as a clip of its own, so one press can give two; nothing splices across sessions, and one under 10 s never takes a longer one's place. What a save already holds is not kept (`CoveredUntil`), or a game closed after a save gives the same clip twice.

**FFmpeg**
- Video and audio are two processes, since a lagging audio pipe held video to 6 FPS in one. Children are opted out of power throttling and end with LetsClip (`KillOnParentExit`).
- Segments are one second MPEG-TS files through named pipes, read by blocking threads into native memory, never the thread pool or the .NET heap.
- A stop asks before it kills (`CaptureSession.Shutdown`): `q` on the video's input, the audio's input closed, both within one 3 s limit, so the last segment lands and AMF closes, since a killed one can hang the next start. Any other byte on the video's input is an FFmpeg command; `-stats_period 1` is how often it looks. Every other run keeps `-nostdin`.
- The encoder is the first that encodes test frames (`VideoEncoders.WorksAsync`), the recorded monitor's card first, x264 last with 4 threads. One second GOP, no B frames, BT.709, H.264 only. Forced keyframes count from the last one (`prev_forced_t`). AMF runs without preanalysis; a hardware encoder on the processor route gets two starts, on the graphics card's route one. `UpgradeAsync` moves back to a better encoder by itself.
- Windows are sized by `gfxcapture`'s patched Lanczos, monitors scaled and turned by the same one in `scale_d3d11.patch`, both on the GPU. A failed GPU start falls back silently to Lanczos on the CPU.
- Monitors stay on `ddagrab`: Windows Graphics Capture nearly freezes on a game in true exclusive full screen. `ddagrab_pace.patch` asks for a 1 ms timer, without which 120 FPS recorded 80 and 60 FPS moved unevenly.
- Monitor frames are timed by count, since `ddagrab` stamps double up under load. A window's frame goes by its own stamp to the nearest slot of the rate, the next one when that is taken.
- A still window's last picture is sent again ten times a second, 50 ms behind the clock (`gfxcapture_still.patch`), so its segments close, `q` is heard and the stall check covers it. One minimised since the start, or while it starts, sends nothing until it is restored (`CaptureSession.WaitsForWindow`): the start, a save and the stall check do not wait for it, a recorder that ends then is no closed game, and its clip begins with its first picture.

**Games**
- Games Only records the game's window, never the desktop. Games come from the launchers' libraries, `Games` folders, what Windows saw run and added apps; a launcher is never the game, and a game outranks an added app. An Unreal game's own exe lies one folder deeper (`Binaries\Win64\*-Shipping.exe`), and every path is read through `QueryFullProcessImageName`, which a process that guards itself answers too.
- The window is the largest visible, uncloaked, unowned one, never `MainWindowHandle`. A refused window is skipped 30 s; refused twice is a lasting error naming the game. One that stays 1.2 times larger than it is recorded for two looks restarts the recording once (`HasOutgrown`). A different listed game filling a monitor for two looks takes over, as a starting game does from an added app, and a recorded app hidden for two looks gives way to a shown one. None of it during Record or a save.
- With two listed apps open the recorded one stays and the other is said to wait (`GameWatcher.PassedOver`). The libraries are read again once an unknown app has filled a monitor for 15 s, so a game just installed is recorded. Only a press of the save key adds one still unknown (`Tray.SaveFromHotkeyAsync`).
- A switched off game stays listed in `RemovedGames`. The red Remove shows only for an exe added by hand. An exe under the Windows folder is never added.
- A game's folder gives every program Windows saw run in it (`ProgramsIn`), since some games play in another exe than the one that starts, a launcher only when no other is known; another program of the same game takes over like another game. Names come from Steam's and Epic's own lists, an added app's from the Start menu, and an Epic add-on is skipped.
- Refresh rates come from `QueryDisplayConfig`, rounded.

**Looks wrong but is not**
- A CPU route window capture opens a second, unused D3D11 device (`d3d11va=spare`): sharing one crashed AMD's driver. About 2300 handles is normal.
- The reader skips standard error lines not starting with `[`. FFmpeg pipes are closed by hand (`FFmpeg.Release`), since .NET leaks them.
- Whether a game still runs is asked of `Process.TryGetProcessById` alone: `HasExited` is true for every process LetsClip may not open.
- `AdapterDescription` lays out only the fields read, x64 only.
