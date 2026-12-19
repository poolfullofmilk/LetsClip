# LetsClip

An instant replay recorder for Windows 11, a lightweight Medal.tv: a WPF window hosting a MudBlazor `BlazorWebView`, living in the tray. It holds the last 30 s to 30 min of a monitor, game or added app in memory, with game and voice chat sound and a cleaned microphone on tracks of their own beside the mix. A hotkey or saying "clip that" saves an MP4 ending two seconds after the press; Record keeps everything until Stop. Clips groups, searches and manages; the editor cuts to the frame, cuts out a part and crops. Clips upload to Discord (fitted under 20 MB) or the owner's Azure storage. Self installing, updated from signed releases, its own slim FFmpeg as child processes, no database.

| Project | Holds |
|---|---|
| `LetsClip.Data` (`net11.0`) | `Helpers` (`AppInfo`, `Formatter`, `ClipNames`, `SizeBudget`, `TrimRange`, `Hotkey`, `FilePaths`, `AudioTracks`, most with a Debug self test), `ViewModels`, `Enums` |
| `LetsClip.Services` (`net11.0-windows`) | `Capture` (`CaptureController` is the one entry point; `ReplayRecorder`, `CaptureSession`, `Segment*`, `AudioMixer`, `SoundPlan`, `ClipSaver`, `MonitorCatalog`, `AudioDevices`, `MicrophoneMeter`, `VoiceTrigger`), `Games`, `Integration` (Discord, cloud, sign in, the website in `Site`), `Media` (`FFmpeg`, `MediaProbe`, `VideoEncoders`, `ClipLibrary.*`, `ClipExporter`, `ExportRunner`), `Storage` (`UserSettings`) |
| `LetsClip.Desktop` (`net11.0-windows`) | `App`, `MainWindow`, `Tray`, `Interop`, `Components` (pages `Clips`, `ClipEditor`, `Settings`; `Shared` by purpose), `wwwroot`, `FFmpeg` (scripts, patches, fetched binaries), `Voice` (the keyword model, in git) |
| `LetsShared.Look`, `LetsShared.Desktop` | Copies pinned by `LetsShared.pin`, never edited here: change and commit LetsShared, then `powershell -File ..\LetsShared\Sync.ps1 -App .` |

Other docs: `Docs/Verify.md` (sandbox, tests, baselines), `Docs/Release.md` (publishing, signing, install, updates, screenshots), `LetsClip.Desktop/FFmpeg/README.md` (the build and what to rerun on an update).

**No comments anywhere in the code** (the owner, 18 December 2026): no C#, Razor, CSS, JavaScript, XAML, project or script comment, which overrides the comment rules of the global file. A reason worth keeping goes into this file. The reasons once held in comments are at `git show 59d2c2d:<file>`, the longer text of this file with its measurements at `59d2c2d:CLAUDE.md`, and the older history at `278989f:Docs/History.md` (also `Capture.md`, `Export.md`, `Layout.md`, `Behaviour.md`, `Recovery.md`). Search those before changing a behaviour that looks odd.

Licence: MIT. FFmpeg stays GPL v2 or later as a separate program, `Voice` and sherpa-onnx Apache 2.0; `THIRD-PARTY-NOTICES.txt` stays whole.

## Build, Run And Publish

```
powershell -ExecutionPolicy Bypass -File LetsClip.Desktop/FFmpeg/Get-FFmpeg.ps1
dotnet build LetsClip.slnx
dotnet run --project LetsClip.Desktop
dotnet publish LetsClip.Desktop -c Release -p:BaseOutputPath=<scratch folder>\
```

- Fetch FFmpeg after cloning and whenever its pin moves; `RequireFFmpeg` stops a build without it. A worktree needs the binaries copied in.
- A Release is one self contained ReadyToRun exe of about 105 MB, unpacked once under `%Temp%\.net\LetsClip`. Keep `PublishReadyToRunComposite` off: a composite is one big unsigned file that Defender rescans for 20 to 42 s.
- Publish to a scratch `BaseOutputPath`, since a running exe locks `bin\Release`, and from the release commit, since What Changed compares from `AppInfo.Commit`.
- Razor errors in unchanged files in Release alone: `dotnet build-server shutdown`.

