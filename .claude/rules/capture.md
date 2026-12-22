---
paths:
  - "LetsClip.Services/Capture/**"
  - "LetsClip.Services/Games/**"
  - "LetsClip.Services/Media/VideoEncoders.cs"
  - "LetsClip.Services/Media/FFmpeg.cs"
  - "LetsClip.Desktop/FFmpeg/**"
---

# Capture

- Recording has no switch: `CaptureController` starts it at launch and after an unlock, wake or display return; only Exit ends it. Screens say Recording, never Buffering, Starting or Stopping.
- Every ask runs `CaptureController.StepAsync` alone under one semaphore and restarts only when the wanted `CaptureOptions` differ. Settings reach capture 2 s after the last change, since a restart splits the replay in two.
- A failure retries after 2, 5, 15, 30 s, then each minute, and shows after four quiet ones, or at once for what only the person can fix (`CaptureBlockedException`).
- Holds (locked, asleep, display off, exiting) clear the history. Any other end keeps the replay for its length plus 15 s (`KeptReplay`) as its own clip, so one press can give two; nothing splices across sessions. What a save already holds is not kept (`CoveredUntil`), or a game closed after a save gave the same clip twice.
- Video and audio are two FFmpeg processes, since one let a lagging audio pipe hold video to 6 FPS. Children are opted out of power throttling.
- Segments are one second MPEG-TS files through named pipes, read by blocking threads into native memory, never the thread pool or the .NET heap.
- A stop asks before it kills (`CaptureSession.Shutdown`): `q` on the video FFmpeg's input, the audio's input closed, both at once within one 3 s limit, so the last short segment lands and AMF closes cleanly, since a killed one can hang the next start. Any other byte on the video's input is an FFmpeg command, and `-stats_period 1` is how often it looks. Every other run keeps `-nostdin`.
- A still window's last picture is sent again ten times a second, 50 ms behind the clock (`gfxcapture_still.patch`), so its segments close, `q` is heard and the stall check covers it like a monitor. One minimised since the start sends nothing until it is restored (`CaptureSession.WaitsForWindow`): the start, a save and the stall check do not wait for it, and its clip begins with its first picture.
- Monitor frames are timed by count (`setpts`), since `ddagrab` stamps double up under load; window frames keep their stamps.
- The encoder is the first that encodes test frames (`VideoEncoders.WorksAsync`), the recorded monitor's card first, x264 last with 4 threads. One second GOP, no B frames, BT.709, H.264 only. Forced keyframes count from the last one (`prev_forced_t`). AMF runs without preanalysis, gets two starts, and `UpgradeAsync` moves back to a better encoder by itself.
- Windows are sized by `gfxcapture`'s patched Lanczos, monitors scaled and turned by the same one in `scale_d3d11.patch`, both converted there on the GPU. A failed GPU start falls back silently to Lanczos on the CPU.
- Monitors stay on `ddagrab`: Windows Graphics Capture nearly freezes on a game in true exclusive full screen. `ddagrab_pace.patch` asks for a 1 ms timer, without which 120 FPS recorded 80 and 60 FPS moved unevenly.
- Games Only records the game's window, never the desktop. Games come from the launchers' libraries, `Games` folders, what Windows saw run and added apps; a launcher is never the game, and a game outranks an added app. An Unreal game's own exe lies one folder deeper (`Binaries\Win64\*-Shipping.exe`), and one that guards its process still tells its path through `QueryFullProcessImageName`.
- The window is the largest visible, uncloaked, unowned one, never `MainWindowHandle`. One that stays 1.2 times larger than it is recorded for two looks starts the recording again once (`HasOutgrown`), never during Record or a save. A refused window is skipped 30 s; refused twice is a lasting error naming the game. A different listed game filling a monitor for two checks takes over, as a starting game does from an added app, never during Record or a save. A recorded app hidden for two looks gives way to a shown one.
- A switched off game stays listed in `RemovedGames`. The red Remove shows only for an exe added by hand. An exe under the Windows folder is never offered or added.
- With two listed apps open the recorded one stays and the other is said to wait (`GameWatcher.PassedOver`). The libraries are read again once an unknown app has filled a monitor for 15 s, so a game just installed is recorded; still unknown after 2 minutes, it is offered once ever (`OfferedApps`, `MayBeGame`).
- Refresh rates come from `QueryDisplayConfig`, rounded. A stall is 20 s without a segment. Idle wakes nothing.

## Looks Wrong But Is Not

- A CPU route window capture opens a second, unused D3D11 device (`d3d11va=spare`): sharing one crashed AMD's driver. About 2300 handles is normal.
- The reader skips standard error lines not starting with `[`. FFmpeg pipes are closed by hand (`FFmpeg.Release`), since .NET leaks them.
- `ExtendedLimits` and `AdapterDescription` lay out only the fields read, x64 only.
