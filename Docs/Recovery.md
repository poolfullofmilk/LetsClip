# LetsClip, Recovery

What heals itself and what the person sees, with the research and injected failures behind it. Read before touching recovery, retries, encoders or anything that can fail; add every new failure to the table. Part of `CLAUDE.md`, its rules bind the same way.

## Recovery

The owner's rule: consistent on every kind of system, and anything that can fix itself does so unnoticed. Only what lasts or what the person alone can fix is shown.

### Capture

| What goes wrong | What happens | What the person sees |
|---|---|---|
| A hardware encoder hangs or fails to start | A second start (12 s limit each), then the next encoder | Recording |
| A lesser encoder runs than the machine has | `UpgradeAsync` tries the better one after 1, 2, 5, 15 minutes, then every 30, beside the session until it holds a whole replay; it takes over only if it sent video within the 20 s stall limit and the old session still runs (`TryMoveToAsync`) | Nothing |
| A window's encoder hangs | After 20 s without a segment `ProbeWindowAsync` starts a fresh capture beside it (same encoder, then x264); each probe finding only a still window doubles the wait up to 80 s (`ReplayRecorder.CheckHealth`). Only a fresh capture that draws while the old sends nothing takes over, the old replay kept (`SwapAsync`) | Recording |
| A session dies or stalls | Retries after 2, 5, 15, 30 s, then each minute; its replay is kept and Save saves it as a clip of its own (`ReplayRecorder.KeptReplay`) | Recording for four retries, about a minute, then the error with Try Again |
| The segment receiving thread throws | Logged once, its segments given up so the stall check restarts the session (`SegmentProcess.ReceiveSegments`, `Stop`) | As for a stall |
| The game closes or makes a new window, a setting or monitor restarts capture | The ended replay is kept the same way; only lock, sleep, display off and Exit clear it. A new window not yet drawn fails quietly beside it | Save saves the kept replay |
| Windows refuses a game's window (`Failed to setup graphics capture`) | `WindowRefusedException`: the next window is tried 2 s later, outside the backoff (`GameWatcher.Refuse`), a refusal forgiven after 30 s (`ForgiveRefusals`) | Recording |
| HDR on, free space under 1 GB plus the replay past the memory budget, FFmpeg missing, monitor gone (`CaptureBlockedException`) | Retried the same way | Shown at once, the chip opening the fix |
| A capture dies within 5 s of a display change | Restarts after 0.5 s (`s_displayGrace`) | Recording within about a second |
| Another monitor changes mode or power, a dock or secure desktop | `ddagrab` reopens its duplication within milliseconds (`ddagrab_reopen.patch`) | One held frame |
| The display configuration changes between its two queries | `QueryDisplayConfig` is asked again, three tries in all (`MonitorCatalog.DisplayDetails`) | Nothing |
| The GPU route will not start (`scale_d3d11` refused) | The CPU route; the next start tries the GPU again | Recording |
| Capture falls below its frame rate | Nothing | A Notice after 10 slow reports (`SlowTicks`) |
| Stopping a session throws | Each part stops on its own, logged `Failed To Stop A Part` (`CaptureSession.StopSafely`) | Nothing |
| A timer or thread body throws | Caught and logged where it happens: `ClipLibrary.Guard`, the game check, the Discord watch, the audio writer, the chime's meter, `ReplayRecorder.CheckHealthOnce` (never two at once, once per streak), the segment receiver | Nothing |
| FFmpeg's pipes outlive their process | Every run releases its pipes once read (`FFmpeg.Release`, `ReleaseAsync`) | Nothing |
| Temp cleaners sweep `%Temp%` | `FFmpeg.HoldFiles` keeps the extraction's files open from start to exit | Nothing |

### Sound