## Where Data Lives

| What | Where |
|---|---|
| Settings | `%AppData%\LetsClip\settings.json`, written about 300 ms after a change through a flushed temporary file and a rename, at once before Exit, an update and after Reset. Unreadable: kept as `.damaged`. Still locked: defaults, saving off for that run. The webhook and cloud token are DPAPI encrypted (`dpapi:`) |
| Clip details | `<clips folder>\.Details\<file name>.json`, matched by size and write time within 2 s; a clip renamed in Explorer adopts them (`ClipLibrary.Adopt`) |
| Clips | `Videos\LetsClip` or the picked folder, `<source> yyyy-MM-dd HH-mm-ss.mp4` or the given name. Changing the folder moves everything in two passes round the saves still running (`MoveClipsAsync`): new clips land in the new folder at once, and a sync, Exit and shutdown wait for it |
| A gone clips folder | Saves land in `Videos\LetsClip` meanwhile (`ShownFolder`, `IsFallback`), with a chip in the app bar and Settings; nothing moves back by itself |
| Exports | `<clips folder>\Exports`, one per clip; a new one sends the last to the Recycle Bin |
| A saved cut's original | `<clips folder>\.Originals` for `File.Replace`, then the Recycle Bin for Restore Original |
| Deleted clips | The Recycle Bin. Recently Deleted reads its `$I` records and moves the `$R` file home. Its Clear deletes for good only the listed clips, their details, the original each of those details names and every recycled copy from `Exports` with a dated or a clip's name (`ClipLibrary.ClearDeleted`); anything else in the bin stays |
| Replay | Native memory up to 1.25 GB or a sixteenth of the PC's (`SegmentMemory.Budget`), then `%LocalAppData%\LetsClip\Cache\<guid>` |
| Thumbnails, strips, waveforms, game icons, cloud copies | `%LocalAppData%\LetsClip\Thumbnails`, named by path, size and write time |
| Logs, the crash mark | `%LocalAppData%\LetsClip\Logs` (30 days, Debug), `...\running` |
| WebView2 profile, cloud links to remove | `%AppData%\LetsClip\WebView2`, `...\cloud-leftovers.txt` |
| The install | `%LocalAppData%\Programs\LetsClip\LetsClip.exe` or the folder picked at the first install (the Uninstall entry's `InstallLocation`), the Run value with `--tray`, the Start menu shortcut |

A Debug build uses `LetsClip Debug` (`AppInfo.FolderName`). `LETSCLIP_ROOT` moves everything under a scratch folder with its own signals, and then nothing installs or registers.

## The Owner's Rules

**Working**
- A remark about one place is a rule for every place; pixel perfect means measured. People want to clip, cut and maybe upload with no extra steps, and clips stay on the PC until an upload is pressed.
- Reliability and consistency go before lighter or smoother. Performance work is reported with numbers first and done only on his pick.
- Windows 11 only, no fallback and no mention of anything older. HDR stays blocked with its message.
- Nothing LetsClip starts carries its WebView2 profile or flags (`ProcessStarts.WithoutWebView`, links through `explorer.exe`).
- A new look is first shown as a few designs side by side, at real size and enlarged. A handoff or audit never overrides these rules, and each fix it claims is rerun.
- No code for old versions or their data: a migration goes once its release is past.

**Defaults**
- They are his settings, for a first start and Reset to Default: 1 minute, 1080p60, Games and Apps Only, Game and Voice Chat at 80%, the microphone on at 50%, Noise Cancellation, Save Sound, Notifications, Save by Saying "Clip That" and Start with Windows on.
- An existing install keeps its choices. A default reaches everyone once only through a new `DefaultsVersion` block (raise `CurrentDefaults`), and only when he asks.
- Reset keeps the clips folder, games, Discord, the cloud and what pages remember (`UserSettings.WithDefaults`), so a new setting resets by itself.

**Words**
- Say clip or copy, never export. No full path on screen (`FilePaths.ShownPath`). Dates read `17th of November at 11h22` (`Formatter.FormatDateTime`), only the time under Today or Yesterday. Group headers: Today, Yesterday, This Week, Last Week, `November`, `October 2025`. Numbers follow the Windows culture.
- No line under a Settings title, so the title says it all. A greyed control shows Not Used where its value was, never a tooltip; only an empty Recently Deleted says No Deleted Clips in one.
- The default or recommended choice of a select carries that word greyed on its right (`CostSelect`), never as an item of its own. Automatic in a device list is a real choice: it follows Windows.
- About shows the GitHub description word for word without its full stop; change both together.
- The log reads like LetsWatch's, secrets only as Set or Removed (`UserSettings.ForLog`).

**Problems**
- What can fix itself does so unnoticed. A lasting problem of one setting is an underlined warning chip left of its control that opens its fix; a global one also gets an app bar chip (`ProblemChips`); a failed press is a warning snackbar; a lasting recording problem is the chip in the app bar's centre (`CaptureNotice`). A Notice sits only inside a panel.
- A control that would change nothing is disabled; one already on can always be turned off.

**Look and movement**
- Everything moves on `--ease`: 160 ms for a hover, 220 ms for what arrives or leaves. What crosses the page takes 340 ms (`--travel-time`) on `--travel-ease`, a critically damped spring that leaves fast and settles softly, so it feels natural. Nothing cuts where it can fade, sound included. Loading is one centred spinner after 300 ms, never a skeleton.
- Filled buttons and the picked page link carry the chips' slight shadow; an unpicked page link lightens on hover, since the app bar is too dark to darken.
- Values on the editor's right follow a drag live. Drags call Blazor one at a time, the newest waiting (`OnRanging`, `OnCropping`).
- The window is at least 1280 wide; a smaller screen zooms the page (`FitToScreen`), never a stacked layout.
- Tooltips open above, the app bar's below, the volume buttons' to the left.
- The app icon is Rewind: two solid rounded triangles pointing left, `#F2F2F2` and `#A8A8A8`, a 1 px gap at 30 px, two thirds of the `#444444` tile, each size drawn for itself on whole pixels. `Tray.cs` recolours by those greys (`TileGrey`, `GlyphGrey`), so change them together.
- A game's icon shows through `GameIcon` (an exe's path) or `SourceIcon` (a clip's source) everywhere: the games list, the filter, a card's chip and the editor. An exe's icon is read once off the page thread; a game no longer installed shows the plain icon.

**Pages**
- The Clips header holds only Search, Sort Clips and Filter by Source.
- Settings has the tabs Recording, Saving, Sharing and Audio in one centred column of at most 960 px. Fix chips open `Settings.SavingRoute` and `SharingRoute`, which are tab numbers.
- Every volume is `VolumeButton`: a press mutes and gives the level back, a slider above it in steps of 10 shows the level. `PlayerVolume` is the one for playback, in the editor and on a playing card, sharing one saved level (`PlayerVolume`, `PlayerMuted`).
- The Storage row shows LetsClip (clips and copies), Used (the whole drive, LetsClip included) and Free over one bar, with Recently Deleted (Restore, Restore All, Clear) left of it and Shrink Clips only while a clip can be shrunk.
- Games and Apps lists by name. An exe added with Browse scrolls into view in its list, never typed into the search.
- Closing the window hides it to the tray without a question; only the tray's Exit ends LetsClip.
- Every notice outside the window is one `OverlayNotice` pill: never a Windows notification, never clickable, top middle of what is recorded, only with nothing recorded on the monitor in use (`Tray.Notify`). A save's pill and chime start together. Notifications gates only a save and the game being recorded; problems always show.
- Never touch hotkeys: no mouse buttons, screenshot key or second save key. A press during a save does nothing, one within 2 s of the last is ignored.

**Removed, never to return:** 2 second jumps, a capture panel on Clips, Next and Previous clip, editor keys and the wheel, the size beside the clip count, bitrate and verdict chips, the Size Limit info button, Bitrate in Details, Use Default Folder, titles inside Settings tabs, On or Muted beside Audio, Use Recommended Settings, the filter's Apply and All, a facts tooltip on cards, skimming a card with the pointer, a glow behind the player alone, Reset Crop, captions and speech search, the Discord Plan row, the Exported panel, Fit for Discord, Delete Originals When Cutting, Kept Originals, Export Time, a Quality setting, Copy Export on cards, Search Sources, the Frame Rate detail row, a Name field in Details, a Rename button beside the editor's name, Today or Yesterday inside a date, a Default item in a select, anything in the tray menu beyond Open LetsClip and Exit.

**Not wanted:** multi select, favourites, looping the selection, Shift keeping the crop's shape, a second exports folder button, a lasting mark on new cards, a header Copy File, a header over the editor, a level over the picture.

**Kept:** the hover preview with sound, Sort Clips, facts under Details in a card's menu, the folder's space, automatic healing, group headers with counts, the source chip, step arrows on Start and End, Recently Deleted, the crop's side grips, Duplicate, a question before Restore All and Clear. Saving a cut or crop asks nothing and offers Undo.

## How It Works

### Capture

- Recording has no switch: `CaptureController` starts it at launch and after an unlock, wake or display return; only Exit ends it. Screens say Recording, never Buffering, Starting or Stopping.
- Every ask runs `CaptureController.StepAsync` alone under one semaphore and restarts only when the wanted `CaptureOptions` differ. Settings reach capture 2 s after the last change, since a restart clears the replay.
- A failure retries after 2, 5, 15, 30 s, then each minute, and shows after four quiet ones, or at once for what only the person can fix (`CaptureBlockedException`).
- Holds (locked, asleep, display off, exiting) clear the history. Any other end keeps the replay for its length plus 15 s (`KeptReplay`) as its own clip, so one press can give two; nothing splices across sessions.
- Video and audio are two FFmpeg processes, since one let a lagging audio pipe hold video to 6 FPS. Children are opted out of power throttling.
- Segments are one second MPEG-TS files through named pipes, read by blocking threads into native memory, never the thread pool or the .NET heap.
- Monitor frames are timed by count (`setpts`), since `ddagrab` stamps double up under load; window frames keep their stamps.
- The encoder is the first that encodes test frames (`VideoEncoders.WorksAsync`), the recorded monitor's card first, x264 last with 4 threads. One second GOP, no B frames, BT.709, H.264 only. Forced keyframes count from the last one (`prev_forced_t`). AMF runs without preanalysis, gets two starts, and `UpgradeAsync` moves back to a better encoder by itself.
- Windows are sized by `gfxcapture`'s patched Lanczos and converted on the GPU (`scale_d3d11`); a monitor only upright at its own size (`ConvertsOnGpu`), else on the CPU. A failed GPU start falls back silently.
- Games Only records the game's window, never the desktop. Games come from the launchers' libraries, `Games` folders, what Windows saw run and added apps; a launcher is never the game, and a game outranks an added app.
- The window is the largest visible, uncloaked, unowned one, never `MainWindowHandle`. A refused window is skipped 30 s; refused twice is a lasting error naming the game. A different listed game filling a monitor for two checks takes over, as a starting game does from an added app, never during Record or a save. A recorded app hidden for two looks gives way to a shown one.
- A switched off game stays listed in `RemovedGames`. The red Remove shows only for an exe added by hand. An exe under the Windows folder is never offered or added.
- With two listed apps open the recorded one stays and the other is said to wait (`GameWatcher.PassedOver`). An unknown app filling a monitor is offered once ever (`OfferedApps`, `MayBeGame`).
- Refresh rates come from `QueryDisplayConfig`, rounded. A stall is 20 s without a segment. Idle wakes nothing.

### Sound

- Parts travel to FFmpeg in a fake `5.0` or `7.1` layout, each volume on a channel of its own, so a change applies within 40 ms without a restart. A clip holds the mix first, then Game, Microphone and Voice Chat.
- Process loopback covers a process and its direct children only. `SoundPlan` places recorders so every sounding process below the game or a voice app is heard exactly once, and `AudioMixer.FollowProcesses` looks again every 2 s. A second recorder of one process nearly cancels the first. Steam is no voice app.
- A process Windows meters as playing but heard silent gets a new recorder, then the status says `Game Audio Not Heard` (`AudioSource.CompareWithWindows`), never for voice chat.
- The pipe is 32 bit float; only the mix, voice chat and a microphone above 100% end in a limiter. Audio threads run in Windows' `Audio` class and logs go out on NLog's own thread.
- The microphone opens raw where offered (`WithRawWhereOffered`): Windows' processing cost 21% of a core on the work laptop. Echo cancelling goes with it.
- The chime mutes the loopback while it plays, and an idle output is woken with half a second of silence.
- `VoiceTrigger` listens on the picked microphone only while recording, recorded or not, and nothing leaves the PC. The phrase's spellings and sound-alikes (`~` names) are in `Voice/keywords.txt`: 86% heard clean, one false save in 3 hours of talk, 1.7% of a core. A higher threshold or gain only lost phrases. Files load by bare name from their own folder.
- A game clip with a silent game track says so once per game and run (`Tray.WarnIfBrokenAsync`).
- Noise Cancellation is one measured chain (`CaptureSession.VoiceCleaning`): the gate does the work, `speechnorm` ends it, voice chat skips `speechnorm`. `adeclick`, `anlmdn` and `arnndn` crash FFmpeg 9.0.2. Measure any change first.

### Saves And Record

- A save ends two seconds after the press and keeps exactly its replay length. It writes a hidden `.LetsClip-<guid>.mp4`, renamed only once FFmpeg reports its end; a leftover is ignored, never deleted. `CacheFolders.Delete` deletes only segment files in a GUID folder under the cache.
- A still window sends no pictures, so a segment lasts until the next one begins (`SegmentCache`) and the last picture before the start goes onto the clip's first frame (`FFmpeg.HeldPicture`, in cuts and copies through `CopyRangeAsync`): players drop a picture that starts before the edit list. Without both, such a clip came out short or opened black.
- Free space counts only what spills; a save checks its size plus 50 MB on the clips drive.
- Record Until Stopped sits in Save's arrow menu, which then holds Stop and Save. It pins its segments, and a restart, update, Exit, shutdown or sign out saves it first. A press during a start waits up to 15 s (`StartRecordingAsync`). Encoder upgrades and background updates wait for it, and it stops before the drive fills.
- Shutdown during a save answers no with `Saving the recording`, saves, then exits (`Tray.EndSession`), through a plain message window (`WindowMessages`), since WPF's `SessionEnding` alone was not enough.

### Editor

- Trim points are frame starts from the packet listing; Set End Here takes the next frame's start, and the player seeks half a millisecond inside each edge.
- A lossless cut is `-ss` before `-i` with `-c copy`, the pre-roll hidden by the MP4 edit list, starting 1 ms early (`TrimRange.EdgeMargin`), no `-shortest`, the last frame capped with `setts`. A part from the very start has no `-ss` (`FFmpeg.PartOf`), which would jump to the first picture and lose the sound before it, and a length counts from 0 even where the picture starts later (`MediaProbe`). Encodes read with `-noaccurate_seek` and filters that keep the frame on screen (`KeptFilters`, `ShownSince`), or a still window's cut had no picture.
- Every save over a clip is one `File.Replace` once the probed length matches (`SaveOverAsync`), its details written in one step before the old file leaves (`ReplaceClipAsync`). A crop always encodes at the clip's own bits per pixel (`ReencodeAsync`, `RunRemadeAsync`).
- A cut out part (`GapStart`, `GapEnd`) always encodes, with simple filters, since `filter_complex` loses track names (`RunWithoutGapAsync`).
- The name is locked while the clip downloads, saves, exports, uploads or renames its link (`CanRename`), and an exporting clip cannot change (`Changeable`).
- Every visit starts anew (`StartPicks`): whole clip, nothing picked, only the preview's volume remembered. Each clip gets its own `_lifetime` and keyed `ExportPanel`.
- One filled button does everything left (`ExportPanel.NextText`): Save, Upload, Send, less what is done or not possible; when nothing is left it copies the link or file. Shorter steps sit in the More menu beside it (`SharingSteps`, `FileSteps`). With anything changed every step saves first, and leaving the editor never drops what follows (`PassOnSavedAsync`).
- A clip over Longest Cloud Clip shows `Over 30s Limit`, which opens the setting (`CloudUpload.LimitUnder`).
- Undo gives back the file that save replaced (`UndoSaveAsync`); Restore Original gives the first recording. The one question left is for a cloud copy about to be replaced.
- The editor has no header: Back and the name stand over Details, which takes the width the clip leaves, up to half the page.
- Resting on a card for 250 ms reads the clip ahead (`ClipLibrary.PrepareAsync`), so the editor opens whole; pressed at once it starts from what the list knows (`Listed`). `ShareAsync` makes each picture once.
- The window takes the clip's colours from one blurred 160 x 90 canvas, half grey (`letsClip.tint`), never a live blur.

### Clips And Page Scripts

- Cards: 10 px round the picture, source and length on it, name, then time. A clip within 12% of 16 by 9 fills the card (`FillsCard`).
- `Shared.js` holds what the app and the website share (the hover preview, the level of every player, `tint`) and loads before `AppShell.js` and `Editor.js`, which add to its `window.letsClip`. It must run without them.
- The preview starts 250 ms after the pointer itself moves onto a card and plays once at the level `letsClip.setVolume` got last, muted where a browser refuses sound. Leaving hushes it over its fade, and opening a clip ends a playing or waiting one first (`letsClip.leave`), so two sounds never play at once and no file loads twice. The volume button is drawn on a card's first hover, replaces the length chip while it plays, never ends the preview, and a slide on it never drags the card.
- Pages blend with a view transition of the whole document (`MainLayout.TurnPageAsync`, `letsClip.turn`); a press ends the blend and is passed on.
- A picture flies between its card and the player (`lift`, `land`): one canvas in the top layer, started only once the next page is drawn, hidden targets (`data-landing`), its frame dissolving into what it lands on, anchored (`--landing`) so it follows a scroll, masked under the app bar and title. It has its own `view-transition-name`, or the blend shows it twice. `lift` is never awaited.
- The thumbnail is `:scope > img` of `.clip-thumb`, since the source chip holds an image too.
- A newly recorded clip slides in and glows once (`IsArriving`).
- Group titles are sticky positioning and `scroll-state` alone, opaque only while stuck, with their shadow and cover as elements of their own (`Clips.css`).
- Cards carry a `view-transition-name` only up to 120 drawn; changes animate inside `.page-scroll`, since a document wide transition swallows clicks.
- No card render touches the disk. A card redraws only when `Shown` changes (`ShouldRender`), so anything it shows belongs in that tuple; its menu is built on the first press.
- A card's and the editor's menu is one `ClipMenu` ordered by `ClipMenu.Place`; a new item gets its place there. It closes before its step runs.
- A name is typed where it stands (`ClipName`): Enter or leaving saves, Escape keeps the old one, empty gives the default back.
- Search ignores capitals and accents (`Formatter.Finds`); a typed time may be `90`, `1m30s` or `1:30`.
- An unreadable video shows as an amber chip, never a card. A deleted clip waits for its Undo snackbar (`RequireInteraction = false`, or it never closes); Exit and Recently Deleted finish pending deletes first.

### Export And Discord

- Copy File is what was recorded without loss; only a crop, a sound pick, the sound alone or a needed Discord fit encodes. The sweep of leftover exports bins only dated names that no details name and no clip matches, since a person may keep videos in a folder called Exports: never widen it.
- A Discord fit is HEVC (`hvc1`) on the graphics card, then H.264, then x264 two pass, stepping down resolution and rate (`SizeBudget`); never Too Long while anything smaller fits. No AV1.
- AMF exports stay `-quality quality -rc vbr_peak`. A pass ends only after 15 s without progress. Frames are thinned with `fps=<rate>:round=up`.
- Sound alone is Ogg Opus. A re-encoded sound is evened toward -14 LUFS.
- Upload tries the selection as it is (up to 100 MB as a trial), then the size the channel took (`DiscordLimit`), then 20 MB. With a current cloud copy Discord gets the link alone.
- Shown sizes and the encoder share `ClipExporter.WeighEncode`.

### Cloud

- Both sign ins share one loopback page (`BrowserSignIn`, PKCE, no secret), on `127.0.0.1` ports 47611 to 47613 as registered. Discord's public application is `1581473135918588007`; Disconnect deletes its webhook once Undo is gone. Discord tells the server's name, never the channel's.
- The cloud is the owner's alone (single tenant), its row hidden until someone signed in on that install. Account `poolfullofmilk`, container `clips`, public blobs under random 96 bit names, `x-ms-version` 2021-08-06 so ranges answer 206. Pictures and clips are immutable, pages `no-cache`.
- An upload up to Longest Cloud Clip moves the clip there: the file goes to the Recycle Bin, the details stay as a card. A later cut marks it behind (`IsCloudBehind`) and the next upload replaces it under a new link. Removed from the PC while behind, its details go to the bin too and the next sync lists the cloud's own version (`CloudCardLost`).
- A sync removes cards only from a listing read whole and a link that answers 404; ask before letting it remove more. Blob metadata is outside input (`textContent` only). Names not yet sent wait as `CloudRenamed`.
- Only a refused key signs out; anything else is passing trouble. Signed out keeps `CloudUser` without `CloudToken`.
- Disconnect leaves storage alone and nothing on the PC (`DisconnectCloudAsync`, `DropCloud`); connecting again gives links back (`TwinOf`).
- A link is written to `cloud-leftovers.txt` before its first byte and leaves once the details hold it; the next sync removes what stays. A removal deletes the video first, the page last. A clip leaves the cloud through `ClipLibrary.LeaveCloud`.
- A clip's blobs all start with its link: `.mp4`, `.small.mp4` (over 25 MB, since Discord draws no card for a big `og:video`), `.jpg`, `.strip40.jpg`, `.sound.txt`, `.icon.png` (its game's icon, `ClipLibrary.IconOf`), `.json` (oEmbed) and the page itself. A new kind goes into `SharedSuffixes` or `RemoveAsync`, or a removal leaves it behind.
- The page is written together with its details, as metadata for the listing and as `<meta name="clip">` for itself. While a cut clip's cloud copy is behind, its page keeps that copy's length and size and takes only a new name (`CloudPageOf`).
- Some networks slow each connection, so downloads run 32 parts (`DownloadParts`) and a stalled preview or player plays a fetched copy (`StreamCopies`).
- Links stay on `blob.core.windows.net`, since a custom domain needs a paid front.

