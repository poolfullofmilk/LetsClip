---
paths:
  - "LetsClip.Services/Capture/AudioMixer*.cs"
  - "LetsClip.Services/Capture/NoiseCleaner.cs"
  - "LetsClip.Services/Capture/SoundPlan.cs"
  - "LetsClip.Services/Capture/AudioDevices.cs"
  - "LetsClip.Services/Capture/MicrophoneMeter.cs"
  - "LetsClip.Services/Capture/VoiceTrigger.cs"
  - "LetsClip.Services/Capture/PhraseListener.cs"
  - "LetsClip.Services/Capture/CaptureSession.cs"
  - "LetsClip.Services/Games/ProcessTree.cs"
  - "LetsClip.Desktop/Interop/SaveChime.cs"
  - "LetsClip.Desktop/Voice/**"
---

# Sound

- Parts travel to FFmpeg in a fake `5.0` or `7.1` layout, each volume on a channel of its own, so a change applies within 40 ms without a restart. The pipe is 32 bit float. A clip holds the mix first, then Game, Microphone and Voice Chat; only the mix, voice chat and a microphone above 100% end in a limiter. Writing the four AAC tracks is nearly all of the sound's cost.
- Process loopback covers a process and its direct children only. `SoundPlan` places recorders so every sounding process below the game or a voice app is heard exactly once, and `AudioMixer.FollowProcesses` looks again every 2 s. A second recorder of one process nearly cancels the first. Steam is no voice app.
- A process Windows meters as playing but heard silent gets a new recorder after 5 looks, voice chat after 20 since it is quiet for long, then the status says `Game Audio Not Heard` (`AudioSource.CompareWithWindows`), never for voice chat. A game clip with a silent game track says so once per game and run (`Tray.WarnIfBrokenAsync`).
- A device or process that cannot be opened, at the start or later, is tried again after 1 s and then every 10 s (`KeepConnecting`). With no microphone or output the switch stays on: Automatic records silence and connects when a device appears.
- Audio threads run in Windows' `Audio` class and logs go out on NLog's own thread.
- The microphone opens raw where offered (`WithRawWhereOffered`): Windows' processing cost 21% of a core on the work laptop. Echo cancelling goes with it.
- Noise Cancellation is RNNoise inside the mixer (`NoiseCleaner`, `Voice/rnnoise.dll`), then `highpass` and `speechnorm` in FFmpeg. It gives sound back 30 ms late, so the mixer reads the microphone that far ahead (`leadFrames`). It runs in LetsClip's own process, so it gets only finite samples within full scale; without the library the microphone records uncleaned. A gate behind it gained nothing and cost word starts.
- Voice chat keeps one FFmpeg chain (`CaptureSession.VoiceCleaning`) whose gate does the work, since RNNoise takes 13 dB off Discord's own chimes. `adeclick`, `anlmdn` and `arnndn` crash FFmpeg 9.0.2. Measure any change first.
- `VoiceTrigger` listens on the picked microphone only while recording, recorded or not, and nothing leaves the PC. `PhraseListener` levels the sound and gives it to two readers of the same model: a spotter with the phrase's spellings and sound-alikes (`~` names, `Voice/keywords.txt`), which knows accents, and a recogniser that writes words, which alone hears "and clipped that" inside a sentence. A hit of one resets both. It must stay forgiving (the owner, after a stricter one): their own phrases 54 of 60, accents 305 of 360, no false save in 89 minutes of read talk, 3 to 4% of a core. "You have to click that one" still saves. Boost, threshold, paths, hotwords and RNNoise in front gained nothing. Files load by bare name from their own folder.
- All Audio is a loopback of everything but LetsClip and its direct children, so the chime and the microphone test are never recorded; a preview is, since WebView2 plays from a grandchild. It loses 2 to 13 ms whenever another app starts its first sound or ends its last. An idle output is woken with half a second of silence before the chime.
- Each `SaveTone` has a `Loudness` that makes its loudest eighth of a second as loud as Chime's, A-weighted, so changing the sound never changes how loud a save is. A new one is levelled the same way. A failed save always plays the falling chime.