| What goes wrong | What happens | What the person sees |
|---|---|---|
| A device is pulled or restarts | Reconnects, falling back to the default; the new recorder takes over at its first sound, a default returning to the recorded device restarts nothing. A lost device or app sound is tried after 1 s, then every 10 s (`AudioSource`, `s_reconnect`), since some losses send no event; logged once | A Notice after 5 s (`ProblemTicks`) |
| A new default will not start | The recording device keeps recording (`Kept=` in the log) | Nothing |
| Windows refuses a device (privacy switch off) | `UnauthorizedAccessException` caught in `AudioSource.Connect`, the part records silence | `Microphone Unavailable` |
| No microphone or output device exists | Automatic records silence until one becomes the default | `No Microphone Detected` in Settings |
| The capture is starved or the app stalls | Threads in Windows' `Audio` class, a second held by Windows, the writer 300 ms behind, logs on their own thread; a later packet is dropped, logged once per incident | A gap only past about 300 ms |
| The microphone test loses its device | It ends | A Notice |

### Saves And Record

| What goes wrong | What happens | What the person sees |
|---|---|---|
| A remux fails or a rename is blocked | The remux runs once more after 1 s, segments pinned until named; a rename waits five times a second apart, never remuxing again (`ClipSaver`, `ClipLibrary.ReplaceWhileBusyAsync`) | Nothing |
| The clips folder is gone or read only | `ClipSaver.FolderFor` saves to `Videos\LetsClip` | The clip |
| The clips drive runs low or fills | Disk Almost Full under room for three replays, at least 1 GB (`ReplayRecorder.StopFreeBytes`, `DiskChip.IsAlmostFull`); a save checks its segments plus 50 MB fit and refuses at once | The amber chip, then the falling chime and `The clips drive is full, free some space` |
| Segments cannot spill to disk | They stay in memory, retried at the next arrival, logged once per streak (`SegmentMemory.SpillOver`); under 1 GB on the cache drive the session stops | `The disk is almost full, free some space and start again` |
| A spilled segment is gone while a save reads it | The clip ends there, logged (`ClipSaver.FeedAsync`) | A shorter clip |
| A save's session ends while it saves | Saving ends with the last save (`ReplayRecorder.RefreshSaving`) | Saving Clip, then the status |
| The save key is hammered | A press within 2 s of the last, or during a save, does nothing | One clip |
| A clip comes out black | `WarnIfBlackAsync`, whatever Notifications says | `Clip is Black` with its fix |
| A session ends during Record | It stops and saves what it holds (`FinishRecordingOf`); Exit waits for the save (`Tray.ExitAsync`) | The clip and always `Recording Stopped` (`Tray.NotifyRecordingEnded`) |
| That save fails | `ReplayRecorder.RecordingNotSaved` | The falling chime and `Recording Not Saved` with why |
| A better encoder is ready during Record | The upgrade's swap gives way until its next wait; a hung window's probe still swaps | Nothing |
| The drive fills during Record | Stopped and saved while it still holds it plus 1 GB (`RecordingNeedsStop`) | The clip |
| Windows shuts down during Record or a save | LetsClip answers no with `Saving the recording`, saves like Exit, then exits (`Tray.EndSession`) | Windows' own screen |
| LetsClip dies with segments spilled | The next start deletes the session folders | Nothing |

### Clips And Editor

