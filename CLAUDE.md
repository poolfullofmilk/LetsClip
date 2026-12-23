# LetsClip

The owner's own lightweight Medal.tv for Windows 11: an instant replay recorder in the tray, a WPF window hosting a MudBlazor `BlazorWebView`. It holds the last 30 s to 30 min of a monitor, game or added app in memory. A hotkey or saying "clip that" saves an MP4 ending 2 s after the press; Record keeps everything until Stop. The game, voice chat and a cleaned microphone sit on tracks of their own beside the mix. The editor cuts to the frame, cuts out a part and crops. A clip goes to Discord (fitted under 20 MB) or to the owner's Azure storage, whose website shows it, and a selection of up to 5.2 s to the Discord server's soundboard. Its own slim FFmpeg runs as child processes, there is no database, and it installs and updates itself from signed releases.

| Folder | Holds |
|---|---|
| `LetsClip.Data` | Pure `Helpers` (most with a Debug self test), `ViewModels`, `Enums` |
| `LetsClip.Services` | `Capture` (`CaptureController` is the one entry point), `Games`, `Media` (`FFmpeg`, `ClipLibrary.*`, `ClipExporter`, `ExportRunner`), `Integration` (Discord, cloud, sign in, the website in `Site`), `Storage` (`UserSettings`) |
| `LetsClip.Desktop` | `App`, `MainWindow`, `Tray`, `Interop`, `Components` (pages `Clips`, `ClipEditor`, `Settings`), `wwwroot`, `FFmpeg` (scripts and patches, binaries fetched), `Voice` (keyword model and RNNoise, in git) |
| `LetsShared.Look`, `LetsShared.Desktop` | Copies pinned by `LetsShared.pin`, never edited here: the change goes into LetsShared, and `powershell -File ..\LetsShared\Sync.ps1 -App .` takes only what is committed there. The website is packed from the same copies, so one sync serves both |
| `Tests` | Sandbox, page driver, stand-in cloud |

**Read an area's rules whole before planning or changing it, and correct them in the same round.** They load by themselves only once a file they name is opened. In `.claude/rules/`: `capture`, `sound`, `saves`, `library` (files on disk, cuts, pictures), `editor`, `clips-page` (cards, preview, page scripts), `settings` (page, defaults, game icons), `shell` (window, tray, notices, updates), `export-discord`, `cloud`, `website`. Then `Docs/Verify.md` before testing, `Docs/Measure.md` for the recorder's test pass and what things cost, `Docs/Release.md` before publishing, `LetsClip.Desktop/FFmpeg/README.md` before touching FFmpeg.

**No comments anywhere in the code**, C#, Razor, CSS, JavaScript, XAML, project files and scripts alike, over the global comment rules. A reason worth keeping goes into its area's rules. Before changing what looks odd, search the older reasons, since most odd things were asked for: `git show 59d2c2d:<file>` (the comments), `59d2c2d:CLAUDE.md` (with measurements), and in `278989f:Docs/` `History.md`, `Capture.md`, `Export.md`, `Layout.md`, `Behaviour.md`, `Recovery.md`.

## Build And Run

```
powershell -ExecutionPolicy Bypass -File LetsClip.Desktop/FFmpeg/Get-FFmpeg.ps1
dotnet build LetsClip.slnx
```

- Fetch FFmpeg after cloning and whenever its pin moves; `RequireFFmpeg` stops a build without it.
- A Release is one self contained ReadyToRun exe of about 112 MB, unpacked once under `%Temp%\.net\LetsClip`. `PublishReadyToRunComposite` stays off: Defender rescans one big unsigned file for 20 to 42 s.
- Razor errors in unchanged files in Release alone: `dotnet build-server shutdown`.
- `System.Numerics.Tensors` is referenced only to lift a transitive version. NLog and WebView2 come with the shared projects; MudBlazor stays named in Services, whose path to its stylesheet needs it, so its version is raised there and in LetsShared together.

## Where Data Lives

| What | Where |
|---|---|
| Settings, WebView2 profile, cloud links to remove | `%AppData%\LetsClip`: `settings.json`, `WebView2`, `cloud-leftovers.txt` |
| Clips | `Videos\LetsClip` or the picked folder, with `.Details` (a JSON per clip), `.Originals` (only during a swap) and `Exports` (one copy per clip) |
| Deleted clips, a cut's original, replaced copies | The Recycle Bin |
| Replay | Native memory up to 1.25 GB or a sixteenth of the PC's, then `%LocalAppData%\LetsClip\Cache\<guid>` |
| Thumbnails, strips, waveforms, icons, cloud copies | `%LocalAppData%\LetsClip\Thumbnails` |
| Logs (30 days, Debug) | `%LocalAppData%\LetsClip\Logs` |
| The install | `%LocalAppData%\Programs\LetsClip\LetsClip.exe` or the folder picked at the first install |

A Debug build uses `LetsClip Debug` (`AppInfo.FolderName`). `LETSCLIP_ROOT` moves everything under a scratch folder with its own signals, and then nothing installs or registers.

## The Owner's Rules

