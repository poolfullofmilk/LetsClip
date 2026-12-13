# LetsClip

An instant replay recorder for Windows 11, a lightweight Medal.tv in the owner's words: a WPF window hosting a MudBlazor `BlazorWebView`, started with Windows in the tray. It keeps the last 30 seconds to 30 minutes of a monitor, game or added app in memory, with system or game and voice chat sound and a cleaned microphone on tracks of their own beside the mix. A hotkey saves it as an MP4 ending two seconds after the press; Record keeps everything until Stop. The Clips page groups, searches and manages clips; the editor trims to the frame over the waveform, cuts out a part, crops and saves cuts losslessly. Clips upload to a Discord channel (fitted under 20 MB as HEVC when needed) or to the owner's own Azure storage behind a link Discord embeds. It installs itself as `LetsClip.exe`, updates from signed releases and runs its own slim FFmpeg build as child processes. No database.

| Project | Holds |
|---|---|
| `LetsClip.Data` (`net11.0`) | `Helpers` (`AppInfo`, and `Formatter`, `ClipNames`, `SizeBudget`, `TrimRange`, `Hotkey`, `FilePaths`, `AudioTracks`, each with a Debug self test), `ViewModels` (`ClipMetadata`, `ClipInfo`, `CropBox`, `PacketMap`, `ExportBudget` and the rest), `Enums` |
| `LetsClip.Services` (`net11.0-windows`) | `Capture` (`CaptureController`, the app's one entry point, `ReplayRecorder`, `CaptureSession`, the `Segment*` classes, `AudioMixer`, `ClipSaver`, `MonitorCatalog`, `AudioDevices`, `MicrophoneMeter`, `VoiceTrigger`), `Games` (`GameScanner`, `GameWatcher`), `Integration` (`DiscordPost`, `CloudUpload` with `Gallery.html`, `CloudLeftovers`, `BrowserSignIn`), `Media` (`FFmpeg`, `MediaProbe`, `VideoEncoders`, `ClipLibrary` in eight files, `ClipExporter`, `ExportRunner`), `Storage` (`UserSettings`) |
| `LetsClip.Desktop` (`net11.0-windows`) | `App` (start, install, uninstall), `MainWindow`, `Tray` (exit, updates, notices), `Interop` (`DesktopShell`, `OverlayNotice`, `MonitorOverlay`, `WindowMessages`, `TrayMenu`, `SaveChime`, `PageScript`), `Components` (`MainLayout` on the shared `AppShell`, the pages `Clips`, `ClipEditor` and `Settings`, `Shared` by purpose), `wwwroot` (`LetsClip.css`, `Clips.css`, `Editor.css`, `Page.js`, `AppShell.js`, `Editor.js`), `FFmpeg` (build and fetch scripts, patches, the fetched binaries), `Voice` (the keyword model, in git) |
| `LetsShared.Look`, `LetsShared.Desktop` | Copies of the private `poolfullofmilk/LetsShared`, pinned by `LetsShared.pin`, never edited here: change LetsShared, commit there, then `powershell -File ..\LetsShared\Sync.ps1 -App .`. The desktop copy holds the updater (`Updates`), `ProblemReport`, `ProcessStarts`, `AppShell`, `MoreMenu` and the update dialogs |

Licence: MIT (`LICENSE.txt`). The FFmpeg build stays GPL v2 or later as a separate program and `scale_d3d11.patch` under FFmpeg's licence, `LetsClip.Desktop/Voice` and its sherpa-onnx library under Apache 2.0; their notice and source in `THIRD-PARTY-NOTICES.txt` stay whole.

`Docs/Verify.md` holds the sandbox and the tests, `Docs/Release.md` publishing, signing, install, updates and the screenshots, and `LetsClip.Desktop/FFmpeg/README.md` the FFmpeg build and what to rerun on every FFmpeg update. The dated history up to 12 December 2026 and the old topic docs, with the measurements behind many values here, are in git: search `git show 278989f:Docs/History.md` (or `Capture.md`, `Export.md`, `Layout.md`, `Behaviour.md`, `Recovery.md`) for a class, setting or word before changing a behaviour.

## Build, Run And Publish

The FFmpeg binaries are not in git, and a build without them stops (`RequireFFmpeg`). After cloning, once:

```
powershell -ExecutionPolicy Bypass -File LetsClip.Desktop/FFmpeg/Get-FFmpeg.ps1
```

```
dotnet build LetsClip.slnx
dotnet run --project LetsClip.Desktop
dotnet publish LetsClip.Desktop -c Release -p:BaseOutputPath=<scratch folder>\
```

A Release build is one self contained ReadyToRun exe of about 122 MB, `LetsClip_v<Version>.exe`, holding `wwwroot`, `FFmpeg` and `Voice`, unpacked once to about 270 MB under `%Temp%\.net\LetsClip`. Publish to a scratch `BaseOutputPath`, since a Release exe running from `bin\Release` locks it. The csproj stamps the commit (`AppInfo.Commit`) What Changed compares from, so a release is published from its own commit. Razor errors in unchanged files in Release while Debug builds clean are the build server's state: `dotnet build-server shutdown`.

## Where Data Lives

| What | Where |
|---|---|
| Settings | `%AppData%\LetsClip\settings.json` (`UserSettings`), written through a flushed temporary file and a rename; an unreadable one is kept as `settings.json.damaged`. The Discord webhook and the cloud's refresh token are DPAPI encrypted for the Windows user (`dpapi:`), so another PC or user reads as signed out |
| Clip details | `<clips folder>\.Details\<file name>.json`, hidden, so a folder moved in Explorer keeps them; matched by size and a write time within 2 s, since FAT32 and exFAT round it. A clip renamed in Explorer adopts the details of a clip that left with its size and time (`ClipLibrary.Adopt`). A cloud copy keeps them, so the clip lists as a cloud card |
| Saved clips | `Videos\LetsClip` or the picked folder, never inside LetsClip's own folders, named `<game, app or monitor> yyyy-MM-dd HH-mm-ss.mp4` or their given name. Changing the folder moves every clip, export and details file |
| Exports | `<clips folder>\Exports`, one per clip, named like it (`.mp4`, or `.ogg` or `.m4a` for the sound alone); a new one sends the last to the Recycle Bin, as does an export whose clip is gone |
| A saved cut's whole clip | Through `<clips folder>\.Originals` for `File.Replace`, then the Recycle Bin, where Restore Original finds it; leftovers there go to the bin at the next start |
| Deleted clips | Windows' Recycle Bin, never emptied by LetsClip; Recently Deleted reads its `$I` records and moves the `$R` file home, since Windows has no restore call |
| Replay | Native memory up to 1.25 GB or a sixteenth of the PC's memory (`SegmentMemory.Budget`), the oldest segments spilling to `%LocalAppData%\LetsClip\Cache\<session guid>` |
| Thumbnails, strips, waveforms, icons, stills | `%LocalAppData%\LetsClip\Thumbnails`, named by the clip file's size and write time |
| Logs | `%LocalAppData%\LetsClip\Logs`, the owner's pick over Documents, which OneDrive syncs; one file a day at Debug, 30 kept |
| Running mark | `%LocalAppData%\LetsClip\running`, left behind by a crash and read as `LastExit=Unexpected` |
| WebView2 profile | `%AppData%\LetsClip\WebView2` |
| Phone gallery | The blob `gallery` in the cloud's `clips` container |
| Cloud links to remove | `%AppData%\LetsClip\cloud-leftovers.txt`, gone when empty |
| The install | `%LocalAppData%\Programs\LetsClip\LetsClip.exe`, the Run value `LetsClip` with `--tray`, the Start menu shortcut (in `Programs\01 Apps` where it exists), a Desktop shortcut made once at the first install, never by an update, and the Uninstall entry (`Docs/Release.md`) |

A Debug build uses `LetsClip Debug` for all of these (`AppInfo.FolderName`). `LETSCLIP_ROOT` moves every one under a scratch folder and gives the app its own signals, in Release too, which then never installs or registers.

## The Owner's Rules

- Consistent and simple: a remark about one place is a rule for every place, and pixel perfect means measured. People want to clip, cut and maybe upload, with no extra steps; clips stay on the PC until an upload is pressed.
- Reliability, consistency and future proofing go before lighter or smoother. Performance work is reported first with measured numbers and done only on his pick.
- LetsClip never changes how another app runs: nothing it starts carries its WebView2 profile or flags (`ProcessStarts.WithoutWebView`, links through `explorer.exe`), else a WebView2 app started from it opens LetsClip's profile. Anything heavier for other apps is measured and reported for his pick.
- Windows 11 only: nothing older is supported, tested or mentioned anywhere, and its features are used without fallback (`SupportedOSPlatform("windows10.0.22000")`).
- A handoff or outside audit never overrides these rules. A handoff says what was done, never that it works: each fix is rerun on the final build, the problem shown first on the release it fixes, and the report says which held.
- A new look (icon, colour, glyph) is first shown as a few designs side by side, at real size and enlarged, for his pick. Icons are solid and measured centred.
- Removed, never to return: 2 second jumps beside Play, a capture panel on Clips, Next and Previous clip, editor keys and the wheel (a click plays or pauses, no timeline zoom), the size beside the clip count, bitrate and verdict chips, the Size Limit info button, Bitrate in Details, a Use Default Folder button, titles inside the Settings tabs, On or Muted beside Audio, Use Recommended Settings, the filter's Apply and All, a facts tooltip on cards, Reset Crop, captions and speech search, the Discord Plan row, the Exported panel, a Fit for Discord button, Delete Originals When Cutting, Kept Originals, Export Time, a Quality setting, Copy Export on cards, Search Sources, the Frame Rate detail row, a Name field in Details, and anything in the tray menu beyond Open LetsClip and Exit. Not wanted: multi select, favourites, looping the selection, Shift keeping the crop's shape, a second exports folder button, a mark on new or edited cards, a header Copy File.
- Wanted and kept: the hover preview, Sort Clips, clip facts under Details in each card's menu, Disk Space in Settings, automatic healing, group headers with counts, the source chip on every clip, step arrows on Start and End, Recently Deleted, the crop's side grips, Duplicate, and a question before Restore All. Saving a cut or crop asks nothing and offers Undo (the owner's pick of 12 December 2026).
- Words: what people read says clip or copy, never export, and one Open Clips Folder covers both. No full path on screen: a folder shows relative to the profile (`FilePaths.ShownPath`). No app is named where nothing goes to it. Dates read `Today at 8:05` or `17th of November at 11:22`, the year only when not this one, group headers `November` or `October 2025`; numbers follow the Windows culture; file names keep `yyyy-MM-dd HH-mm-ss`. Labels are Title Case with a, an, the, and, or, as, at, by, for, in, is, of, on, per, to and with lower case mid label; sentences are sentence case.
- Problems: anything that can fix itself does so unnoticed; only what lasts or what the person alone can fix is shown. One setting's lasting problem is a warning chip left of its control, underlined and clickable when it opens its fix; a global one also gets an app bar chip left of Save (`HotkeyChip`, `DiskChip`); a failed press is a warning snackbar; a full width Notice only for a whole page or panel.
- A control that would change nothing is disabled; one already on can always be turned off. A greyed control says why with Not Used where its value was, never a tooltip.
- Numbers follow live: every value on the editor's right follows a drag, slide or change while it happens. Drags tell Blazor one call at a time, the newest waiting (`OnRanging`, `OnCropping`), and Blazor redraws only the numbers.
- Filled buttons carry the chips' slight shadow (`LetsClip.css`, his ask of 12 December 2026), where the shared look keeps them flat.
- Movement takes 120 ms for a hover and 150 ms for what arrives or opens; never slow the crossfades or flash a spinner on a quick load. Loading is one centred spinner, never a skeleton.
- The window is at least 1280 wide and a smaller screen zooms the page (`FitToScreen`): never a stacked or icon only layout.
- The Clips header holds only Search, Sort Clips, Filter by Source, Open Clips Folder and Recently Deleted.
- Tooltips open above their control, inside the window; only the app bar's open below and the volume buttons' to the left.
- Closing the window hides it to the tray with no question and no notice; only the tray's Exit ends LetsClip.
- Every notice outside the window is one `OverlayNotice` pill in LetsControl's look: never a Windows notification, never clickable, its words saying what is true. Notifications are off by default and gate only a save (Saving Clip at the press, then Clip Saved with the game's name and length) and the game being recorded or passed over; with them off the chime answers a press, and problems, a recording that ended by itself, the black and the silent clip warning and the unknown app offer show regardless.
- The log reads like LetsWatch's: two lines an entry (`App.LogLayout`), `Key=Value` after the message's colon, secrets only as Set or Removed (`UserSettings.ForLog`).
- Never do anything with hotkeys: no mouse buttons, screenshot key or second save key. Saying clip that is the one other way, his pick of 13 December 2026, off by default. A press during a save does nothing and one within 2 s of the last is ignored.
- Ignore HDR: it stays blocked with its message.
- The defaults are his settings: a minute, Save Sound on, the microphone on at 80%, given to existing installs by `UserSettings.DefaultsVersion` blocks 3 and 4, and Only Record Game and Voice Chat on for new installs alone. A later default reaches existing users once through a new block (raise `CurrentDefaults`), unless he names new installations only; nobody's choices are reset unasked.
- About shows the GitHub repository description word for word, its last full stop left out; both change together at a publish.

## How It Works

### Capture

- Recording has no switch: `CaptureController` starts it at launch and after an unlock, a wake, the display or a monitor returning, and only Exit ends it. Screens say Recording, never Buffering, Starting or Stopping; restarts stay out of sight and Save stays enabled.
- Every ask (a setting, the page, the tray, a Windows event, the game watcher) runs `CaptureController.StepAsync` alone under one semaphore and restarts only when the wanted `CaptureOptions` differ from the running ones. Settings reach capture 2 s after the last change (`StepWhenSettledAsync`), since each restart clears the replay.
- Every failure retries by itself after 2, 5, 15 and 30 s, then each minute. The error shows only after four quiet failures, about a minute, or at once for what the person alone can fix (`CaptureBlockedException`: HDR, too little space, FFmpeg missing, the monitor gone), Try Again beside it.
- Holds (locked, asleep, display off, exiting) stop recording and clear the history. Every other end keeps the ended replay for its length plus 15 s (`ReplayRecorder.KeptReplay`), saved as its own clip beside the new session's, so one press can give two clips; nothing splices across sessions.
- Two FFmpeg processes, video and audio: in one, the scheduler held the video to 6 FPS whenever the audio pipe lagged. Every child is opted out of power throttling (`FFmpeg.Start`), which dropped capture to 35 to 45 FPS while the window showed.
- Segments are one second MPEG-TS files, each through its own named pipe read by a blocking thread, never the thread pool, into native memory (`SegmentBuffer`), never the .NET heap, where two large arrays a second forced a full collection every 26 s.
- Monitor frames are timed by count (`setpts`), since `ddagrab`'s stamps double up under CPU load; window frames keep their stamps.
- The encoder is the first that encodes test frames (`VideoEncoders.WorksAsync`): AMF, NVENC or Quick Sync for each GPU present, the recorded monitor's card first, since Quick Sync refuses on a laptop whose Intel GPU drives no display, then x264. One second GOP, no B frames, BT.709. AMF runs VBR peak without preanalysis, which loads onnxruntime at about 420 MB. x264 runs 4 threads: its default held 643 MB and fell to 56 FPS at 1080p60 on the i5. Capture stays H.264: HEVC measured 0.39 dB better at the same rate, not worth the risk.
- AMF can hang at init after another AMF process was killed, so a hardware encoder gets two starts before the next one, and `UpgradeAsync` moves back to a better encoder by itself.
- Windows arrive sized by `gfxcapture`'s patched Lanczos and convert on the GPU (`scale_d3d11`, LetsClip's patch, for AMF and NVENC); a monitor converts there only upright at its own size (`ReplayRecorder.ConvertsOnGpu`). A scaled or turned monitor stays on the CPU's Lanczos, his pick, until real display changes on his monitors prove a GPU route keeps display change recovery. A failed GPU start falls back silently to the CPU route.
- Games Only records the game's own window, never the desktop. Known games come from the Steam, Epic, Riot, Rockstar, Roblox and Xbox libraries, `Games` folders and what Windows saw run, plus added apps; a launcher is never the game. A library game outranks an added app: an open browser added as an app once kept a later game from ever recording.
- The game's window is LetsClip's pick, the largest visible, uncloaked, unowned top level window, never `MainWindowHandle`. A window Windows refuses is skipped for 30 s and the next tried 2 s later, since Windows can refuse a healthy window once. A different listed game filling a monitor in front for two checks takes the recording, never during Record or a save, so a launcher counted as a game never holds it.
- A Record switch turned off puts a game or app in `RemovedGames` and leaves it listed; only Remove (`CaptureController.RemoveApp`, with Undo) takes an app out of `AddedGames`. Remove shows only for an app added by hand, never for a library game or one on the Start menu, which would come straight back. Games and Apps lists by name alone, and an exe picked with Browse is searched for, since it can land far down (the owner's picks of 13 December 2026). An exe under the Windows folder is never offered or added: a keep awake helper was once offered as `Microsoft Windows Operating System`.
- With two listed apps open the one recorded stays, and the other one in front is said to wait (`GameWatcher.PassedOver`, `Recording Overwatch, Not LetsPlay`), once an app until another game is recorded.
- An unknown app filling a monitor is offered once ever (`OfferedApps`), and with Games Only and no game a press adds it and saves nothing; `GameWatcher.MayBeGame` keeps browsers, players, Remote Desktop and voice apps out.
- Refresh rates are `QueryDisplayConfig`'s fraction rounded (59.94 reads 60), never `DEVMODE`'s, which truncates.
- A stall is 20 s without a segment, so an 8 to 9 s disk freeze passes with the history kept. Idle wakes nothing: `StatusChanged` fires only on a real change and the health check runs only while a session runs.

### Sound

- With parts apart the audio FFmpeg reads a `5.0` or `7.1` layout that is no surround: each part on its own channels and each volume on a channel of its own, multiplied in, so a volume change applies within 40 ms without a restart. A clip holds the mix first and default, then its Game, Microphone and Voice Chat tracks.
- Game and Voice Chat records the game and each voice app by process loopback, which covers a process and its direct children: a voice app that started the game stays out of its tree, Steam is no voice app since it starts every game, and music cannot get a track. A second recorder of one tree in the same mix nearly cancels the first; a standby session's own recorder leaves the running one untouched (measured), and one that failed to connect is tried again every 10 s (`AudioMixer.Follow`).
- The mixer's pipe is 32 bit float and only the mix has a limiter (`alimiter=limit=0.95` after `amix` with `normalize=0`).
- Audio threads run in Windows' `Audio` class with a second of WASAPI buffer, the writer 300 ms behind the clock, and logs go out on NLog's own thread: a busy laptop starved normal threads, and one log write blocked audio for a second.
- The save chime mutes the loopback while it plays, so it never lands in a clip, and an idle output first gets half a second of inaudible signal to wake it.
- Save by Voice (`VoiceTrigger`) listens for clip that on the picked microphone, only while recording, whether or not the microphone itself is recorded, and what it hears never leaves the PC. A hit goes the hotkey's way. The model is sherpa-onnx's English keyword spotter (3.3M, int8, 5 MB) with the phrase spelled the ways the model hears it, accents included (`clipped at` for `clip dat`), and sound-alikes (`~` names) that catch click that or clip it, all in `Voice/keywords.txt`. Measured on 243 synthetic phrases in three voices, nine paces and pitches and ten accents: 86% heard clean, 78% with noise 15 dB below and 76% spoken very softly, where the one spelling before heard 55, 52 and 49%. One false save in 3 hours of ordinary talk, about 45 in 3 hours of text that keeps naming clips, 1.7% of one core and about 40 MB. A higher threshold or an automatic gain only lost phrases. Windows' own recogniser went off on a third of the sound-alikes and exists only on PCs set to a few languages. Its files load by bare name from their own folder, since its loader cannot read every folder name.
- A saved game clip whose game track is silent says so once per game and run (`Tray.WarnIfBrokenAsync`), since the game may be muted in Windows; added apps and monitors are left out, as silence is normal there.
- Noise Cancellation (`CaptureSession.VoiceCleaning`) has one sensitivity for everyone, no strength setting, and is measured: the gate does the noise work, since `afftdn` alone takes off 6 to 8 dB whatever its setting; `speechnorm` ends the chain, as faster settings raised the noise with the speech; voice chat skips `speechnorm`, which would undo Voice Chat Volume. `adeclick`, `anlmdn` and `arnndn` crash FFmpeg 9.0.2 on some inputs. Measure any change on synthetic voices and noise first.

### Saves And Record

- A save ends two seconds after the press (his words: `I press at 9:00:00, it should save a clip that's 1 minute long, but from 8:59:02 till 9:00:02`) and keeps exactly its replay length; that length is the span asked for, since the remux's progress times read 0 or negative under `-copyts`.
- A save writes a hidden `.LetsClip-<guid>.mp4` and renames it only once FFmpeg reports its end with video written; a leftover from a crash is ignored and never deleted, since the folder is the person's. `CacheFolders.Delete` deletes only segment files in a GUID folder directly under the cache.
- Free space counts only what spills, so a full C: never stops a replay held in memory. A save checks that its segments plus 50 MB fit the clips drive and otherwise refuses at once.
- Record pins its segments from the press until its save ends. A restart, lost session, update, Exit, shutdown or sign out stops and saves it first, waiting as long as the save takes, and an ended one always says Recording Stopped or Recording Not Saved. Meanwhile the encoder upgrade and background updates wait, and it stops itself before the clips drive fills.
- Shutdown or sign out during Record or a save answers no with `Saving the recording`, saves like Exit, then exits (`Tray.EndSession`). The reason sits on a plain message window (`WindowMessages`), since Windows ends a windowless app 5 s into a shutdown and WPF's `SessionEnding` alone was not enough.

### Editor And Clips

- The waveform is one outline of the mix (`drawWave` over `.sound.txt`); a new look renames the suffix, so old files are not read.
- Trim points are frame starts from the packet listing: Set End Here takes the next frame's start, so the frame seen is the last kept, and the player seeks half a millisecond inside each edge.
- A lossless cut is `-ss` before `-i` with `-c copy`: FFmpeg starts at the keyframe before and the MP4 edit list hides the pre-roll. Cuts and encodes start 1 ms early (`TrimRange.EdgeMargin`), since FFmpeg drops a frame starting before `-ss`; no `-shortest`, which dropped the last frame when the sound ended first. A copy caps each frame's duration at the selection's end (`setts`), since a still window's last frame kept its long one. It maps the picture and the sound alone, since MP4 refuses the time track of a camera's clip.
- Every save replaces the clip in one `File.Replace` through `.Originals`, only once the result's probed length matches its selection, the whole clip going to the Recycle Bin for Restore Original. The new file is stamped into the details before the old one leaves for the bin, or a listing meanwhile reads a new clip and drops its name and cloud link. A crop always encodes, at the clip's own bits per pixel, and hands over to the next encoder when a card passes its test and then fails, like an export.
- The editor's Rename is disabled while the clip downloads (from the editor or its card), a cut or crop saves, the clip exports or uploads, or its cloud link takes a new name (`ClipEditor.CanRename`, checked again once typed), since a rename then split the file from its details. A clip exporting or waiting cannot be trimmed, cropped or saved (`Changeable`, `data-locked`), nor deleted, restored or removed from the cloud.
- Each loaded clip gets its own `_lifetime` and `ExportPanel` is keyed (`_panelKey`), so a rename or a jump never inherits the last clip's probe and picks. The library forgets a clip's details only once its folder settles with the file still gone (`Settle`), since a cut moves the file away and back.
- The editor starts from the clip as saved on every visit: opening one drops its trim, crop and sound picks (`ClipLibrary.ForgetPicks`), and closing the window goes back to Clips. The details file holds picks only so a rename or a download keeps them while the editor is open, so a card's Discord and cloud uploads always send the whole clip.
- One filled button under Details does everything left in one press (`ExportPanel.NextText`, the owner's pick of 12 December 2026: `He just wants to clip and upload and send`): Save, Upload and Send (to Discord, which did not fit the button), less whatever is done, not set up or not possible (no channel, signed out, over the cloud's limit). Shorter steps sit in the More menu right of it, his pick, shown even for one (`OtherSteps`: Save and Upload, Save Only, Upload to Cloud, Copy Link, Send to Discord Again), and it turns into Copy Link once the clip is uploaded and sent. Nothing says why the cloud is left out of a long clip, he found that line in the way. The header holds Copy alone, no Discord. It spins and reads Saving until the file is written, then the upload's bar with Cancel Upload takes its place, and leaving the editor meanwhile, while it downloads, saves or reloads, never drops the upload or send: what follows a save reads the file, not the screen (`PassOnSavedAsync`), and a cancelled reload never ends the press (`ReplaceFileAsync`). A card's menu follows the same rule (`CloudUpload.Takes`).
- A save's Undo (`ClipEditor.OfferUndo`, `ClipLibrary.UndoSaveAsync`) gives back the file that very save replaced, with its trim, crop and sound picks, while Restore Original always gives the first recording. It goes once the clip changes, exports or closes. A save that goes on to an upload or a send offers none, since that follows at once. The one question left there is for a cloud copy about to be replaced, since links already shared stop working.
- The Clips title scrolls with the page and each group title takes its place, pushing the last one up out of sight at the app bar, while the header's tools stay (`.clips-page` in `Clips.css`, the owner's pick of 12 December 2026). Nothing shows behind the app bar's glass: the scroll area ends at its bottom edge. It is sticky positioning and `scroll-state` alone, no script. A title is opaque only while stuck, so the last row above it keeps its whole shadow, and reaches 2 px past the edge, or rounding shows a line of the cards. The stuck title's shadow is its own element among the cards (`.clip-title-shadow`), which ends behind the title before the next one arrives, and `.clip-title-cover` hides the last row's shadow while one title pushes the other, or a line slides through the tools. The cover sits in its own box (`.clip-title-room`), since Chromium holds a sticky grid item to the whole grid, not its area. Sorted by size or length there are no groups and the title itself stays.
- Search looks past capitals and accents (`Formatter.Finds`, `cafe` finds `Café`), and a typed time may be `90`, `1m30s` or `1:30` (`Formatter.ParseDuration`).
- A card closes its menu before opening a dialog or copying the clip (`ClipCard.CloseMenuThenAsync`): MudBlazor closes a menu only after its item's `OnClick` returns, and an open menu behind a dialog takes Escape and focus from it.
- A name is typed where it stands (`ClipName`, the owner's pick of 13 December 2026 over a dialog), on a card and in the editor: a press on it, Rename in a card's menu or the pencil selects it, Enter or leaving the field saves, Escape keeps the old one and an empty field gives the default back.
- One part can be cut out of the middle (`TrimRange.GapStart` and `GapEnd`, zeros for none). It starts at the playhead as a fifth of the selection, with red handles of its own, playback skips it, and Keep This Part takes it back. Such a save always encodes the picture at the clip's own bits per second and the sound at 128 kbps a track, by simple filters (`select`, `asetnsamples` of 1 ms with `aselect`), since `filter_complex` loses the track names the parts are read from. An export with a crop, a sound pick or a Discord fit first writes the clip without the part, then works on that (`ClipExporter.RunWithoutGapAsync`). Measured frame exact, beeps within 1 ms, 68.7 MB against About 70.8 MB.
- A video no probe could read shows as an amber chip beside the Clips count naming the files, never as a card; one written within the last 10 s is left out, since it may still be copied in (`ClipLibrary.Unreadable`).
- A deleted clip waits until its Undo snackbar closes, then goes to the Recycle Bin with its details; Exit and opening Recently Deleted finish pending deletes first, so a clip never reaches the bin without its details. That snackbar sets `RequireInteraction = false`, since MudBlazor 9 reads a missing value as true and the clip would never go.
- Cards carry a `view-transition-name` only while 120 or fewer are drawn: Chromium captures every named element twice, and 1,000 named cards made one sort take 10.5 s. Card changes animate inside `.page-scroll`, since a document wide transition sends every click to the root.
- No card render touches the disk: a thumbnail's URL has no stamp, its picture named by size and write time, and a clip's URL carries `ClipInfo.WrittenUtc`, read once when listed. A card is its own component (`ShouldRender`) whose menu is built on the first press.

### Export And Discord

- Copy File means exactly what was recorded, without loss; only a crop, a sound part left out or a needed Discord fit encodes. A clip has one export, named like it. The sweep of leftover exports bins only one that no details name and whose stem, numbered or not, matches no clip, and only on a drive with a Recycle Bin: never widen it.
- A fit for Discord is HEVC (`hvc1`) on the graphics card after a 12 frame test, then its H.264, then x264 two pass, stepping through 1080p, 720p, 540p, 360p, then 240p at 60, 30 and 15 FPS (`SizeBudget`), then blurrier with a warning; it never says Too Long while a smaller picture, lower frame rate or the sound alone could fit. The steps sit just above AMF's floors (H.264 about 1.7 to 2 Mbps at 1080p, HEVC overshooting below about 1.5 Mbps), and AMF's HEVC refuses anything under 384 x 216. No AV1: Discord states no support for AV1 uploads, while HEVC plays in its desktop and web apps.
- AMF exports stay `-quality quality -rc vbr_peak` without preanalysis or VBAQ, which moved VMAF by 0.09 or less and ran 1.1 to 1.8 times slower. A pass has no time limit, since a fixed one killed long crops still working, only 15 s without progress (10 s to a hardware encoder's first, counted once FFmpeg runs, as Windows can take 5 s to start it). Frames are thinned with `fps=<rate>:round=up` before the scale; plain `fps` starts a frame late.
- A sound only fit is Ogg Opus, since Discord plays `.ogg` inline but shows an MP4's sound as a black video. A re-encoded sound is evened toward -14 LUFS (EBU R128 over the selection, at most +10 dB); a copy keeps its sound.
- A webhook gets the server's limit (20 MiB, or 50 or 100 MB with boosts), never Nitro's, and nothing says which. Upload sends the selection as it is first, when no bigger than what the channel took or as a trial up to 100 MB, then a fit for the size the channel took (`UserSettings.DiscordLimit`, 20 MB at first), then 20 MB when that is more. Discord reads every byte before a 413. A 413 steps down; passing trouble is retried three times on a final post, never on a trial.
- While the clip's cloud copy is current and nothing is changed, Discord posts the cloud link alone and Discord draws its card from it.
- Size reads About at 92% of the limit for an encode, which lands at 86 to 95%. For a copy they are weighed from the packet listing plus the sound's lead-in from the keyframe before, and a remixed sound counts a flat 128 kbps.

### Cloud

- The browser signs in for both the cloud and Discord through one loopback page (`BrowserSignIn`, PKCE, no secret). Discord's public application `LetsClip` is on the owner's account (`1581473135918588007`), its page lets the person pick server and channel (`webhook.incoming`) and hands back a plain webhook, so nothing else changes. It returns only to `127.0.0.1` on ports 47611 to 47613, each registered there word for word, and its webhook carries LetsClip's name rather than the channel's, so the row reads Connected. Use a Link stays beside it, for a server someone else manages.
- The cloud is the owner's alone: Microsoft sign in with PKCE for the single tenant registration `LetsClip`, through a loopback page on `127.0.0.1`, since Explorer cuts links at 260 characters and Microsoft's address is about 430. The Cloud row stays hidden until someone signed in on that install, since only his account passes Microsoft's page.
- The sign in's loopback reads each request's whole head, since an unread one resets the connection, and answers the same page five minutes more, since Edge resends.
- Storage is the account `poolfullofmilk`, container `clips`, public blobs under a random 96 bit name, every request sending `x-ms-version` 2021-08-06 so open ended ranges answer 206 and the clip view can seek. Clip, still, strip and outline are immutable for a year, so a replaced one needs a new name; page and card are `no-cache`.
- A clip up to Longest Cloud Clip (`UserSettings.CloudSeconds`, 30 s unless he picks 1, 2 or 5 minutes) uploads as saved and moves there: the file leaves for the Recycle Bin with Undo and the details stay as a cloud card. A cloud copy stays as uploaded: a later cut marks it behind (`IsCloudBehind`) and the next upload replaces it under a new link; deleting the clip reads Remove From PC and never touches the blob.
- A sync adds, forgets or unlinks cards only from a listing read whole, forgetting one only when its own link answers 404 too; anything letting a sync remove more is asked first. Only uploads and removals sync. A blob carries its clip's details as metadata, from which another signed in PC writes its own; they are outside input (`Gallery.html` sets every value with `textContent`), and nothing of one PC's (export, whole clip, trim, crop, picks) crosses.
- `temporarily_unavailable` and `server_error` never sign the row out: a sync every ten minutes would meet them.
- Nothing is left behind in storage: an upload's link is written to `cloud-leftovers.txt` before its first byte (`CloudLeftovers`) and leaves it once the clip's details hold it, which is before Discord hears of it. A failed, cancelled or crashed upload and a replaced copy stay on that list and the next sync removes them, never at once, since storage can still take a cut off piece after the delete. The sync skips a running upload, clears a link a clip holds and never lists one on it as a card.
- A removal deletes the video first and the page last. Refused at the video, nothing changed and it says so; cut short after, it counts as removed and the sync finishes it. Uploads and deletes ask three times while the line drops or storage answers 5xx, 429 or 408, and a page removed meanwhile is never written back by a rename.
- A clip leaving the cloud goes through `ClipLibrary.LeaveCloud`: a file still here keeps its details without the link, and a card alone sends its details to the Recycle Bin, where a restore finds them by the clip's size and time however much later (`DetailsWith`).
- A change to `Gallery.html` raises `CloudUpload.GalleryVersion`, and one to the clip page `PageVersion`, so an older LetsClip never writes over a newer page and a sync rewrites older ones. A page is rewritten only from one it could read, since a guess during a storage hiccup would lose its still and its Discord card.
- The clip page carries `og:title`, since Meta lists it as required for a WhatsApp card; Discord therefore shows the name as a link, and the oEmbed card names no author, so the name shows once. WhatsApp never plays a linked video, it shows the still, name and date. The account's `$root` container holds a public `robots.txt` that allows everything, since it answered 401 until 12 December 2026 and link preview bots may ask for it first.
- Discord downloads the whole `og:video` before it draws a card and draws none for a big one: on 12 December 2026 it read 37 of a clip's 43 MB in 8.4 s, then all of it in 8.0 s, and drew nothing either time, while clips of the same format up to 36 MB had their card. Whether it counts seconds or bytes is unknown. So an upload over 25 MB (`CloudUpload.PreviewMegabytes`) first gets an H.264 copy under that size, `<name>.small.mp4`, for `og:video` alone; the page, the gallery and a download keep the clip itself. A copy that fails never stops the upload. The ten big clips uploaded before that got theirs by hand. LetsClip's log says 30 s after a send whether the card came (`Card=Drawn` or `Card=Missing`).
- Links stay on `blob.core.windows.net`: storage serves a custom domain over HTTP only, Discord's embed needs HTTPS and the domain root carries mail, so a custom domain needs a paid front.

### Updates

- LetsClip runs the shared updater (`Updater.Use` first in `App.OnStartup`), in the tray, with 3 minute waits for a replaced copy and for uninstall. Since 12 December 2026 it follows the shared, LetsPlay derived behaviour in five edge cases (`Docs/Release.md`).
- An update may restart LetsClip in the background, losing the unsaved replay, but only after 10 minutes hidden with nothing saving, exporting, shrinking or recording (`Tray.InstallWhenIdleAsync`), never during Record. Update Now stops and saves Record and waits for running saves (`CaptureHolds.Exiting`).
- What Changed shows only once an update is installed; the offer names the version, with Later and Update Now, nothing more.

## Looks Wrong But Is Not

- A saved clip holds up to a second of keyframe pre-roll at negative times behind its MP4 edit list; players never show it. A warm-up clip can start with a second of audio before its first frame, and a still window's clip can end its video before its audio.
- Its chime and notice come about 2.5 s after the press on a monitor, since the save ends 2 s after it.
- A window capture on the CPU route with AMF or NVENC opens a second, unused D3D11 device (`d3d11va=spare`): sharing the capture's device crashed AMD's driver on a window resize. About 2300 handles for a window capture are three devices, not a leak.
- The capture's reader skips standard error lines not starting with `[`, since AMF prints onnxruntime's core lines first.
- Every FFmpeg run closes its redirected pipes itself (`FFmpeg.Release`): .NET leaves hand read pipes open after `Process.Dispose`, two handles a run.
- `ExtendedLimits` and `AdapterDescription` lay out only the fields read, at their 64 bit offsets; the app is x64 only.
- With Games and Apps Only off, a press names a monitor's clip after a switched on game or app in front, while it still records the whole monitor.
- The preview plays with sound while recording, so it lands in the next clip, except under Game and Voice Chat. `letsClip.setVolume` sets `muted` itself, since a `muted` attribute never mutes an element Blazor adds.
- Record Until Stopped turns the whole tray tile red, and its tooltip refreshes on pointer moves, not every second.
- The probe reads the nominal frame rate (`r_frame_rate`), so a 60 FPS recording of a 32 FPS game reads 60.
- The editor shows from the plain probe within 300 ms and settles frame times and sizes when the packet listing lands, so an early upload is sized from estimates; a listing that timed out is not retried that run.
- Save Crop takes seconds where Save Cut is instant, since a crop encodes.
- Restore Original hides while the clip has a cloud copy, which holds the cut; Remove From Cloud first.
- A short selection's Size can read high for its length, since it counts the hidden pre-roll.
- A small crop box over a still picture's busiest part reads up to a third under, since Size counts the kept part as busy as the whole; the light `TestClips` read far under, a part cut out included, since AMF has a floor near 2 Mbps at 1080p.
- With B frames (foreign clips) a copy keeps frames past End hidden behind the edit list; LetsClip records without them, so its own cuts are frame exact.
- A cut clip sorts by its recorded date, since its file's write time is new.
- The filter's boxes bind a copy (`_draft`), since the cards change inside a view transition and bound boxes would flick back.
- Thumbnails use `-noaccurate_seek` without `-skip_frame nokey`, which left short cuts without a picture.
- A hover preview starts only when the pointer itself moves, never when cards scroll under it.
- The player's video is `object-fit: cover` with no background, since a fractional box showed a black hairline. Its frame loop runs only while playing or seeking: left running paused, it held WebView2 at about 7.6% of a core.
- The trim frame is padding and a spread, never borders, which Chromium floors to screen pixels; its parts round to `--device-pixel`, so each is whole screen pixels at any scale.
- No `scroll-timeline` or `animation-timeline` in `wwwroot`: one stalled precision trackpads for one to two seconds a scroll.
- Discord's sent mark is one key per clip: a cloud link and a file replace each other's mark, so after a saved cut leaves the cloud copy behind the button offers the whole upload and send again.
- Shrink Clips skips clips under 4 Mbps (most exports, every shrunk clip) and lists oldest first.
- A file the Recycle Bin cannot hold (no bin, too large) is deleted for good without a dialog, the owner's pick (`Leave it`, `ShellToBinQuietly`).
- A cloud card can vanish by itself (removed on another PC), and a `(2)` card met a local clip holding its name or, on another PC, is a replaced copy still being removed. A page's `og:description` and Discord's footer can differ: Discord draws its own date from `og:pubdate`.
- Hidden or minimised, the page is suspended after 1 s and released after 10 minutes. WebView2's memory target is never set to Low: that paged about 320 MB out and made every open hang for seconds on the work laptop.
- WebView2 keeps `--autoplay-policy=no-user-gesture-required` though clips open from a press, since a profile whose processes still run with other flags refuses a new environment, as right after an update.
- A maximized window from the tray shows activated even in a sandbox, since WPF refuses an unactivated maximized show.
- The notice hides from capture only while a monitor records, so tests can see it otherwise, and raises itself every 250 ms against a fullscreen game's topmost.
- With no microphone or output the switch stays on: Automatic records silence with no problem and connects when a device appears. A saved device that is gone shows and records Automatic until it returns, rather than reading Unplugged Device.
- Disconnecting Discord or the cloud happens at once with Undo (`UndoSnackbar`, the one Undo there is), which never replaces a channel or sign in made meanwhile. Both rows listen to `Controller.Changed` themselves, since Blazor skips a part without parameters when its page redraws.
- Connect after Disconnect (the cloud's and Discord's), Record and Restore ignore a second click within 600 ms: a double click once opened two sign ins.
- Fix chips open the Saving tab through `Settings.SavingRoute` (`settings/1`), so reordering the tabs moves it.
- About names the author `Poolfullofmilk` (`AppInfo.Author`) while the csproj's `Company` keeps the account's name.
- Every settings save writes new DPAPI bytes for the webhook and cloud token, so `settings.json` differs byte for byte even when nothing changed.
- Reset to Default keeps the clips folder, the games list and what pages remember, named in `UserSettings.WithDefaults`, so a new setting resets by itself.
- `Microsoft.Web.WebView2` and `System.Numerics.Tensors` are referenced only to lift transitive versions: the owner keeps every package newest and none vulnerable.
- The manifest declares Windows 11 (`maxversiontested` 10.0.26300.0) or Windows applies its oldest compatibility, and the log names `Windows 11 Build 26300`, since Windows 11 reports 10.0.

## Every Round

1. `git pull` first, since the owner edits the README on GitHub.
2. Build and run the checks below, then a ponytail ultra audit over what the round grew (dead parameters, single use wrappers, repeated markup, unneeded settings), applied and named.
3. Test only where the change reaches, once, on the final code (`Docs/Verify.md`), and never call something done that was not seen working.
4. Update this file, or `Docs/Verify.md` and `Docs/Release.md`, for what changed: rules worded without date or story.
5. Release only once the owner said publish (`Docs/Release.md`), then report in a few lines.

To close the owner's copy, ask it to exit through its signal `LetsClip.Exit` or have him exit from the tray; never `Stop-Process` a LetsClip, sandboxes included, since force killing can leave AMF stuck.

## Verify

- `powershell -File ~/.claude/scripts/Check.ps1` from the root, and `powershell -File ..\LetsShared\Sync.ps1 -App . -Check` prints `Shared Copy Matches`.
- No test project: the Debug self tests (`SelfTestPasses` through `Debug.Assert`) run on first use of each helper.
- The sandbox over CDP only on the screens the change touched, the test pass only on the rows it reaches, a measured test on FFmpeg's own sources for any media change, and the Title Case scan when visible text changed (`Docs/Verify.md`).

## Work Laptop And Worktrees

- Laptop work goes straight to `master` when its commit is by `poolfullofmilk` (the noreply address, never the work email) and signed with the `Work Laptop Signing` SSH key (`git log --format=%G?` reads `G`); check both before pushing, and it may then be released there with the iCloud key. A commit failing either goes to a `temp` branch with a `HANDOFF.md` and nothing is released; when the owner says on the gaming PC to apply it, read `HANDOFF.md` whole, squash the work onto `master` under the PC's identity, run what it lists and the release, then delete `HANDOFF.md` and `temp` locally and remotely.
- On the laptop `~/.claude/scripts` does not exist: check by hand that added comments capitalise every word and stay within 71 characters. Laptop tests run on `\\.\DISPLAY1`, 1920 x 1080 at 125%.
- A missing .NET SDK goes into a user folder with `dotnet-install.ps1` and `DOTNET_ROOT`, since a session cannot answer an admin prompt. A release builds with the newest SDK installed, its runtime carrying the latest security fixes.
- A worktree needs `LetsClip.Desktop\FFmpeg`'s binaries copied in, since they are not in git.

## Every Repository Of The Owner's

The owner's rules of 1 December 2026, the same in every repository:

- The README matches his other repositories: the title, two screenshots side by side when the app has a screen, never a video or a demo (the owner's rule of 12 December 2026), then `Features`, `Quick start`, `⚠️ Important` and `Technical details`, a handful of short bullets each with no end punctuation. Every Features bullet starts with a verb. The last Technical details bullet is the licence, `MIT, see [LICENSE.txt](LICENSE.txt)`. A downloaded exe gets this Important line word for word: `Windows may warn on the first run since the app is not signed: More info, then Run anyway`.
- The repository's description on GitHub is one or two sentences: what the app is, then what it does best.
- One workflow run stays visible in Actions: after every push, cancel and delete the runs it started (a run that makes a release finishes first), then delete every run but the newest: `gh run list -L 100 --json databaseId -q '.[1:][].databaseId' | xargs -rn1 gh run delete`.
