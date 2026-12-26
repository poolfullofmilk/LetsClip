# Measuring LetsClip

Harnesses, the recorder's test pass and the numbers to compare with. How a sandbox runs: `Docs/Verify.md`.

## Harnesses

Throwaway file-based apps (`#:project` on `LetsClip.Services`) driving `CaptureController`, `ClipLibrary` or `ClipExporter` without a window. Copy FFmpeg beside the build (`%Temp%\dotnet\runfile\<name>-<hash>\bin\debug\FFmpeg`), call `SetProcessDpiAwarenessContext` first, set `LETSCLIP_ROOT` before `AppInfo` is touched, add `#:property PublishAot=false` and `#:property JsonSerializerIsReflectionEnabledByDefault=true`, configure NLog yourself.

- **Capture cost**: step `CaptureController.UpdateSettings`, wait for `Recorder.Options` to match, sample each FFmpeg's `TotalProcessorTime` and `\GPU Engine(pid_<pid>_*)\Utilization Percentage` over 10 s, read `ffprobe -show_entries packet=pts_time`. A stray `ffmpeg.exe` holding AMF sends the next start to x264. The rate must hold with the window shown and hidden.
- **Timing**: a window draws a millisecond barcode and, at uneven gaps, a flash with a 1 kHz beep. The clip ends 2 s after the press, within 20 ms, audio about 30 ms behind video (plus or minus 5) through silence, a trimmed copy within 15 ms of its points.
- **Sound tracks**: a WinForms window as the only game (440 Hz) and players copied as `DiscordCanary.exe` (660 Hz) and `outsider.exe` (880 Hz) at -26 dBFS. Each band in 8 s windows (`bandpass=f=F:width_type=h:width=20,astats`): near -29 dB on its own track, the outsider below -55 dB. The real Discord is followed too, so delete those clips.
- **`SoundPlan`, `ProcessTree`, `FollowProcesses`**: the real `AudioMixer` with a stream that keeps its floats, over stand-ins that start each other and play one tone each at -74 dB, unheard, so it may run beside the owner's game. Every tone reads -74.0 dB on its own track and nothing on the other: a silent child whose child starts playing 5 s later, five levels all playing, a voice app that started the game and one started by it (swap `GameWatcher.s_voiceNames` by reflection), a deep player replaced, an outsider, and a recorder field nulled, which heals within 12 s.
- **Holes in the sound**: the mixer's raw output through `silencedetect=noise=-110dB:d=0.002`.
- **Noise Cancellation**: Windows' voices at -26 and -36 dB over a pink room at -47, -41 and -35 dB, a fan with hum, key presses. Pauses below -100 dB, the 300 ms after a word below -65 dB, a word loses at most 1 dB from 500 Hz up. A made up microphone goes in by reflection (`_connection` held, `OnData` with clock stamps): its sound equals one run of `NoiseCleaner` to the last bit and sits at 0 ms, also through broken numbers, full scale noise and two seconds without data.
- **"Clip That"**: `PhraseListener` over the owner's own phrases cut out of their clips' microphone tracks, which count most, and over synthetic speech (three voices, pitches and speeds, accents as SSML phonemes, noise 15 and 8 dB below), counting hits, sound-alikes and talk; its numbers parsed with the invariant culture. The whole way in the app is a throwaway patch that adds a WAV to the microphone's samples.
- **`Mp4Index`**: equal to ffprobe's listing to the last digit over `TestClips`, cuts at odd times, a cut of a cut, B frames, no edit list, picture or sound starting late, 29.97 FPS with 44.1 kHz, HEVC, the index at the end, a still window, a fragmented file (left to ffprobe), 30 minutes.
- **Cuts and copies**: `SaveSelectionAsync`, `CutAsync`, `ExportAsync` over clips whose picture starts 0, 0.23 and 0.9 s after their sound, as a young session's does: every length matches and the sound starts at 0.
- **A still window**: moving then still, still before the start, minimised before or after it, restored, closed. Every recorder ends by itself on `q` (only one that never drew is killed), pictures stand at most 0.15 s apart, every clip has its full length, decodes clean and begins with a picture, also in a cut, a crop and a cut out part.
- **The library**: copies in a scratch root, the folder and the bin read after a sweep, Clear, a delete, two cuts in a row, both undos, a save without sound, a removal with the cloud copy behind, and a folder move with a save and a sync during it (raise `ReplayRecorder._saves` by reflection), a clip held open, the old folder gone halfway or before the move, a card already listed with a clip's link, a linked folder, and cut off by hand (`MovingFrom`), each continued at the next start.
- **Failures**: a `shim.cs` built as `ffmpeg.exe` beside `ffmpeg.real.exe` reads `faults.txt` (`pattern|video,audio,test|hang,crash,die|ms|count`, a hang by `NtSuspendProcess`), so no AMF process is killed to fake a fault.
- **Numbers and paths**: round trips under nl-BE, de-DE, tr-TR, ar-SA, fa-IR and fr-CH (`Formatter.ParseDuration` reads `٫`), paths with accents, apostrophes, Japanese, `#`, `&` and `%`.

## Test Pass