**Working**
- A remark about one place is a rule for every place; pixel perfect means measured. A handoff or audit never overrides these rules, and each fix it claims is rerun.
- The path that counts: a save, a name, a cut, then Save, Upload and Send. No extra press on it, nothing lost, nothing said twice. Record Until Stopped, monitor recording and sound alone are used on another PC, so a log that never shows them is no reason to remove them.
- Clips stay on the PC until an upload is pressed. Reliability goes before lighter or smoother. Performance work is reported with numbers first and done only on his pick.
- Windows 11 only, no fallback and no mention of anything older. HDR stays blocked with its message.
- No code for old versions or their data: a migration goes once its release is past.
- A new look is first shown as a few designs side by side, at real size and enlarged.
- No new hotkey, ever: no mouse buttons, screenshot key or second save key.

**Words**
- Say clip or copy, never export. No full path on screen (`FilePaths.ShownPath`). Numbers follow the Windows culture.
- Dates read `17th of November at 11h22` (`Formatter.FormatDateTime`), only the time under Today or Yesterday. Group headers: Today, Yesterday, This Week, Last Week, `November`, `October 2025`.
- About shows the GitHub description word for word without its full stop; change both together.
- The log reads like LetsWatch's, secrets only as Set or Removed (`UserSettings.ToLog`).

**Problems**
- What can fix itself does so unnoticed. A lasting problem of one setting is an underlined warning chip left of its control that opens its fix, a global one also an app bar chip (`ProblemChips`), a failed press a warning snackbar, a lasting recording problem the chip in the app bar's centre (`CaptureNotice`). A Notice sits only inside a panel.
- A control that would change nothing is disabled; one already on can always be turned off.

**Look and movement**
- Everything moves on `--ease`: 160 ms for a hover, 220 ms for what arrives or leaves, 340 ms (`--travel-time`) on `--travel-ease` for what crosses the page. Nothing cuts where it can fade, sound included. Loading is one centred spinner after 300 ms, never a skeleton.
- Filled buttons and the picked page link carry the chips' slight shadow; an unpicked page link lightens on hover, since the app bar is too dark to darken.
- The window is at least 1280 wide; a smaller screen zooms the page (`FitToScreen`), never a stacked layout.
- Tooltips open above, the app bar's below, the volume buttons' to the left.

**Removed, never to return:** 2 second jumps, a capture panel on Clips, Next and Previous clip, editor keys and the wheel, the size beside the clip count, bitrate and verdict chips, the Size Limit info button, Bitrate in Details, Use Default Folder, titles inside Settings tabs, On or Muted beside Audio, Use Recommended Settings, the filter's Apply and All, a facts tooltip on cards, skimming a card by moving the pointer alone (dragging the preview's bar is wanted), a glow behind the player alone, Reset Crop, captions and speech search, the Discord Plan row, the Exported panel, Fit for Discord, Delete Originals When Cutting, Kept Originals, Export Time, a Quality setting, Copy Export on cards, Search Sources, the Frame Rate detail row, a Name field in Details, a Rename button beside the editor's name, Today or Yesterday inside a date, a Default item in a select, Shrink Clips, Restore Original, Duplicate, the offer to record an unknown app, Add a Game and Add an App behind Browse, Rename and the limit line in a card's menu, anything in the tray menu beyond Open LetsClip and Exit.

**Turned down, never to offer again:** multi select, favourites, looping the selection, Shift keeping the crop's shape, a second exports folder button, a lasting mark on new cards, a header Copy File, a header over the editor, a level over the picture, keeping the PC awake during a long copy or upload, uploading in blocks, Ctrl+F for Search, finer trim handles, any change to Save by Saying "Clip That".

**Kept on purpose:** the hover preview with sound, Sort Clips, Only Unedited Clips, facts under Details in a card's menu, the folder's space, the Replay Size row, Open Logs Folder, Full Screen, Test Microphone, automatic healing, group headers with counts, the source chip, step arrows on Start and End, Recently Deleted, the crop's side grips, a question before Restore All and Clear. Saving a cut or crop asks nothing and offers Undo.

## Every Round

1. `git pull`, since the owner edits the README on GitHub.
2. Build, then `powershell -File ~/.claude/scripts/Check.ps1`, then remove what the round left needless.
3. Test once, on the final code, only where the change reaches (`Docs/Verify.md`). Never call something done that was not seen working.
4. Correct the docs. Only an AI reads them: rules, reasons and traps with the code's own names, never a story, a date or what the code already says.
5. Release only once the owner said publish (`Docs/Release.md`).

Close any LetsClip through its signal (`LetsClip.Exit`) or the tray, never `Stop-Process`, which can leave AMF stuck.

## Work Laptop

- `~/.claude/scripts` does not exist there, which tells it from the gaming PC, so run each check by hand. Its work goes to `master` only when the commit is by `poolfullofmilk` and signed with the `Work Laptop Signing` key (`git log --format=%G?` reads `G`). Otherwise it goes to `temp` with a `HANDOFF.md`: on the gaming PC read it whole, squash it onto `master`, run what it lists, then delete both.
- Tests run on `\\.\DISPLAY1`, 1920 x 1080 at 125%. A missing SDK goes into a user folder with `dotnet-install.ps1` and `DOTNET_ROOT`.
