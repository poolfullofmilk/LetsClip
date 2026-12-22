# LetsClip

An instant replay recorder for Windows 11, a lightweight Medal.tv: a WPF window hosting a MudBlazor `BlazorWebView`, living in the tray. It holds the last 30 s to 30 min of a monitor, game or added app in memory, with game and voice chat sound and a cleaned microphone on tracks of their own beside the mix. A hotkey or saying "clip that" saves an MP4 ending two seconds after the press; Record keeps everything until Stop. Clips groups, searches and manages; the editor cuts to the frame, cuts out a part and crops. Clips upload to Discord (fitted under 20 MB) or the owner's Azure storage. Self installing, updated from signed releases, its own slim FFmpeg as child processes, no database.

| Project | Holds |
|---|---|
| `LetsClip.Data` (`net11.0`) | `Helpers` (`AppInfo`, `Formatter`, `ClipNames`, `SizeBudget`, `TrimRange`, `Hotkey`, `FilePaths`, `AudioTracks`, most with a Debug self test), `ViewModels`, `Enums` |
| `LetsClip.Services` (`net11.0-windows`) | `Capture` (`CaptureController` is the one entry point; `ReplayRecorder`, `CaptureSession`, `Segment*`, `AudioMixer`, `NoiseCleaner`, `SoundPlan`, `ClipSaver`, `MonitorCatalog`, `AudioDevices`, `MicrophoneMeter`, `VoiceTrigger`), `Games`, `Integration` (Discord, cloud, sign in, the website in `Site`), `Media` (`FFmpeg`, `MediaProbe`, `VideoEncoders`, `ClipLibrary.*`, `ClipExporter`, `ExportRunner`), `Storage` (`UserSettings`) |
| `LetsClip.Desktop` (`net11.0-windows`) | `App`, `MainWindow`, `Tray`, `Interop`, `Components` (pages `Clips`, `ClipEditor`, `Settings`; `Shared` by purpose), `wwwroot`, `FFmpeg` (scripts, patches, fetched binaries), `Voice` (the keyword model and RNNoise, in git) |
| `LetsShared.Look`, `LetsShared.Desktop` | Copies pinned by `LetsShared.pin`, never edited here: change and commit LetsShared, then `powershell -File ..\LetsShared\Sync.ps1 -App .` |

Other docs: `Docs/Verify.md` (sandbox, tests, baselines), `Docs/Release.md` (publishing, signing, install, updates, screenshots), `LetsClip.Desktop/FFmpeg/README.md` (the build and what to rerun on an update).

**No comments anywhere in the code** (the owner, 18 December 2026): no C#, Razor, CSS, JavaScript, XAML, project or script comment, which overrides the comment rules of the global file. A reason worth keeping goes into this file or its area's rule file. The reasons once held in comments are at `git show 59d2c2d:<file>`, the longer text of this file with its measurements at `59d2c2d:CLAUDE.md`, and the older history at `278989f:Docs/History.md` (also `Capture.md`, `Export.md`, `Layout.md`, `Behaviour.md`, `Recovery.md`). Search those before changing a behaviour that looks odd.

Licence: MIT. FFmpeg stays GPL v2 or later as a separate program, the keyword model and sherpa-onnx Apache 2.0, RNNoise BSD 3-Clause; `THIRD-PARTY-NOTICES.txt` stays whole.

## Build, Run And Publish

```
powershell -ExecutionPolicy Bypass -File LetsClip.Desktop/FFmpeg/Get-FFmpeg.ps1
dotnet build LetsClip.slnx
dotnet run --project LetsClip.Desktop
dotnet publish LetsClip.Desktop -c Release -p:BaseOutputPath=<scratch folder>\
```