### Website

- `Integration/Site` (`Site.html`, `Site.js`, `Site.css`, `TouchIcon.png`) and `CloudUpload.Site.cs`, which packs them with MudBlazor's, the shared look's and the app's own stylesheets, the theme, the fonts, the icons named in the markup, `Look.js` and `Shared.js` into `site.css` and `site.js`. A sync writes them when `GalleryVersion` was raised, `gallery` last, and every clip's page when `PageVersion` was. Any change to one of those files raises `GalleryVersion`, one to `PageOf` or `Shell` raises `PageVersion`.
- It looks and behaves like the app, the owner's order of 19 December 2026. `gallery` is the Clips page for who signed in (PKCE, keys in `localStorage`): sort, filter, search, the hover preview with its volume, and a card's menu with Copy Link, Download and the facts. A shared link is his pick Big Picture: the clip as large as fits, name, game and date on one line under it, Download, and Get LetsClip top right. No timeline, no Details. Signed in, the same page has Copy Link and the way back.
- On a phone Copy Link is Share, and no preview plays.
- Text from names and metadata reaches the page through `textContent` alone.
- A clip's page is a bare `<video controls>` until the script takes over, so it plays without the script or the stylesheet.
- A browser refuses sound before the first press on the page: the first preview is silent and its button says Unmute.
- Menus and tooltips are native popovers with CSS anchors. They carry `mud-popover-open` all the time, since MudBlazor takes the pointer away without it. A press outside an open menu only closes it, also on a phone.
- `.page-scroll` has `view-transition-scope: none` there, or the picture does not fly between card and player.
- `.no-filter` blurs the backdrop by CSS where a canvas cannot (Safari).

