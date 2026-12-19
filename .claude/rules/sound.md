---
paths:
  - "LetsClip.Services/Capture/AudioMixer*.cs"
  - "LetsClip.Services/Capture/SoundPlan.cs"
  - "LetsClip.Services/Capture/AudioDevices.cs"
  - "LetsClip.Services/Capture/MicrophoneMeter.cs"
  - "LetsClip.Services/Capture/VoiceTrigger.cs"
  - "LetsClip.Services/Capture/CaptureSession.cs"
  - "LetsClip.Services/Games/ProcessTree.cs"
  - "LetsClip.Desktop/Interop/SaveChime.cs"
  - "LetsClip.Desktop/Voice/**"
---

# Sound

- Parts travel to FFmpeg in a fake `5.0` or `7.1` layout, each volume on a channel of its own, so a change applies within 40 ms without a restart. A clip holds the mix first, then Game, Microphone and Voice Chat.
- Process loopback covers a process and its direct children only. `SoundPlan` places recorders so every sounding process below the game or a voice app is heard exactly once, and `AudioMixer.FollowProcesses` looks again every 2 s. A second recorder of one process nearly cancels the first. Steam is no voice app.
- A process Windows meters as playing but heard silent gets a new recorder, then the status says `Game Audio Not Heard` (`AudioSource.CompareWithWindows`), never for voice chat.
- The pipe is 32 bit float; only the mix, voice chat and a microphone above 100% end in a limiter. Audio threads run in Windows' `Audio` class and logs go out on NLog's own thread.
- The microphone opens raw where offered (`WithRawWhereOffered`): Windows' processing cost 21% of a core on the work laptop. Echo cancelling goes with it.
- The chime mutes the loopback while it plays, and an idle output is woken with half a second of silence.
- `VoiceTrigger` listens on the picked microphone only while recording, recorded or not, and nothing leaves the PC. The phrase's spellings and sound-alikes (`~` names) are in `Voice/keywords.txt`: 86% heard clean, one false save in 3 hours of talk, 1.7% of a core. A higher threshold or gain only lost phrases. Files load by bare name from their own folder.
- A game clip with a silent game track says so once per game and run (`Tray.WarnIfBrokenAsync`).
- Noise Cancellation is one measured chain (`CaptureSession.VoiceCleaning`): the gate does the work, `speechnorm` ends it, voice chat skips `speechnorm`. `adeclick`, `anlmdn` and `arnndn` crash FFmpeg 9.0.2. Measure any change first.

## Looks Wrong But Is Not

- With no microphone or output the switch stays on, Automatic records silence and connects when a device appears.