- Fetch FFmpeg after cloning and whenever its pin moves; `RequireFFmpeg` stops a build without it. A worktree needs the binaries copied in.
- A Release is one self contained ReadyToRun exe of about 112 MB, unpacked once under `%Temp%\.net\LetsClip`. Keep `PublishReadyToRunComposite` off: a composite is one big unsigned file that Defender rescans for 20 to 42 s.
- Publish to a scratch `BaseOutputPath`, since a running exe locks `bin\Release`, and from the release commit, since What Changed compares from `AppInfo.Commit`.
- Razor errors in unchanged files in Release alone: `dotnet build-server shutdown`.

## Where Data Lives

| What | Where |
|---|---|
| Settings | `%AppData%\LetsClip\settings.json`, written about 300 ms after a change through a flushed temporary file and a rename, at once before Exit, an update and after Reset; a write that failed goes along with the next. Unreadable: kept as `.damaged`. Still locked: defaults, saving off for that run. The webhook and cloud token are DPAPI encrypted (`dpapi:`) |
| Clip details | `<clips folder>\.Details\<file name>.json`, matched by name and size; a clip renamed in Explorer adopts them by size and write time within 2 s (`ClipLibrary.Adopt`) |
| Clips | `Videos\LetsClip` or the picked folder, `<source> yyyy-MM-dd HH-mm-ss.mp4` or the given name. Changing the folder switches first, so new clips land there at once, then moves everything in two passes round the saves still running (`MoveClipsAsync`). A sync, Exit and shutdown wait for it, and what a cut off move, a gone drive or a file in use left behind follows at the next start with its details and copy (`MovingFrom`) |
| A gone clips folder | Saves land in `Videos\LetsClip` meanwhile (`ShownFolder`, `IsFallback`), with a chip in the app bar and Settings. Once it is back, or at the next start, only what was saved meanwhile goes home (`ClipMetadata.Away`, `BringHomeAsync`) |
| Exports | `<clips folder>\Exports`, one per clip; a new one sends the last to the Recycle Bin |
| A saved cut's original | `<clips folder>\.Originals` for `File.Replace`, then the Recycle Bin for Restore Original. A clip a crash left only there comes back at the next start (`ReturnSetAside`), and nothing is swept until it could |
| Deleted clips | The Recycle Bin. Recently Deleted reads its `$I` records and moves the `$R` file home. Its Clear deletes for good only the listed clips, their details, the original each of those details names and every recycled copy from `Exports` with a dated or a clip's name (`ClipLibrary.ClearDeleted`); anything else in the bin stays |
| Replay | Native memory up to 1.25 GB or a sixteenth of the PC's (`SegmentMemory.Budget`), then `%LocalAppData%\LetsClip\Cache\<guid>` |
| Thumbnails, strips, waveforms, game icons and their list (`game-icons.tsv`), cloud copies, the sound tracks of a clip whose Audio was changed (`.track1.mp4`, gone at a start an hour later) | `%LocalAppData%\LetsClip\Thumbnails`, named by path, size and write time |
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
- An existing install keeps its choices. A new default reaches it only when he asks, through a one-off migration that goes once its release is past.
- Reset acts at once and offers Undo. It keeps the clips folder, games, Discord, the cloud and what pages remember (`UserSettings.WithChoicesOf`), so a new setting resets by itself.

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
- The app icon is Viewfinder: four black corners round a black ring with a `#666666` lens, on the light `#DBDBDB` tile LetsWatch and LetsTesla have too (corner 60 of 256), two thirds of it up to 48 px and half above, each size drawn for itself on whole pixels. `Tray.cs` recolours by the tile's grey and the black (`TileGrey`, `GlyphGrey`), so change them together.
- A game's icon shows through `GameIcon` (an exe's path, a game's name) or `SourceIcon` (a clip's source) everywhere: the games list, the filter, a card's chip and the editor. It is the one Discord shows, his pick, from its public list of games read once a week (`GameIcons`), found by the exe's path and then by name, so a game no longer installed has one too.
- `GameTile` puts every icon on one rounded tile: a full square fills it, its own frame cut away (Sons Of The Forest's red one), and a loose shape sits on a dark tone of its own colour. An app, or a game the list lacks, gets its exe's own icon on that tile, also while there is no connection. Icons are made off the page thread and again once the exe or the list changed, looked at whenever the window or the games list opens and a clip is saved (`GameIcon.Renew`).

**Pages**
- The Clips header holds only Search, Sort Clips and Filter by Source.
- Settings has the tabs Recording, Saving, Sharing and Audio in one centred column of at most 960 px. Fix chips open `Settings.SavingRoute` and `SharingRoute`, which are tab numbers.
- Every volume is `VolumeButton`: a press mutes and gives the level back, a slider above it in steps of 10 shows the level, and a slide to zero mutes, so the next press gives back the level it had. `PlayerVolume` is the one for playback, in the editor and on a playing card, sharing one saved level (`PlayerVolume`, `PlayerMuted`).
- The Storage row shows LetsClip (clips and copies), Used (the whole drive, LetsClip included) and Free over one bar, with Recently Deleted (Restore, Restore All, Clear) left of it and Shrink Clips only while a clip can be shrunk.
- Games and Apps lists by name. An exe added with Browse scrolls into view in its list, never typed into the search.
- Closing the window hides it to the tray without a question; only the tray's Exit ends LetsClip, once a recording, a cut or a crop being saved is whole and a folder move is through, which a pill then says.
- Every notice outside the window is one `OverlayNotice` pill: never a Windows notification, never clickable, top middle of what is recorded, only with nothing recorded on the monitor in use (`Tray.Notify`). A save's pill and chime start together. Notifications gates only a save and the game being recorded; problems always show.
- Never touch hotkeys: no mouse buttons, screenshot key or second save key. A press during a save does nothing, one within 2 s of the last is ignored. A key another app holds is asked for again every 15 s (`RetryHotkey`).

**Removed, never to return:** 2 second jumps, a capture panel on Clips, Next and Previous clip, editor keys and the wheel, the size beside the clip count, bitrate and verdict chips, the Size Limit info button, Bitrate in Details, Use Default Folder, titles inside Settings tabs, On or Muted beside Audio, Use Recommended Settings, the filter's Apply and All, a facts tooltip on cards, skimming a card with the pointer, a glow behind the player alone, Reset Crop, captions and speech search, the Discord Plan row, the Exported panel, Fit for Discord, Delete Originals When Cutting, Kept Originals, Export Time, a Quality setting, Copy Export on cards, Search Sources, the Frame Rate detail row, a Name field in Details, a Rename button beside the editor's name, Today or Yesterday inside a date, a Default item in a select, anything in the tray menu beyond Open LetsClip and Exit.

**Not wanted:** multi select, favourites, looping the selection, Shift keeping the crop's shape, a second exports folder button, a lasting mark on new cards, a header Copy File, a header over the editor, a level over the picture.

**Kept:** the hover preview with sound, Sort Clips, facts under Details in a card's menu, the folder's space, automatic healing, group headers with counts, the source chip, step arrows on Start and End, Recently Deleted, the crop's side grips, Duplicate, a question before Restore All and Clear. Saving a cut or crop asks nothing and offers Undo.

## How It Works

Each area's rules live in `.claude/rules/` and load with the files they are about: `capture.md`, `sound.md`, `saves.md`, `editor.md`, `clips-page.md`, `export-discord.md`, `cloud.md`, `website.md`, `updates.md`. Read an area's file whole before changing the area, and keep it true.

## Looks Wrong But Is Not

- The hidden page suspends after 1 s and is released after 10 minutes. Never set WebView2's memory target to Low.
- WebView2 keeps a mapped folder until the next page load, so another clips folder reloads the page once, at the next page change (`MainWindow._reloads`).
- `--autoplay-policy=no-user-gesture-required` stays: previews play with sound without a press, and changed flags refuse a profile still in use.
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