### Updates

- The shared updater runs in the tray with 3 minute waits (`Docs/Release.md`). A background update needs 10 minutes hidden with nothing running (`Tray.InstallWhenIdleAsync`), never during Record; Update Now stops and saves Record and waits for all work (`CaptureHolds.Exiting`).

## Looks Wrong But Is Not

- A clip holds up to a second of hidden pre-roll, so a short selection's Size reads high and a still window's video can end before its audio.
- A CPU route window capture opens a second, unused D3D11 device (`d3d11va=spare`): sharing one crashed AMD's driver. About 2300 handles is normal.
- The reader skips standard error lines not starting with `[`. FFmpeg pipes are closed by hand (`FFmpeg.Release`), since .NET leaks them.
- `ExtendedLimits` and `AdapterDescription` lay out only the fields read, x64 only.
- The preview plays with sound while recording, so All Audio records it. `applySound` sets `muted` itself, since the attribute never mutes an element Blazor adds.
- The probe reads the nominal rate, so a 32 FPS game reads 60.
- Save Crop takes seconds, Save Cut is instant. Restore Original hides while a cloud copy exists.
- The filter binds a copy (`_draft`), or boxes flick back during the transition.
- Thumbnails use `-noaccurate_seek` without `-skip_frame nokey`, which left short cuts bare.
- The player's address is set once per load (`VideoUrl`), since a changed `src` starts over; a reload goes on where it was (`left` in `Editor.js`).
- The player is `object-fit: cover` with no background, or a hairline shows; its frame loop runs only while playing or seeking.
- The trim frame is padding and a spread on `--device-pixel`, never borders; `--grabber` is nearly the panel's grey on purpose.
- No `scroll-timeline` or `animation-timeline`: one stalled trackpads.
- Shrink Clips skips clips under 4 Mbps and cloud copies. A file the Recycle Bin cannot hold is deleted for good without a dialog, the owner's pick.
- A cloud card can vanish by itself, and a `(2)` card met a name already taken.
- The hidden page suspends after 1 s and is released after 10 minutes. Never set WebView2's memory target to Low.
- `--autoplay-policy=no-user-gesture-required` stays: previews play with sound without a press, and changed flags refuse a profile still in use.
- With no microphone or output the switch stays on, Automatic records silence and connects when a device appears.
- Undo after Disconnect never replaces a sign in made meanwhile; Connect and Restore ignore a second click within 600 ms.
- A webhook Discord calls gone is cleared while the channel name stays: Link Stopped Working (`DiscordPost.Gone`).
- A `MudButton` in a menu's `ActivatorContent` opens it itself (`ToggleMenuAsync`).
- `settings.json` differs on every save, since DPAPI bytes are new each time.
- `Microsoft.Web.WebView2` and `System.Numerics.Tensors` are referenced only to lift transitive versions. The manifest declares `maxversiontested` 10.0.26300.0.

## Every Round

1. `git pull`, since the owner edits the README on GitHub.
2. Build, then `powershell -File ~/.claude/scripts/Check.ps1`, then remove what the round left needless.
3. Test once, on the final code, only where the change reaches (`Docs/Verify.md`). Never call something done that was not seen working.
4. Update the docs: rules, without date or story.
5. Release only once the owner said publish (`Docs/Release.md`).

Close any LetsClip through its signal (`LetsClip.Exit`) or the tray, never `Stop-Process`, which can leave AMF stuck.

## Work Laptop

- Laptop work goes to `master` only when its commit is by `poolfullofmilk` and signed with the `Work Laptop Signing` key (`git log --format=%G?` reads `G`). Otherwise it goes to `temp` with a `HANDOFF.md`: on the gaming PC read it whole, squash it onto `master`, run what it lists, then delete both.
- `~/.claude/scripts` does not exist there. Tests run on `\\.\DISPLAY1`, 1920 x 1080 at 125%. A missing SDK goes into a user folder with `dotnet-install.ps1` and `DOTNET_ROOT`.