The stand-in game is a file-based WinForms app, the sandbox's only app, with moving dots on the first monitor and a quiet tone; its command line picks a plain window, an odd first window (cloaked, zero sized, tool, transparent, disabled, minimised, excluded from capture), a splash, a window remade every few seconds, 0.6 s windows before a steady one, or a storm (minimise and 40 resizes every 9 s). It keeps `ShowInTaskbar`, or WinForms gives it an owner and owned windows are skipped. A result well off is a finding.

| Scenario | Expected |
|---|---|
| The game starts | Recording within 2 s, the pace at which `GameWatcher` looks; a save 2.8 to 4.4 s after the press |
| The game closes, then Save | Waiting for a Game or App within 2 s; the press saves the kept replay |
| Closed and reopened within 2 s | Recording again 2.1 s later |
| A window made anew every 15 s, then Save | Capture follows each window; two clips, the kept replay and the new one |
| A splash, then the game | The game window recorded 2.1 s after the splash closed |
| Only a cloaked window | Never recorded, Waiting for a Game or App |
| Windows that blink, then a steady one | Refused ones passed over quietly, the steady one recorded |
| Minimised, then restored | Recording all along, no new start |
| The video or audio FFmpeg killed, then Save | Recording again within 4 s, the kept replay and the new session's clip |
| The video FFmpeg killed during a save | The save still ends with its clip |
| Save pressed 12 times in 2 s | One clip, eleven presses logged as ignored |
| Record pressed during a save, and right as a saved card lands | Both clips; Record starts at once |
| A lock with a kept replay | No Save button, nothing saved, the kept replay gone |
| 16 CPU burners for 70 s | No audio dropped, frames even, a save in about 5 s |
| The page's browser crashed | Page rebuilt, recording untouched |
| `LETSCLIP_MEMORY_MB=150`, Record 3 minutes | Oldest segments spill past 157 MB, Stop saves about 700 MB in about 1.8 s, the clip decodes clean |
| A clip with 90 KB of noise in its middle | Opened twice, never on and on; then the notice, and Try Again plays the part before it |
| A thousand clips | First cards in about 10 s, pictures only for the cards drawn, back from the editor in under 150 ms |
| The second monitor switched off mid recording | Recording on the other monitor 2 s later, the replay kept |
| The storm for an hour, 400 times | Recording throughout, FFmpeg handles and memory flat |
| A 25 minute soak: a save every 2.5 minutes, an editor visit every third, a Record every fifth | At most one full collection, heap 60 to 110 MB, private 183 to 266 MB with the window open, about 1900 handles; the video FFmpeg flat at 80 MB and 1160 handles |

## Baselines

7800X3D, RX 9070 XT on AMF, 2560 x 1440 at 240 Hz; shares of one core per process.

| What | Baseline |
|---|---|
| Recording 1080p60 | Video FFmpeg 3% and 75 MB on a monitor, 4% and 81 MB for a window, all on the graphics card; on the CPU route 62% and 113 MB, a window 16%. The app up to 1%. Every frame, longest gap 16.7 ms. i5-1335U on its GPU route: 19.4% in all |
| The sound's FFmpeg | 2.4% for one track, 6% with game and microphone, 6 to 9% for all four; the cleaning under 1% of it |
| By setting | 480p30 2%, 720p60 5%, 1080p30 2%, 1080p120 9%, 1440p60 5%, 1440p144 9%, 1080p240 10%, 1440p240 21% |
| Window capture | Follows the window's redraw rate: 235 of 240 FPS at 23%; 144 FPS on a 240 Hz monitor records 120, 120 on a 165 Hz one 115 |
| Idle | Waiting for a game 0.2 to 0.4%; Noise Cancellation about 1%; hidden in the tray 0.10% plus 0.10% for its suspended page |
| Saves and copies | A replay lands 3.3 to 3.9 s after the press, two of them its own end; a 3 minute Record in 1.6 s; a Discord fit on AMF's first try in 4 to 8 s; the cloud's light copy of 12 s at 1080p60 in 2.4 s; a lossless cut of a 38 MB clip in 0.25 s with no bar |
| A changed recording setting | Nothing recorded for 2.3 s (3.1 s at most), each FFmpeg ending by itself |
| Memory | Tray start waiting 41 MB private; the page's release after 10 minutes compacts about 240 MB to 94 MB, a day's use about 175 MB |
| Pictures | A thumbnail in 0.05 s (light) to 0.45 s (a minute at 28 Mbps), 0.9 s at 760 Mbps; 20 minutes at 320 x 180 give their filmstrip in 0.1 s and their waveform in 0.5 s; no black end on a filmstrip, uneven frames included (`setpts=(N/20+0.02*sin(N*1.7))/TB`, `-fps_mode passthrough`, `-g 60`); a cut shown again 0.4 s after Save Cut |
| Start and pages | Warm start 0.43 s (2.1 s for a new version's first), a clip playing in 0.12 to 0.25 s, Clips with 346 clips in 44 to 60 ms, a 30 minute clip in the editor in 0.14 to 0.24 s |
| Playback | A 1080p60 clip in the editor 25% for WebView2 and 0.3% for LetsClip, on a hovered card 27%. A dragged frame shows after 4 ms in the editor, 40 to 50 ms on a card at 28 Mbps, 130 ms on the website |