| What goes wrong | What happens | What the person sees |
|---|---|---|
| A clip is in use while renamed or moved | Five tries a second apart, then the old name; a folder move leaves it behind and deletes its copy (`ClipLibrary.MoveFileAsync`); a cross drive copy is flushed before the original goes | A warning snackbar |
| A folder move breaks off | The old folder stays (`MoveDialog`), moved clips stay moved | `The clips could not be moved, they stay in <folder>` |
| The watcher overflows or the drive leaves | Rescan and a new watcher, 15 s between tries (`Rewatch`) | Clips Folder Not Available |
| A clip is renamed or moved in Explorer | Details adopted by size and write time within 2 s (`Adopt`), a typed name becoming the title; else the game from the name | Name, trim and game kept |
| The folder is copied to FAT32 or exFAT or unzipped | Details count within 2 s and are stamped again (`ClipLibrary.IsSameTime`) | Everything kept |
| The packet listing times out | Estimated sizes, not listed again this run (`MediaProbe.ListPacketsAsync`); the editor shows after 300 ms at most (`ProbeThenListAsync`) | The editor at once |
| A probe holds past 20 s | Logged and run once more (`MediaProbe.ProbeStreamsAsync`) | Up to 20 s later |
| A clip cannot be probed on opening | Back to Clips (`ClipEditor.LoadAsync`) | `The clip could not be read, it may be in use` |
| A strip, waveform or thumbnail fails | Logged once, shown without (`ClipLibrary.RenderAsync`, `EnsureWaveAsync`, `ReadWave`); no FFmpeg for a missing file, a cloud card's pictures read from beside its copy (`FetchSharedAsync`), a 404 not asked again this run | A plain strip or tile |
| A still window outlasts a copy's selection | Durations capped at the selection's end (`setts` in `ClipLibrary.CopyRangeAsync`) | The exact length |
| A crop's save fails | The partial file deleted, the clip untouched (`ClipLibrary.CutAsync`, `ClipEditor.ReplaceFileAsync`, `ExportRunner.CutAsync`) | `The clip could not be changed, it may be in use` |
| A cut's whole clip cannot be recycled | It waits in `.Originals` until the next start or folder move (`ClipLibrary.RecycleSetAside`) | Nothing |
| Power is lost between a cut's two renames | The next start recycles what `.Originals` holds like any leftover; never simulated | The clip in Windows' Recycle Bin, not Recently Deleted |
| Restore Original cannot swap in | The whole clip goes back to the bin, still restorable (`ClipLibrary.RestoreAsync`) | `The clip could not be changed, it may be in use` |
| A clip in use goes to the Recycle Bin | Five tries a second apart off the window's thread (`ClipLibrary.Recycle`); a shutdown tries the rest once (`Clips.FinishDeletes`) | `The clip could not be deleted, it may be in use` |
| The bin cannot hold a file (no bin, too large) | `SHFileOperationW` with `FOF_ALLOWUNDO`, `FOF_SILENT`, `FOF_NOCONFIRMATION`, `FOF_NOERRORUI`, `FOF_NO_CONNECTED_ELEMENTS`, never `FOF_WANTNUKEWARNING`: Windows deletes it for good with no dialog, the owner's pick (`Leave it`) | Nothing, the clip is gone |
| The bin cannot be read | Logged once, the list shows what it read | Fewer rows |
| A restore fails | Restore All stops there | `The clip could not be restored, it may be in use` |
| A restored clip meets a cloud card's name | It keeps the name only if the card's details are its own (`ClipLibrary.Unrecycle`, `IsCardOf`), else (2); a save never takes a card's name (`IsTaken`) | Both clips |
| A shrink fails | That clip stays, the rest go on | `Shrank 3 clips by 120 MB, 1 could not be shrunk, empty the Recycle Bin to free it` |
| A page throws | The shared `SelfHealingBoundary` (`Home` Clips) logs it and goes to Clips; a second failure within 10 s shows the panel | Clips |
| WebView2's renderer crashes | `ProcessFailed` reloads the page | A blink |
| WebView2's browser exits | `MainWindow.RebuildPageAsync` releases the dead page without waiting (`browserGone: true`) and builds a new one | A blink |
| `settings.json` cannot be read | Held: read every 500 ms for 5 s; damaged: kept as `settings.json.damaged` (`UserSettings.Load`); a secret from another PC or user reads as signed out (`Unprotect`) | Defaults |
| The game library scan throws | Logged, the last list kept | Nothing |

### Exports And Uploads

