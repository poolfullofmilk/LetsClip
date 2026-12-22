# LetsClip, Verify

How a change is checked. Each test runs once per round, on the final code, and only where the change reaches; publishing reruns nothing that passed.

## Every Round

- `powershell -File ~/.claude/scripts/Check.ps1` from the root runs the build, `dotnet format`, CSharpier, RazorStyle and line endings. It misses `w/-text`: a `sed` line ending fix leaves a lone CR at the end of a file without a final newline, so `git ls-files --eol | grep w/-text` must list only binaries.
- `powershell -File ..\LetsShared\Sync.ps1 -App . -Check` prints `Shared Copy Matches`.
- The Debug self tests run on first use of each helper and fail fast.
- When visible text changed, the Title Case scan: a throwaway Node script over every string literal in the C# and Razor files and every line of plain Razor text, skipping logs, exceptions, paths and FFmpeg arguments, reports a label whose content words mix capitals and lower case, whose joining words are capitalised mid label, or whose last word is lower case. A sentence (only its first word capitalised) passes; sentences naming Windows or the Recycle Bin are expected hits.

| The change touches | Run |
|---|---|
| A screen | The sandbox over CDP on those screens only: the sweep sizes, every touched control used for real |
| Capture, saves, the replay, the games list | The rows of the test pass that cover it |
| Media (FFmpeg arguments, encoders, exports, sound) | A measured test on FFmpeg's own sources, through a harness |
| Discord or the cloud | Their stand-ins, never a real channel or the owner's account |
| The website, or a style or script it shares with the app | The Website below, in headless Edge against the stand-in cloud |
| The updater or installer | The probe (`..\LetsShared\CLAUDE.md`, Verify), then the real install update test (`Docs/Release.md`) |
| `ClipLibrary`, the sweep, Clear or a folder move | The library harness below |
| The FFmpeg build | Its checks (`LetsClip.Desktop/FFmpeg/README.md`) |

## The Sandbox

- A Debug build with `LETSCLIP_ROOT` on a scratch folder, started with `WEBVIEW2_ADDITIONAL_BROWSER_ARGUMENTS=--remote-debugging-port=<port> --disable-features=CalculateNativeWinOcclusion` on a port of its own. Its log is `<root>\LocalAppData\LetsClip Debug\Logs`.
- It runs beside the owner's copy, which keeps F10, so the sandbox shows the hotkey's warning chip. For the hotkey itself, or to measure capture, close his through `LetsClip.Exit` first and start it again after. No test adds, changes or presses a global key; CDP page keys stay inside the page.
- Seed it with `TestClips` copied into `<root>\Videos\LetsClip Debug` (never point Clips Folder at the repo; rename a copy to today or yesterday for those headers), a 30 MB noisy clip and a 110 MB 1440p one (`testsrc2`, `noise`) so a fit for Discord has work, and settings written through a JSON writer over the app's own file, since an unparsable seed silently becomes defaults: `SaveSound`, `SaveByVoice` and the microphone off (a first start turns all three on), `PlayerMuted` on, since a hovered card plays its sound, F10, any running game in `RemovedGames`.
- Its `Window` sits on the owner's portrait second monitor (1440 x 2560, work area 2560, -510, 1440 x 2500), a third of its height, centred, 8 px in from the visible frame (`DwmGetWindowAttribute` 9): `"Window": { "Left": 2560, "Top": 336, "Right": 4000, "Bottom": 1153, "IsMaximized": false }`, or on the first while that one is off. It never takes focus; recording the first monitor is allowed.
- End it through its exit signal so a replay, Record or save ends cleanly: `LetsClip Debug.<key>.Exit`, the key being the first 32 hex digits of the SHA-256 of the upper cased full root path. In PowerShell: `$h = [Security.Cryptography.SHA256]::Create().ComputeHash([Text.Encoding]::UTF8.GetBytes('C:\SCRATCH\ROOT')); ([BitConverter]::ToString($h) -replace '-', '').Substring(0, 32)`, then `[Threading.EventWaitHandle]::OpenExisting(<name>).Set()`. The Show signal is `.Show`.
- Never `Stop-Process` a LetsClip: force killing can leave AMF stuck. Everything else a test started (FFmpeg, Node, stand-ins) ends before the turn does, through PowerShell's `Stop-Process -Id`; Git Bash's `taskkill` silently does nothing. Never kill an AMF FFmpeg mid run (use `-frames:v`, or `q` on its input), wait 10 s after any kill, and keep tests off the GPU encoder while the owner plays: a second AMF session once hung.
- Stand-in apps never share a real app's name (`PatternToolStandIn.exe`): recording matches by process name, and a stand-in named Discord recorded his real Discord. Tests read copies of clips: a hung AMF test process once held his clip open for two hours and his Save Cut failed. A clip copy with a real cloud link is never uploaded or removed. Every test FFmpeg has a time limit, a capture change is checked on a fresh recording, and the report says when a test touched his clipboard or Recycle Bin.
- Lock, sleep and display changes go to the sandbox's `.NET-BroadcastEventWindow` (`WM_WTSSESSION_CHANGE` 7 and 8, `WM_POWERBROADCAST` 4 and 7, `WM_DISPLAYCHANGE`); a real display mode change only with the owner's go ahead. With the displays asleep the display hold stops recording, so capture is checked with someone at the PC.
- `GameWatcher.PassedOver` is checked by a harness with no monitors set, so nothing takes over, and whatever app is in front listed under its process name: no focus is taken. A stand-in game meant to outlive a script runs as its own background task, since a script's children die with it. The tray menu is native and checked by hand. To see monitor mode without recording, rename the build's `FFmpeg\ffmpeg.exe` so it stops on Recording Error.
- On the work laptop a sandbox from the session's process tree ignores `WEBVIEW2_*`: start it through a `.cmd` or, with no console window, a `.vbs` that `explorer.exe` opens, running a self contained Release publish from the scratchpad (a Debug exe loses `DOTNET_ROOT` there). `SetWindowPos` to `HWND_BOTTOM` with `SWP_NOACTIVATE` as it appears keeps it behind his windows; hidden to the tray its page suspends and screenshots hang, so bring it back with its Show signal.

