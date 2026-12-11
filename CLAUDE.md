# LetsClip

An instant replay recorder for Windows 11, a lightweight Medal.tv in the owner's words: a WPF window hosting a MudBlazor `BlazorWebView`, laid out like `SoTF.Editor`, with `WiFiWatch`'s tray and startup registration. It starts with Windows in the tray and keeps the last 30 seconds to 30 minutes of a monitor, game or added app in memory, with system or game and voice app sound and a cleaned microphone on tracks of their own beside the mix. A hotkey saves it as an MP4 ending two seconds after the press; Record keeps everything until Stop. The Clips page groups, searches and manages clips; the editor trims to the frame over the waveform, crops and saves cuts losslessly. Clips upload to a Discord channel (fitted under 20 MB as HEVC when needed) or to the owner's own cloud behind a link Discord embeds. It installs itself as `LetsClip.exe`, updates from signed releases and runs its own slim FFmpeg build. `Docs` holds how each part works.

| Project | Holds |
|---|---|
| `LetsClip.Data` (`net11.0`) | `Helpers` (`AppInfo`, `Formatter`, `ClipNames`, `SizeBudget`, `TrimRange`, `Hotkey`, `FilePaths` (`ShownPath`), `AudioTracks`, each with a Debug self test; `ProcessStarts` keeps WebView2's variables out of every process started), `ViewModels` (`CropBox` with a self test, `DeletedClip`, `SoundMix`, `SoundPick`), `Enums` |
| `LetsClip.Services` (`net11.0-windows`) | `Capture` (`ReplayRecorder` with `.Recovery.cs` and `.Saving.cs`, `CaptureSession`, `SegmentProcess`, `SegmentBuffer`, `SegmentMemory`, `SegmentCache`, `AudioMixer` with `.AudioSource.cs`, `ClipSaver`, `MonitorCatalog`, `AudioDevices`, `MicrophoneMeter`, `CacheFolders`, `CaptureController` the app's one entry point), `Games` (`GameScanner`, `GameWatcher`), `Integration` (`StartupRegistration`, `Updater` with `.Install.cs` and `.Uninstall.cs`, `ProblemReport`, `DiscordPost`, `CloudUpload` with `Gallery.html`), `Media` (`FFmpeg`, `MediaProbe`, `VideoEncoders`, `ClipLibrary` in eight files (listing, `Moves`, `Cuts`, `Pictures`, `Details`, `Shrinks`, `Cloud` the sync, `Deleted` the Recycle Bin), `ClipExporter` with `.Running.cs` and `.Encoding.cs`, `ExportRunner`), `Storage` (`UserSettings`) |
| `LetsClip.Desktop` (`net11.0-windows`) | `App`, `MainWindow` (the page host), `Tray` (owns `WindowMessages` and `Notify`), `Interop` (`DesktopShell`, `MonitorOverlay`, `OverlayNotice`, `WindowMessages`, `TrayMenu`, `SaveChime`, `PageScript`), `Components` (`MainLayout` on the shared `AppShell` and `MoreMenu`, `ClipEditor` with `.Timeline.cs` and `.Files.cs`, `Settings` (`SavingRoute`), `ClipCard`, `ChangedValue`, `ProblemChip`, `RecordButton`, `GameSettingsButton`, `NoClips`, `DeletedClips`, `ProgressRow`, `FormPopover`, `EditGamesButton`, `DiscordChannel`, `AccountChip`, `CloudAccount`, `DiskChip` (`IsAlmostFull`), `ShrinkDialog`, `VolumeRow`, `SearchField`), `CostColors`, `wwwroot` (`CSS/LetsClip.css` after the shared `Look.css`, then `Clips.css`, `Editor.css`; `JS/Page.js` after `Look.js`, `AppShell.js`, `Editor.js`), `FFmpeg` (`Build-FFmpeg.ps1` with its `.patch` files, `Get-FFmpeg.ps1`) |
| `LetsShared.Look` (`net10.0`) | A copy of the shared look (`AppTheme`, small components such as `HeaderAction`, `ConfirmDialog` and `SegmentedButtonGroup`, `Look.css`, `Look.js`, served under `_content/LetsShared.Look`) from the private `poolfullofmilk/LetsShared`, pinned by `LetsShared.pin`. Never edited here: change it in LetsShared, commit there, then `LetsShared\Sync.ps1 -App <this folder>` |
| `LetsShared.Desktop` (`net11.0-windows`) | The same for the desktop shell, referenced by Desktop and Services: `WindowBounds`, `Interop` (`PageWebView`, `WindowCaptionTheme`, `WindowPlacement`, `Explorer`), `Components` (`AppShell` with `SelfHealingBoundary`, `MoreMenu` ending in Open Logs Folder and About, `AboutDialog`, `UpdateDialog`). `Directory.Build.props` embeds the shared projects' symbols and keeps `bin` and `obj` out of every project's items, else a publish to another output path takes an old build's files |

Packages: MudBlazor 9.14.0, `Microsoft.AspNetCore.Components.WebView.Wpf` 11.0.10, `Microsoft.Web.WebView2` 1.0.4370.26, NAudio.Wasapi 3.3.0, NLog 6.2.2, `System.Numerics.Tensors` 11.0.0 (WebView2 and Tensors only lift transitive versions; the owner keeps everything newest and none vulnerable). .NET 11, Windows 11 alone (`windows10.0.22000`). FFmpeg 9.0.2 runs as child processes: LetsClip's own slim GPL build, hosted as `ffmpeg.zip` of the pre-release tagged `ffmpeg` and pinned by SHA-256 in `Get-FFmpeg.ps1` (`Docs/FFmpeg.md`). No database.

Licence: MIT (`LICENSE.txt`, the README's last bullet, the top of `THIRD-PARTY-NOTICES.txt`). The FFmpeg build stays GPL v2 or later as a separate program and `scale_d3d11.patch` under FFmpeg's licence; their notice and source in `THIRD-PARTY-NOTICES.txt` stay whole.

## Read The Project Memory

"Read the project memory" (or catch up) means this, and every round starts with it before anything is touched:

1. This file, whole.
2. Every file in `Docs` but `History.md`, whole. They bind like this file.
3. The auto memory: `MEMORY.md` in the main checkout's memory folder under `~/.claude/projects` and every file it lists (a worktree has its own folder, which is not this one).
4. `Docs/History.md` is searched, never read whole: before changing a behaviour, search it for what the change touches (a class, a setting, a word on screen) for why it is so and what was measured.

The shared rules in `~/.claude/CLAUDE.md` bind on top; this file wins where the two differ.

| File | Holds |
|---|---|
| `Docs/Capture.md` | Automatic recording, capture, the replay in memory, timing, audio, saves |
| `Docs/Export.md` | Fits for Discord, lossless cuts, trim points, exports, uploads |
| `Docs/Layout.md` | Text and layout rules, colours, radii, shadows, every owner pick about looks |
| `Docs/Behaviour.md` | What looks wrong but is not, and why |
| `Docs/Recovery.md` | Every failure, how it heals and what the person sees, reliability research |
| `Docs/Release.md` | Publish notes, screenshots and the demo, updates and installs |
| `Docs/FFmpeg.md` | Building LetsClip's FFmpeg, what to run again on every FFmpeg update |
| `Docs/Verify.md` | The sandbox, the standard test pass, the tools and baseline costs |
| `Docs/History.md` | Every dated round, newest first: the owner's picks and what they replaced, measurements, what was skipped |

## Every Round, Start To Release

Do every step, in order, every round, without being reminded. Measure rather than eyeball, look at every screen the round touched, and never call something done that was not seen working.

1. `git pull` first, since the owner edits the README on GitHub.
2. Read every file the change touches and its callers before editing. A problem the owner points out once is a pattern: fix the same control, wording, spacing or shadow everywhere in the same round.
3. Build with `dotnet build LetsClip.slnx`: zero errors, zero warnings. Stop a running sandbox first, it locks `bin`.
4. Run every check: `dotnet format analyzers` and `dotnet format style` with `--verify-no-changes --severity info` on each of the three projects, `csharpier format .` then `csharpier check .`, `powershell -File ~/.claude/scripts/RazorStyle.ps1`, `git ls-files --eol` showing no `w/lf` and no `w/-text`, the comment length check over the C# and the CSS and JS under `wwwroot`, and the Title Case scan (`Docs/Verify.md`). A `sed` line ending fix leaves a lone CR at the end of a file without a final newline (`w/-text`): trim that byte.
5. Run a ponytail ultra audit over what the round touched or grew (dead parameters and fields, single use wrappers, markup repeated where one shared component belongs, settings nobody needs), apply it and say what was cut.
6. Run the sandbox and the standard test pass (`Docs/Verify.md`): on the owner's second monitor, the sweep at three page sizes with every state measured and screenshotted, every touched control used for real, and a measured test on FFmpeg's own sources for any media change.
7. Update the docs: the topic files for what it does now, `Docs/Behaviour.md` for what looks wrong but is not, `Docs/History.md` for the day at its top (the owner's words, what they replaced, numbers, what was left). This file changes only for layout, data and standing rules, a new rule worded without date or story.
8. Release only once the owner said publish (for the round, or by asking for the whole publish flow):
   1. `git pull` again.
   2. Publish to a scratch folder with `-p:BaseOutputPath=<folder>\`, then make the demo (`Docs/Release.md`) from that exe copied alone into an empty folder, which is also the lone exe test.
   3. Update the README to what shipped, short: the title, `Demo.webp` under it as the one picture, then Features, Quick start, Important and Technical details (`Docs/Release.md`).
   4. Bump `<Version>` to the next patch (`1.8.5` after `1.8.4`) unless the owner names another.
   5. Commit everything as one short Title Case line with no body and no attribution, publish again from that commit (the exe embeds it as `AppInfo.Commit` for What Changed), and push to `master`.
   6. Sign the exe in Git Bash with the update signing key (`~/.letsclip/update-signing.pem` on the gaming PC, `C:\Users\YusufTuncay\iCloudDrive\Backup\Random\LetsClip-UpdateSigning.pem` on the work laptop): `openssl dgst -sha256 -sign <key> <exe> | base64 -w0 > <signature file>`. Then `gh release create v<version> <exe> --title "LetsClip v<version>" --notes-file <signature file>`, the body that one line alone. Check that `releases/latest` redirects to it, the asset's `digest` matches the local exe and the body verifies (`Docs/Release.md`, Signed Updates): installs refuse an unsigned update.
   7. Two minutes after the new release went up, delete the previous one with its tag (`gh release delete <tag> --yes --cleanup-tag`) and the local tag (`git tag -d`). Delete every workflow run but the release commit's (`gh api -X DELETE repos/poolfullofmilk/LetsClip/actions/runs/<id>`); here the release commit's Build run runs to its end and is kept, before the shared rule's cancel.
   8. Leave the owner's copy to update itself once the release is live and verified. Only if a test stopped it, start it again through an `explorer.exe`-started `.cmd` with `--tray`.
   9. Stop the sandbox and everything tests started (`ffmpeg.exe`, `node.exe`, stand-in games) with PowerShell's `Stop-Process`, and delete `C:\LetsClip` (if the safety check refuses, ask the owner).
9. Report in a few lines what changed and anything left for the owner.

## Build, Run And Publish

The FFmpeg binaries are not in git. After cloning, once:

```bash
powershell -ExecutionPolicy Bypass -File LetsClip.Desktop/FFmpeg/Get-FFmpeg.ps1
```

```bash
dotnet build LetsClip.slnx
```

```bash
dotnet run --project LetsClip.Desktop
```

```bash
dotnet publish LetsClip.Desktop -c Release
```

The notes behind these, the screenshots and the update flow are in `Docs/Release.md`.

## Where Data Lives

| What | Where |
|---|---|
| Settings (`UserSettings`) | `%AppData%\LetsClip\settings.json`, written through a flushed temporary file and a rename. The Discord webhook and the cloud's refresh token are encrypted for the Windows user (`dpapi:`, `UserSettings.Protect`; a plain older value is encrypted at the next save, another PC or user reads as signed out), logged only as Set or Removed. `CloudOffered` shows the Cloud row once someone signed in on that PC. An unreadable file is kept as `settings.json.damaged` (`UserSettings.Load`) |
| Clip metadata (trim, recorded time, frame rate, resolution, size, name, game, cut, crop, last export, last Discord upload, its whole clip in the Recycle Bin, its cloud link and `CloudBehind`) | `<clips folder>\.Details\<file name>.json`, hidden, so a folder moved in Explorer keeps them; ignored when the size differs or the write time is over 2 s off (`ClipLibrary.IsSameTime`). Older `%AppData%\LetsClip\Clips\<hash of path>.json` move beside their clip when listed. A clip without details adopts those of a clip that left with its size and time (`ClipLibrary.Adopt`), else takes its source from its name (`ClipNames.SourceFrom`). Leftovers of clips gone while closed are swept once a start (`SweepLeftovers`); a missing resolution comes from one probe (`ClipLibrary.AddSizeAsync`); a deleted clip takes its details into the Recycle Bin (`ClipLibrary.RecycleClip`). A cloud copy keeps the details, so the clip lists as a cloud card; its blob carries a copy as metadata, from which another signed in PC writes its own |
| WebView2 profile | `%AppData%\LetsClip\WebView2` |
| Replay cache | Native memory, up to 1.25 GB or a sixteenth of the PC's memory (`SegmentMemory.Budget`); past it the oldest segments spill to `%LocalAppData%\LetsClip\Cache\<session guid>\seg_*.ts` and `aud_*.ts`. Older `join-video.ts`, `join-audio.ts` and `after.mp4` are still cleaned |
| Thumbnails, timeline strips and waveforms | `%LocalAppData%\LetsClip\Thumbnails` (`.end.jpg`, `.strip40.jpg`, `.sound.txt`), named by the file's size and write time (`PicturePathOf`), deleted with the clip; also Games and Apps icons (`icon-<path key>.png`, `DesktopShell.IconUrl`), one stalled cloud clip (`cloud-<link key>.mp4`, `ClipEditor.OnPlayerStalled`) and cloud cards' pictures (`CloudUpload.FetchAsync`) |
| Logs | `%LocalAppData%\LetsClip\Logs` (`AppInfo.LogsDirectory`, the owner's pick over the shared rule's Documents), one file a day at Debug, two line entries (`App.LogLayout`), newest 30 kept. An older `Documents\LetsClip\Logs` moves there once (`App.MoveOldLogs`) |
| Running mark | `%LocalAppData%\LetsClip\running`, written at start (`App.MarkRunning`) and deleted at exit (`App.MarkExited`); found at a start it logs `LastExit=Unexpected` |
| Phone gallery | The blob `gallery` in the cloud's `clips` container (`CloudUpload.GalleryUrl`), `Gallery.html` with the sign in's values, written by a sync when the cloud holds none or an older `GalleryVersion` |
| Saved clips | `Videos\LetsClip` or the folder picked in Settings, never inside LetsClip's own folders, shown relative to the profile (`FilePaths.ShownPath`); named `<game, app or monitor> yyyy-MM-dd HH-mm-ss.mp4` or their given name (`ClipNames`, `ClipLibrary.RenameAsync`), a cloud card's name counting as taken (`ClipLibrary.IsTaken`); a monitor's clip takes the name of a switched on game or app in front (`CaptureController.SaveAsync`). Changing the folder moves every clip and export with their details (`ClipLibrary.MoveAllAsync`) |
| Exports | `<clips folder>\Exports`, one per clip, named like it: `.mp4`, or for the sound alone `.ogg` (Opus) or `.m4a`; a new one recycles the old, and an export whose clip is gone goes to the Recycle Bin (`ClipLibrary.SweepExports`) |
| A saved cut's whole clip | Passes through `<clips folder>\.Originals\<same file name>` for the `File.Replace` step, then to the Recycle Bin, where Restore Original finds it (`ClipLibrary.ReplaceClipAsync`, `WholeClipOf`); older leftovers there go to the bin at the next start or folder move |
| Deleted clips | Windows' own Recycle Bin on the clips drive (`<drive>\$Recycle.Bin\<user SID>`, `$I` and `$R` files), never emptied by LetsClip; Recently Deleted restores by moving the `$R` file home and deleting its record (`ClipLibrary.DeletedFrom`, `Restore`) |
| The exe | `%LocalAppData%\Programs\LetsClip\LetsClip.exe` (`AppInfo.InstallPath`), one name for every version. A Release start elsewhere outside a sandbox copies itself there and restarts (`Updater.MoveToInstallFolder`); over an older running install it renames that aside as `LetsClip_v<old>.exe`, asks it to exit (`{FolderName}.Exit`) and takes the name (`TakeOver`). Updates download as `LetsClip_v<new>.exe` through a `.download` file and swap names (`Updater.Launch`). A start deletes every `LetsClip_v*` beside it (`DeleteOtherVersions`) and a download from elsewhere (`--installed-from`, `Updater.DeleteDownload`) |
| Start with Windows | `HKCU\...\Run` value `LetsClip` with `--tray`; `Start Menu\Programs\LetsClip.lnk`, or `Programs\01 Apps\LetsClip.lnk` where that folder exists; `Desktop\LetsClip.lnk`, made only when a download installs itself, never brought back once deleted; the Uninstall entry `HKCU\Software\Microsoft\Windows\CurrentVersion\Uninstall\LetsClip` (`"LetsClip.exe" --uninstall`). Written on a pool thread (`StartupRegistration.Apply`, `CaptureController.RegisterWithWindows`). `--uninstall` removes all of these, the cache, thumbnails, logs, WebView2's profile, the unpacked app and the install folder (`Updater.Uninstall`), never a folder holding the clips folder, and keeps clips, details and settings; a Debug build or sandbox leaves the real install alone (`StartupRegistration.Registers`) |
| The unpacked app | `%Temp%\.net\LetsClip\<id>`, about 233 MB per build; every Release start deletes the other extractions under `LetsClip` and `LetsClip_v*` (`Updater.DeleteOldUnpackedVersions`), renaming each first so a running copy keeps its own. Skipped in a sandbox |

A Debug build uses `LetsClip Debug` for all of these (`AppInfo.FolderName`) and never registers with Windows. `LETSCLIP_ROOT` moves every one of them under a scratch folder, gives the app its own single instance handle and skips the registration, for tests.

## This Project's Working Agreement

The owner's standing rules, on top of the shared `CLAUDE.md`; dated picks live in `Docs/History.md`.

- Everything is consistent across the app and across systems: a remark about one place is a rule for every place, fixed everywhere in the same round. Pixel perfect means measured.
- Every feature is as simple as it can be: no overkill, no extra steps, nothing confusing. The user wants to clip, cut and maybe upload. Clips stay on the PC until an upload is pressed.
- Reliability, consistency and future-proofing go before lighter or smoother.
- Performance work is reported first with measured numbers, and done only on the owner's pick.
- LetsClip never changes how another app runs: nothing it starts carries its WebView2 profile or flags, and anything heavier for other apps (FFmpeg's CPU priority, memory) is measured and reported for the owner's pick.
- **Windows 11 only**: nothing older is supported, tested, fixed or mentioned in docs, README, release notes or reports. Windows 11 features are used without fallback or version check. The Services and Desktop csproj declare `SupportedOSPlatform("windows10.0.22000")` (`GenerateSupportedOSPlatformAttribute` off).
- A handoff or outside audit does not override these rules: no branches, no test projects, the owner decides when to publish.
- A handoff says what was done, never that it works: every fix in it is rerun on the final build, the problem shown first on the release it fixes (`git archive master` into a scratch folder) and then gone, and the report says which held, which changed and what was found.
- A new look (icon, colour, glyph) is shown first as a few designs side by side, in the app at real size and enlarged, for the owner to pick, then applied exactly. Icons are solid and measured centred.
- Hard no, removed: 2 second jumps beside Play, a capture panel on Clips, Next and Previous clip, editor keys and the wheel (no keyboard: a click plays or pauses, no timeline zoom), the size beside the clip count, bitrate and verdict chips, the Size Limit info button, On or Muted beside Audio, Use Recommended Settings, the filter's Apply and All, a facts tooltip on cards, Reset Crop, Captions and speech search, the Discord Plan row, the Exported panel, a Fit for Discord button, Delete Originals When Cutting, Kept Originals, Export Time, a Quality setting, Copy Export on cards, Search Sources, the Frame Rate detail row, and anything in the tray menu beyond Open LetsClip and Exit. Not wanted: multi select, favourites, looping the selection, Shift keeping the crop's shape, a second exports folder button, a mark on new or edited cards, a header Copy File.
- Wanted and kept: the hover preview, Sort Clips, clip facts under Details in each card's menu, Disk Space in Settings, automatic healing, group headers with counts, the source chip on every clip, step arrows on Start and End, Recently Deleted, the crop's side grips, Duplicate, and a question before Restore All and before saving a cut or crop.
- Movement takes 120 ms for a hover and 150 ms for what arrives or opens (`--quick-time`, `--fade-time`); never slow the crossfades or flash a spinner on a quick load.
- What people read says clip or copy, never export, and one Open Clips Folder covers both. A removal is red; a question that removes nothing answers with a blue Yes.
- Problems: one setting's lasting problem is a warning chip left of its control, underlined and clickable when it opens its fix (`action-chip`); a global one also gets an app bar chip left of Save (`HotkeyChip`, `DiskChip`); a failed press is a warning snackbar; a full width Notice only for a whole page or panel (`Docs/Layout.md`).
- A control that would change nothing is disabled; one already on can always be turned off. A greyed control says why with Not Used where its value was, never a tooltip.
- Numbers follow live: every value on the editor's right follows a drag, slide or change while it happens. Trim and crop drags call Blazor one call at a time, the newest waiting (`OnRanging`, `OnCropping`); Blazor draws only the numbers.
- Tooltips open above their control, inside the window, arrow on the button; only the app bar's open below and the volume buttons' to the left.
- Dates read `17th of November at 11:22`, the year only when not this one, group headers `November` or `October 2025`; file names keep `yyyy-MM-dd HH-mm-ss`.
- Title Case every round: labels in Title Case with `Docs/Layout.md`'s joining words lower case, sentences in sentence case, log lines every word capitalised (`Docs/Verify.md`).
- The log reads like LetsWatch's: two lines an entry, a past tense message with every word capitalised and `Key=Value` after a colon (`Saved A Clip: Clip=..., Length=1m`), exception types never messages, nothing secret or personal beyond Set or Removed.
- The waveform is one outline of the mix (`drawWave` in `Editor.js` over `.sound.txt`); a new look renames the suffix.
- Copy File means exactly what was recorded, without loss; only a crop, a sound left out or a needed Discord fit encodes.
- Capture stays H.264, Discord fits are HEVC, falling back to the same card's H.264; no AV1.
- A Discord upload sends the selection as it is first, then a fit for the size the channel took (20 MB until it took more) and, when that is more, a 20 MB one behind it (`Docs/Export.md`). A fit never says Too Long while a smaller picture, lower frame rate or the sound alone could fit: past 240p at 15 FPS it goes blurrier with a warning, the numbers shown being what the file comes out as.
- A cloud sync adds, forgets or unlinks cards only from a listing read whole, forgetting one only when its own link answers 404 too; anything letting a sync remove more is asked first. Only uploads and removals sync.
- A change to `Gallery.html` raises `CloudUpload.GalleryVersion`, so an older LetsClip never writes over a newer page.
- The defaults are the owner's settings (a minute, Save Sound on, microphone at 80% through `DefaultsVersion` 3 and 4; `OnlyGameAndDiscord` for new installs alone). A later default gets the next version's block, unless he names new installations only.
- Every notice is one overlay pill in LetsControl's look without a button: never a Windows notification, never clickable, its words saying what is true. Notifications are off by default and gate only Clip Saved and the game being recorded; with them off the chime answers the press, and problems, a recording that ended by itself, the black clip warning and the unknown app offer show regardless.
- Updates may restart LetsClip in the background, losing the unsaved replay, but never while Record runs (`Tray.InstallWhenIdleAsync`); Update Now waits for a running save.
- What Changed shows only once an update is installed; the offer names the version and Update Now, nothing more.
- Ignore HDR: it stays blocked with its message.
- Never do anything with hotkeys: no mouse buttons, screenshot key or second save key; a press during a save does nothing and one within 2 s of the last is ignored. Sandboxes, stills and the demo use the default F10 and run only while the owner's copy is closed; no test adds, changes or presses a global key, and CDP page keys stay inside the page.
- The demo never scrolls and stays about 25 to 30 s: after the editor it opens Settings, Edit Games and Apps and a game's Tune popover and gives that game its own replay length (`Docs/Release.md`). It may use a couple of copies of the owner's Overwatch clips, player muted; everything else stays neutral.
- On the work laptop a demo take may seed its games with empty exe files under `C:\XboxGames\<Game>\Content` (the scanner reads that folder), since the laptop has no games and its Apps tab lists work software that must never appear in the public demo; delete `C:\XboxGames` right after the take.
- Tests read copies of clips, never the owner's files, and a capture change is checked on a fresh recording. Every test FFmpeg has a time limit, and every `ffmpeg.exe` and `node.exe` a test started is stopped before a turn ends (`Stop-Process -Id`; Git Bash's `taskkill` does nothing). A driver checks what is under the pointer before every press, and the report says when a test touched the owner's clipboard or Recycle Bin.
- With the second monitor off the sandbox may sit on the first (125%, 1522 x 827 CSS pixels).
- Force killing the owner's copy can leave AMF stuck, so the install script waits 10 s before the new exe.
- A Release exe outside a sandbox installs itself over the owner's install (a lower `-p:Version=0.0.1` only shows his window, a higher one replaces it). Install tests back up the Run value, shortcuts, `settings.json`, clip details and logs, end with `--uninstall` and reinstall his released version. Every sandbox runs only with his copy closed, and his copy is checked to run again after (`Docs/Verify.md`).
- LetsClip's FFmpeg is one pre-release, tag `ffmpeg`, title FFmpeg, `ffmpeg.zip` its only asset: a rebuild replaces the zip and pins its SHA-256, so older commits no longer fetch theirs. Step 8.7 deletes only the previous app release.
- The update signing key is `~/.letsclip/update-signing.pem` on the gaming PC, and the owner's copy in his iCloud Drive, `C:\Users\YusufTuncay\iCloudDrive\Backup\Random\LetsClip-UpdateSigning.pem`, on the work laptop. A release signs with whichever exists, read in place: never copied into a repository, committed, uploaded or printed. Without it installs stop updating themselves.
- The gaming PC has the .NET 11 SDK machine wide; a missing SDK goes into a user folder with `dotnet-install.ps1` and `DOTNET_ROOT`, since a session cannot answer an admin prompt. The work laptop has it machine wide too (11.0.101 in `C:\Program Files\dotnet`); its older user copy in `%LocalAppData%\Microsoft\dotnet11` is 11.0.100 with runtime 11.0.0, never used, since a self contained exe ships the runtime it was built with. A release builds with the newest SDK installed (`dotnet --list-runtimes`), its runtime carrying the latest security fixes. `~/.claude/scripts` exists only on the gaming PC: on the laptop, check by hand that added comments capitalise each word and stay within 71 characters.
- Laptop work goes straight to `master` when its commit is under `poolfullofmilk` (the noreply address of `~/.gitconfig-personal`, never the work email) and signed with the `Work Laptop Signing` SSH key (`git log --format=%G?` reads `G`, GitHub shows Verified); check both before pushing. It may then be released from the laptop with the iCloud key. A commit failing either check goes to a `temp` branch with a `HANDOFF.md`, nothing released; when the owner says on the gaming PC "pull the latest changes from temp branch and apply the handoff file", a session reads `HANDOFF.md` whole, squashes the work onto `master` under the PC's own identity, runs the sweep it lists and all of step 8, then deletes `HANDOFF.md` and `temp` locally and remotely. Laptop sessions test on `\\.\DISPLAY1`, 1920 x 1080 at 125%.
- A Claude app session may start in an empty worktree with edits to the main checkout refused: `git worktree add --detach <path> master`, copy `LetsClip.Desktop\FFmpeg`'s binaries in, apply the main checkout's diff (`git -C main diff --binary | git -C worktree apply`, plus untracked files), `git add -A` there, work and test, then carry it back the same way. The main checkout's changes stay unstaged. Where the Edit tool is refused but the shell is not, write through shell commands.

## Every Repository Of The Owner's

The owner's rules of 1 December 2026, the same section in every repository's `CLAUDE.md`:

- The README matches the owner's other repositories: the title, at most one picture (a screenshot or the demo, nothing else), then `Features`, `Quick start`, `⚠️ Important` and `Technical details`, a handful of short bullets each with no end punctuation. Every Features bullet starts with a verb (`Keeps`, `Shows`). The last Technical details bullet is the licence, `MIT, see [LICENSE.txt](LICENSE.txt)`. A downloaded exe gets this Important line word for word: `Windows may warn on the first run since the app is not signed: More info, then Run anyway`.
- The repository's description on GitHub is one or two sentences: what the app is, then what it does best.
- One workflow run stays visible in Actions. After every push, cancel the runs it started and delete them (`gh run cancel <id>`, `gh run delete <id>`); a run that makes a release, such as a tag's, finishes first. Then delete every run but the newest: `gh run list -L 100 --json databaseId -q '.[1:][].databaseId' | xargs -rn1 gh run delete`.