| What goes wrong | What happens | What the person sees |
|---|---|---|
| An encoder hangs or fails | One restart (no progress for 15 s, a hardware encoder's first in 10 s), then the next encoder | Progress; after x264 `Could not make the copy, try again`, the disk full or `The encoder stopped responding, try again`, never FFmpeg's line; `Could not make it smaller, try again` when no try fit |
| A hardware export misses its limit twice | A third try along the line of the two (`NextBitrate`), then the next encoder | The export |
| AMF's HEVC refuses a small size (under 384 x 216) | The 12 frame test fails, H.264 then x264 (`VideoEncoders.WorksAsync`) | The export |
| A sound only export ends early | Accepted (`ClipExporter.LengthHolds`); video must match within 0.25 s | The export |
| FFmpeg is missing or blocked | Ends like a failed export (`ExportRunner`) | `The copy could not run, reinstall LetsClip` |
| Exit during an export | Cancelled, its file deleted, 5 s at most (`Tray.ExitAsync`) | Nothing |
| A temporary file is still held | `ClipLibrary.TryDelete`, never throwing | The work's own outcome |
| Discord refuses or fails an upload | A refused size steps down to the channel's size and 20 MB, remembered; a 429, 5xx or drop retried three times (`Retry-After`, else 2 then 4 s), a 404 or 401 never (`ExportRunner.SendLinkAsync`) | `Discord could not be reached, try again`, `The Discord link stopped working, connect it again in Settings` or `Discord did not take the clip` |
| An upload stalls | Ended after 30 s without progress or 2 minutes without an answer (`DiscordPost.Upload.Stalled`) | As a failure |
| A pasted webhook does not work | Nothing saved | `This link did not work, copy it again from Discord` |
| A cloud upload fails | A refused key signs the row out (`CaptureController.KeepCloudKey`), never logged (`CloudUpload.UploadAsync`); what was stored before a failure or cancel is removed | `Sign in to the cloud again in Settings`, `The cloud refused, check the account in Settings` or `The cloud could not be reached, try again`; `Upload Failed` while hidden |
| Key renewals are refused in a row | One renewal at a time, so a sync renews once; `AADSTS50196` signs nobody out (`CloudUpload.AccessAsync`) | Nothing |
| A cloud sign in is unfinished or refused | The loopback port waits five minutes, drops a connection silent for 2 s, reads each request's whole head (an unread one resets), ends on Microsoft's error, then answers the same page five minutes more since Edge resends (`CloudUpload.SignInAsync`, `AnswerLateAsync`); one at a time (`OpenSignInAgain`) | `Signing in did not finish, try again` |
| The cloud cannot be listed | Nothing changes unless the whole listing was read, a card forgotten only when its link answers 404 too (`ListAsync`, `IsGoneAsync`); `temporarily_unavailable` and `server_error` keep the sign in | Nothing |
| A cloud page is not rewritten | It keeps its old `PageVersion`, so the next sync retries (`ClipLibrary.SyncCloudAsync`) | Nothing |
| Download to PC or a cloud removal fails | The partial file deleted, or the link kept; a blob already gone counts as removed (`DownloadAsync`, `RemoveAsync`) | `The cloud could not be reached, try again` |
| A replaced cloud copy cannot be removed | The clip keeps its new link; a copy a sync had described (`DescribeAsync`) lists as a (2) card | A second cloud card |

### Install And Updates

| What goes wrong | What happens | What the person sees |
|---|---|---|
| An update is out while in the tray | Installed after 10 minutes hidden with nothing working (`Docs/Release.md`) | Nothing, the replay starts over |
| The found release is gone | Every install checks again before downloading (`Tray.InstallUpdateAsync`) | Nothing |
| A download breaks off | `LetsClip_<tag>.exe.<guid>.download` deleted (`Updater.DownloadAsync`) | Update Now's warning |
| The exe is not its tag's version | Refused like a bad signature (`Updater.IsSameVersion`) | `The update could not be verified and was not installed` |
| `LetsClip.exe` is held by a scanner | The update runs under its versioned name, the Run value following (`Failed To Swap The Installed Exe`) | Nothing |
| Windows refuses the swapped exe | The swap is undone (`Updater.Launch`, `Win32Exception`) | Update Now's failure |
| An update throws while starting | `App.OnStartup` starts the old version, which skips that release (`UserSettings.AttemptedUpdate`) | Nothing |
| An update dies before logging | `AttemptedUpdate` was written first, so the old version skips it | Nothing until the next start |
| What changed cannot be read | `Updater.ChangesAsync` returns null, asked again next start; a 404 adopts the running commit | Nothing |
| Shrink Clips runs while closed to the tray | The page stays awake, an update waits (`MainWindow.IsPageWorking`, `ShrinkDialog.IsRunning`) | Its snackbar on the next show |
| A newer LetsClip starts beside an older | It renames the old exe aside, signals `{FolderName}.Exit`, takes the name (`Updater.TakeOver`) | Nothing |
| LetsClip crashes or hangs | Logged Fatal; Windows restarts it after 60 s of running (`RegisterApplicationRestart`, Release outside a sandbox) with `--after-update <pid> <path> --tray`, waiting for the crashed one; the next start logs `LastExit=Unexpected` (`App.MarkRunning`) | Back in about 5 s |
| A child process would inherit WebView2's profile | `ProcessStarts.WithoutWebView` drops `WEBVIEW2_` variables, links open through `explorer.exe` | Nothing |
| Old unpacked versions pile up | Deleted at a Release start | Nothing |
| WebView2 is missing | Said before anything starts, OK opens the download | The message |
| Uninstall's registry or shortcut removal throws | Caught, nothing logged (`StartupRegistration.Remove`) | The uninstall's message |
| `--uninstall` from Debug or a sandbox | Leaves the real install alone and waits for no copy (`Registers`, `WaitForOtherCopies`, `CanInstall`); no uninstall deletes a folder holding the clips (`DeleteFolder`) | The message at once |
| The clips folder sits at a drive's root | Disk Space skips unreadable system folders | Disk Space |

## Reliability Research And Tests

Rerun these whenever capture, encoders or recovery change.

- A quiet AMF capture after a force kill never reproduced (140 kill cycles, 0 hangs); two starts plus `UpgradeAsync` cover it, and starts log which half went quiet.
- AMF runs VBR peak without preanalysis, which every card has. Consumer NVENC caps concurrent sessions, so x264 takes over and `UpgradeAsync` moves back; NVENC is untested on real hardware. Hybrid machines: `h264_qsv` fails `unsupported (-3)` when Intel drives no display, and `MonitorCatalog` passes the adapter that owns the output.
- Injected failures on a window session with AMF all stayed on Recording; every encoder failing shows the error after about 56 s.
- A still window's probe takes 8 s per encoder with x264, 12 to 30 s with AMF, cause unknown.
- Cost with the window open (7800X3D, Debug, app and WebView2): Clips idle 0.5% and 0%, hover preview 5.9% and 27%, Settings 0% and 0.2%, microphone test 2% and 1.4% plus 0.5%.
- Clean at 1080p at 100, 125 and 150%, 4K at 200%, 1440p and 768p at 100%; round trips under en-US, nl-BE, de-DE, tr-TR, ar-SA, fa-IR, th-TH, ja-JP, he-IL, hi-IN and fr-CH (`Formatter.ParseDuration` reads `٫`); paths with accents, apostrophes, Japanese, `#`, `&` and `%`.

Tools, throwaway and never committed:

- CDP: Node over `http://127.0.0.1:9333`; multiply sizes and clips by `cssVisualViewport.zoom` (`Page.getLayoutMetrics`), never mouse positions.
- Smoothness: a `requestAnimationFrame` recorder; frames that would flash must be 0.
- Consistency dump: group computed `box-shadow`, `filter`, radius, font and button sizes. Allowed: two shadows, the hover ring, a held thumb's `0 0 0 8px var(--tonal-info)`, `--picture-shadow`, `--icon-shadow`, `--edge-shadow` and its `drop-shadow` twin.
- Failure injection: `shim.cs` built as `ffmpeg.exe` beside `ffmpeg.real.exe` reads `faults.txt` (`pattern|video,audio,test|hang,crash,die|ms|count`, a timed hang ending in `NtSuspendProcess`); a harness on `CaptureController` records a separate `pattern.exe` window as the only game (`GameWatcher` skips its own process).
- Crashes: a temporary `@page "/crash"`, CDP's `Page.crash` and `Browser.crash`.
- Monitor mode without recording: rename the build's `FFmpeg\ffmpeg.exe`.
- The owner's G522 gives silence to a process the Claude app starts: test the microphone with synthetic speech, the owner confirms by ear.