## CDP

- `http://127.0.0.1:<port>/json` lists the page. `Emulation.setDeviceMetricsOverride` lasts only while its WebSocket is open, so size, act and shoot in one session. Emulation re-evaluates media queries only when an override starts or ends, resamples its screenshots and keeps the real scrollbar, so check scales and scrollbar edges through a cleared override at the window's own scale. On a zoomed monitor `FitToScreen` zooms the page: set the size, read `innerWidth`, scale again.
- A `MudSelect` opens only on real `Input.dispatchMouseEvent` presses; its items, buttons, `MudMenu` activators and items and `MudCheckBox` inputs take a script `click()`. A text field takes a set `value` plus `input` and `change` events. Enter on a focused button needs `text: "\r"`. A drag's `mouseMoved` needs `button: "left"` and `buttons: 1`, or WebView2 gives no pointer capture. A dialog's scrim takes every click.
- `Runtime.evaluate` keeps top level `const` names, so wrap each script in an arrow function called at once; a wait's condition must return a boolean.
- `Page.captureScreenshot` with a `clip` reads page pixels, off on a scaled monitor: shoot the whole page. A shot also moves the pointer off a card, which ends its preview. The file picker behind Browse takes a path through `WM_SETTEXT` on its control 1148 and a click on 1, the folder picker behind Change on its Edit 1152. While either is open the page gets no events, so a save then comes from a `WM_HOTKEY` (`0x312`, 1) posted to the sandbox's own message window, and a shutdown from `WM_QUERYENDSESSION` sent to its windows: one must answer 0 while a save, a cut, a crop, Record or a folder move runs.
- A sandbox closed to the tray never answers `Page.captureScreenshot`: run drivers under `timeout` and bring it back with its Show signal. Synthetic scrolling never takes a precision trackpad's path; the owner checks trackpads by hand.
- A Debug build with `-p:Version=0.9 -p:BaseOutputPath=<scratch>\` shows the Update dialog without touching `bin`.
- Sweep at `1920 x 1009`, `1600 x 845` and `1264 x 680` (widest common, narrowest above the 1440 px layout step, smallest the window allows), and screenshot each touched state at the first and last, zooming 4 to 6 times on alignment, shadows, radii and spacing. Measure, never eyeball (rects of `.mud-paper`, `.header-row`, `.setting-row`, paddings, radii, switches against their row's edge): no sideways scroll, nothing past its panel, no wrapping label, no overlap, dots only on long names and paths. Known false alarms: shapes inside one SVG icon, the joined Games and Apps buttons (1 px) and the sandbox path's dots.
- Use every touched control for real: selects by mouse, typed times with Enter and with blur, drags, the filter, delete and Undo, Save and Copy, Save Cut and its Undo, Save, Upload and Send, Restore Original, hotkey picking, the games search. The console stays free of errors.

## Harnesses And Stand-Ins

- Harnesses are throwaway file-based apps (`#:project` on `LetsClip.Services`) driving `CaptureController`, `ClipLibrary` or `ClipExporter` without a window. Copy FFmpeg beside the build (`%Temp%\dotnet\runfile\<name>-<hash>\bin\debug\FFmpeg`), call `SetProcessDpiAwarenessContext` first, set `LETSCLIP_ROOT` before `AppInfo` is touched, and add `#:property PublishAot=false` and `#:property JsonSerializerIsReflectionEnabledByDefault=true` (else `UserSettings.Save` throws). Configure NLog yourself and read its file with `FileShare.ReadWrite`. Remove Recycle Bin copies a harness leaves by their `$I` paths.
- Measuring capture: step `CaptureController.UpdateSettings`, wait for `Recorder.Options` to match, sample each FFmpeg's `TotalProcessorTime` and `\GPU Engine(pid_<pid>_*)\Utilization Percentage` over 10 s, save through `SaveAsync`, read `ffprobe -show_entries packet=pts_time`. A stray `ffmpeg.exe` holding AMF sends the next start to x264, so check first. The frame rate must hold with the window shown and hidden.
- Timing: a pattern window draws a millisecond barcode and, at uneven gaps, a flash with a 1 kHz beep. Every frame decodes, the clip ends within 20 ms of the press, audio about 30 ms behind video (plus or minus 5) through silence, a trimmed export within 15 ms of its points.
- Sound tracks: a WinForms `pattern.exe` as the only game (440 Hz) and tone players copied as `DiscordCanary.exe` (660 Hz) and `outsider.exe` (880 Hz), looping a 2 s WAV at -26 dBFS. Read each band in 8 s windows with `ffmpeg -ss A -to B -af bandpass=f=F:width_type=h:width=20,astats`: game and voice near -29 dB on their tracks, the outsider below -55 dB. The real Discord's tree is followed too, so delete those clips.
- Any change to `SoundPlan`, `ProcessTree` or `AudioMixer.FollowProcesses`: a harness runs the real `AudioMixer` on `GameProcess` with a stream that keeps its floats, over stand-ins that start each other and play one tone each at -74 dB, which nobody hears, so it may run beside the owner's copy and game. Every tone must read -74.0 dB on its own track (a second recorder moves it) and nothing on the other: a game with a silent `msedgewebview2.exe` child whose child starts playing 5 s later, five levels all playing, a voice app that started the game and one started by it (swap `GameWatcher.s_voiceNames` by reflection, never a real app's name), a deep player replaced, an outsider, and a recorder field nulled, which must heal within 12 s.
- A sandbox started from the Claude app gets no loopback packets and once got no microphone either, so sound is proven by a harness: the real `AudioMixer` writes its raw output to a file and `silencedetect=noise=-110dB:d=0.002` lists every hole.
- Noise Cancellation: Windows' David and Zira at -26 and -36 dB over a pink room at -47, -41 and -35 dB, a fan with hum, and key presses. Pauses read below -100 dB, the 300 ms after a word below -65 dB, and a word loses at most 1 dB from 500 Hz up except in the loudest room. The real `AudioMixer` takes a made up microphone by reflection (the source's `_connection` held, so no device opens, then `OnData` with clock stamps): its sound equals one run of `NoiseCleaner` over the file to the last bit and sits at 0 ms, also through broken numbers, full scale noise and two seconds without data.
- Discord: a local Node stand-in answering a webhook GET with a name and POSTs with 200, 413 past a set limit, or a scripted 400, 404, 429 with `Retry-After`, 500 or a dropped connection, driven through `ExportRunner.Discord` from a harness, since `DiscordPost.WebhookOf` allows only Discord's hosts.
- Save by Saying "Clip That": the model runs over synthetic speech (Windows' David, Mark and Zira at three pitches and speeds, accents written as SSML phonemes, clean, with noise 15 and 8 dB below and very softly; a harness parses its numbers with the invariant culture, since `0.1` reads as 1 here), counting hits, sound-alikes (`click that`, `clip it`) and talk; the whole way in the app is a throwaway patch that adds a WAV to the microphone's samples. Headphones never reach their own microphone.
- Discord's sign in: the same `LETSCLIP_CLOUD` stand-in answers `/oauth2/authorize` with the redirect and `/oauth2/token` with `{"webhook":{"url":…,"guild_id":…,"channel_id":…},"access_token":…}`, and `/v10/users/@me/guilds` with the servers' ids and names. The real application is checked up to its Authorize button, and a made up code must answer `invalid_grant`, not `invalid_client`.
- Cloud: `LETSCLIP_CLOUD=http://127.0.0.1:<port>` sends sign in and storage to a Node stand-in answering `/<tenant>/oauth2/v2.0/authorize` with a loopback redirect carrying code and state, `/token` with JSON (PKCE checked, `refresh-N` keys renewed, `invalid_grant` in reject mode), and `PUT`, `GET` and `DELETE /clips/<name>` (201 for a `Bearer` `BlockBlob`, its `Content-Type` kept). It must answer byte ranges (206, `Accept-Ranges`) or the cloud view cannot seek; `/_stall?on=1` leaves `.mp4` uploads unanswered to see the 30 s stall end. A seeded `CloudToken` (`refresh-1`) makes the editor's button upload; slow the stand-in's `.mp4` reads to see its bar. Real storage is checked with an Azure CLI token (`az account get-access-token --resource https://storage.azure.com/`) on a test blob, never a clip of his.
- The MP4 index (`Mp4Index`): its map against one built from ffprobe's listing, equal to the last digit, over `TestClips`, cuts at odd times, a cut of a cut, B frames with positive and negative offsets, no edit list, picture or sound starting late, 29.97 FPS with 44.1 kHz sound, HEVC, the index at the end, a still window, a fragmented file (left to ffprobe) and a 30 minute clip.
- Cuts and copies: run `SaveSelectionAsync`, `CutAsync` and `ExportAsync` over clips whose picture starts 0, 0.23 and 0.9 s after their sound, since a young session's first picture always comes late: every length must match and the sound must start at 0.
- A still window: record one that moves, stands still after the start, stood still before it, is minimised after the start, was minimised before it and is then restored, and closes. Every recorder ends by itself on `q` (only one that never drew is killed), pictures stand at most 0.15 s apart, every clip has its full length, decodes clean and begins with a picture. Edge shows the right picture at any time, in a cut, a crop and a cut out part too.
- The library: over copies in a scratch root, read the folder and the bin after a sweep, Clear, a delete, two cuts in a row, Restore Original, both undos, a save without sound, Shrink Clips, a removal with the cloud copy behind, and a folder move with a save and a sync during it (raise `ReplayRecorder._saves` by reflection), with a clip held open, with the old folder gone halfway, out of a linked folder and cut off halfway by hand (`MovingFrom` in the settings), each continued at the next start.
- Failure injection: a throwaway `shim.cs` built as `ffmpeg.exe` beside `ffmpeg.real.exe` reads `faults.txt` (`pattern|video,audio,test|hang,crash,die|ms|count`, a timed hang ending in `NtSuspendProcess`), so no AMF process is ever killed to fake a fault.
- A change to number, duration or path handling round trips under nl-BE, de-DE, tr-TR, ar-SA, fa-IR and fr-CH (`Formatter.ParseDuration` reads `٫`) and with paths holding accents, apostrophes, Japanese, `#`, `&` and `%`.
- A before build comes from the index: `git checkout-index -a --prefix=<scratch>\`, FFmpeg copied in, built there. A copied `bin` is no before build: its `staticwebassets.runtime.json` serves the worktree's `wwwroot`.
- `TestClips/` holds five neutral clips made like LetsClip's saves (x264, no B frames, a keyframe a second, BT.709, AAC 48 kHz, the mix first and default, parts named Game, Microphone, Voice Chat): `Monitor 1 2026-10-14 20-15-42` (2 minutes, 720p30, one track), `Pattern Game 2026-11-06 21-04-10` (30 s 1080p60, mix, Game, Microphone), `Pattern Game 2026-11-20 22-31-05` (30 s portrait 1080 x 1920, four tracks), `Pattern Game 2026-11-28 19-47-33` (20 s 1920 x 1020, a silent Voice Chat) and `Monitor 2 2026-12-02 18-12-09` (10 s 1440p120).

## The Website

A harness writes the site and a few clips to the stand-in cloud through the real `CloudUpload` and `SyncCloudAsync`; the stand-in also answers the container's listing with its metadata. Headless Edge opens `gallery` and a link at `1920 x 1009`, `1264 x 680` and as a phone (`Emulation.setDeviceMetricsOverride` with `mobile`, `Emulation.setTouchEmulationEnabled`), and the console stays free of errors.

- The list signed in: sort, filter, search, a card's menu, the hover preview with its volume, the picture flying to the player and back, Back and Forward, the tab left for a minute and shown again.
- By key alone: Tab through the list, a card's menu, the open filter and a clip's page.
- A link signed in and out: Download, Get LetsClip, Copy Link, Share on a phone, the title and picture a chat reads.
- Trouble: an expired key renewed, a refused sign in and listing, a missing picture, a slow or missing video, an empty cloud, storage busy or gone.
- A browser without popovers, anchors, view transitions, a canvas filter, a clipboard or any script still plays the clip; reduced motion moves nothing.
- The sign in and trouble runs change the stand-in for everyone, so each runs alone.
- Press the page once before judging sound, since a browser gives none before. Headless Edge refuses full screen, so its controls are checked with a simulated one.
- A written site is looked at beside the app at the same size: the same clip, card, menu and tooltip must match to the pixel.

## Test Pass

Run only the rows the change reaches. Drivers are throwaway Node scripts over CDP: each press a real `Input.dispatchMouseEvent` after `elementFromPoint` showed the button under the pointer, each result read from the app bar, cards and log. The stand-in game is a file-based WinForms app, the sandbox's only app, drawing moving dots on the first monitor with a quiet tone; its command line picks a plain window, an odd first window (cloaked, zero sized, tool, transparent, disabled, minimised, excluded from capture), a splash, a window remade every few seconds, 0.6 s windows before a steady one, or a storm (minimise and 40 resizes every 9 s). It needs a taskbar entry, or .NET reports no main window. Numbers are the 7800X3D and RX 9070 XT's; a result well off is a finding.

| Scenario | Expected |
|---|---|
| The game starts | Recording in 0.25 s, a save 2.8 to 4.4 s after the press |
| The game closes, then Save | Waiting for a Game or App within 0.8 s; the press saves the kept replay |
| Closed and reopened within 2 s | Recording again 2.1 s later |
| A window made anew every 15 s, then Save | Capture follows each window; two clips, the kept replay and the new one |
| A splash, then the game | The game window recorded 2.1 s after the splash closed |
| Only a cloaked window | Never recorded, Waiting for a Game or App |
| Windows that blink, then a steady one | Refused windows passed over quietly, no Recording Error, the steady one recorded |
| Minimised, then restored | Waiting, then Recording 2.1 s after the restore |
| The video or audio FFmpeg killed, then Save | Recording again within 4 s, the kept replay and the new session's clip |
| The video FFmpeg killed during a save | The save still ends with its clip |
| Save pressed 12 times in 2 s | One clip, eleven presses logged as ignored |
| Record pressed during a save, and right as a saved card lands | Both clips; Record starts at once |
| A lock with a kept replay | No Save button, nothing saved, the kept replay gone |
| 16 CPU burners for 70 s | No audio dropped, frames even, a save in about 5 s |
| The page's browser crashed | Page rebuilt, recording untouched |
| `LETSCLIP_MEMORY_MB=150`, Record 3 minutes | Oldest segments spill past 157 MB, Stop saves about 700 MB of a noisy picture in about 1.8 s, the clip decodes clean |
| A clip with 90 KB of noise in its middle | The log opens it twice, never on and on; then the notice, and Try Again plays the part before it |
| A thousand clips | First cards in about 10 s, every thumbnail in 12.4 s, back from the editor near the top in under 150 ms |
| The second monitor switched off mid recording | Recording on the other monitor 2 s later, the replay kept |
| The storm for an hour, 400 times | Recording throughout, FFmpeg handles and memory flat |
| A 25 minute soak: a save every 2.5 minutes, an editor visit every third, a Record every fifth | At most one full collection, heap 60 to 110 MB, private 183 to 266 MB with the window open, handles about 1900; the video FFmpeg flat at 80 MB and 1160 handles |

## Baselines

7800X3D, RX 9070 XT on AMF, a 2560 x 1440 240 Hz monitor; shares of one core per process.

| What | Baseline |
|---|---|
| Recording 1080p60 with system audio | Video FFmpeg 3% and 75 MB on a monitor, 4% and 81 MB for a 1600 x 900 window, all on the graphics card; on the CPU route 62% and 113 MB, the window 16%; audio FFmpeg 0.2 to 2%, the app up to 1%; every frame, longest gap 16.7 ms. i5-1335U on its GPU route: 19.4% in all |
| By setting | 480p30 2%, 720p60 5%, 1080p30 2%, 1080p120 9%, 1440p60 5%, 1440p144 9%, 1080p240 10%, 1440p240 21%, every frame at each rate |
| Window capture | Follows the window's redraw rate, 23% at 240 FPS with 235 recorded; 144 FPS on a 240 Hz monitor records 120, 120 on a 165 Hz one 115 |
| Idle | Waiting for a game 0.2 to 0.4%; Noise Cancellation about 1%, over half of it RNNoise in LetsClip itself; hidden in the tray 0.10% plus 0.10% for its suspended page |
| Saves and exports | A replay lands 3.3 to 3.9 s after the press, two of them its own end, at 1 minute as at 5; a 3 minute Record in 1.6 s; exports land under every limit on AMF's first try in 4 to 8 s; Shrink Clips 3.8 times real time at 1080p60 |
| A changed recording setting | Nothing recorded for 2.3 s (3.1 s at most), each FFmpeg ending by itself |
| Memory | Tray start waiting 41 MB private; the page release after 10 minutes compacts about 240 MB to 94 MB |
| Pictures | No black end on a filmstrip, uneven frames included (`setpts=(N/20+0.02*sin(N*1.7))/TB`, `-fps_mode passthrough`, `-g 60`). A new one in 0.05 s (light clip) to 0.45 s (a minute at 28 Mbps), 0.9 s at 760 Mbps; a cut shown again 1.1 s after Save Cut |
| Start and pages | Warm start 0.43 s (2.1 s for a new version's first), a clip playing in 0.12 to 0.25 s, Clips with 346 clips in 44 to 60 ms, a 30 minute clip in the editor in 0.14 to 0.24 s |
| Playback | A 1080p60 clip in the editor plays at 25% for WebView2 and 0.3% for LetsClip, on a hovered card at 27%; a trim drag's frames 4.2 ms median |

## Breaking The Cloud On Purpose

After any change to an upload, removal or sync, run `ExportRunner`, `CloudUpload` and `SyncCloudAsync` from a throwaway file-based app against a stand in (`LETSCLIP_CLOUD`) that can refuse, drop the line, or store and then drop it, per request and blob. Storage and `cloud-leftovers.txt` must both end empty each time.

- Storage busy twice, the line dropped once on the video, the page refused, the answer lost offline, a cancel mid upload, a process killed mid upload
- A removal refused at the video, then at a later blob, with a sync before and after
- The line dropped in the middle of a page a sync reads to rewrite it: the sync goes on to the next clip, and the next one writes it
- A replaced copy whose removal fails, Discord refusing the link, a removal while Undo still shows, a restore from the bin over a minute after
- On screen, with a strip slowed to 3 s: leave the editor 1.2 s after Save, Upload and Send, on a clip here, a cloud clip while it downloads and one over the cloud's limit
