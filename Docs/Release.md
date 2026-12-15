# LetsClip, Release, Install And Updates

Publishing, signing, how LetsClip installs, updates and uninstalls itself, the update test and the screenshots. Read before a release or before touching the install code, `LetsShared.Desktop/Updates` or the csproj.

## Releasing

Only once the owner said publish. The release commit is the tested tree plus the version bump: nothing that passed this round runs again, and the release verify below is the check.

1. `git pull`.
2. Raise the patch of `<Version>` in `LetsClip.Desktop.csproj`. LetsClip's versions keep three parts (`2.1.21`) and read like the tag (`v2.1.21`, `AppInfo.VersionText`); never reuse a tag, since installs take only a higher version. Fix the README only where a fact is now wrong, and take a new screenshot only when a screen it shows changed.
3. Commit and push, then publish from that commit: `dotnet publish LetsClip.Desktop -c Release -p:BaseOutputPath=<scratch>\`.
4. The lone exe test: copy the exe alone into an empty folder, start it with `LETSCLIP_ROOT` on a scratch folder, see it record a stand-in window added as an app, then exit it through its signal. Waiting or a monitor proves nothing here: only a window needs the patched FFmpeg.
5. Sign in Git Bash and create the release, the exe its only asset and the signature its whole body:

   ```
   openssl dgst -sha256 -sign <key> LetsClip_v<version>.exe | base64 -w0 > signature.txt
   gh release create v<version> LetsClip_v<version>.exe --title "LetsClip v<version>" --notes-file signature.txt
   ```

   From PowerShell keep `--notes-file`: PowerShell drops an empty `--notes ""` and shifts the exe into the tag's place.
6. Verify: `releases/latest` redirects to the new tag, the asset's `digest` matches the local exe's SHA-256, and `gh release view v<version> --json body -q .body` equals `signature.txt` and verifies against the public key. GitHub may answer .NET's unfollowed `releases/latest` with the previous tag for up to about two minutes while curl already sees the new one.
7. Two minutes later delete the previous release and its tag (`gh release delete v<old> --yes --cleanup-tag`) and the local tag (`git tag -d`), since a copy offered a deleted release gets a 404 on Update Now. Then delete every workflow run but the release commit's Build run, which runs to its end and stays (`gh api -X DELETE repos/poolfullofmilk/LetsClip/actions/runs/<id>`). Never delete the `ffmpeg` pre-release (`LetsClip.Desktop/FFmpeg/README.md`).
8. The owner's copy updates itself once idle; nobody waits for it.

CI (`.github/workflows/build.yml`) runs on every push: it fetches the pinned FFmpeg, builds Release with warnings as errors, runs `dotnet format` and `csharpier check .`.

## Signing

- Each release exe is signed with ECDSA P-256 over SHA-256 of the exe, the body being the base64 DER signature; the public key is `SigningKey` in `App.xaml.cs`.
- The key is read in place from `~/.letsclip/update-signing.pem` on the gaming PC, or the owner's iCloud copy on the work laptop (`C:\Users\YusufTuncay\iCloudDrive\Backup\Random\LetsClip-UpdateSigning.pem`), and never copied into a repository, committed, uploaded or printed.
- The updater checks the asset's digest, the signature and that the exe's version is its tag's (missing parts as zero), since the signature covers the exe and not the tag. A failure says `The update could not be verified and was not installed` and installs nothing. Every install from v2.0.4 refuses an unsigned update, so a mistake here strands every install: watch the first real update after changing these checks.
- A lost key means no release can be signed; the way out is a release with a new public key that people download themselves.

## Install, Update, Uninstall

LetsClip runs the shared updater, `Updater.Use(new ReleasedApp { ... })` first in `App.OnStartup`, with its name, repository, signing key, version, commit, exit signal, `IsSandboxed` under `LETSCLIP_ROOT`, `RunsInTray` and 3 minute `PreviousExitWait` and `UninstallWait`. A Debug build or a sandbox never installs or registers.

- Every version runs as `LetsClip.exe` in one folder, `%LocalAppData%\Programs\LetsClip` unless another was picked at the first install (the Uninstall entry's `InstallLocation`), since Windows keys the tray icon's place, GPU preference and Controlled Folder Access by path. A Release exe started elsewhere shows the shared setup window (`LetsShared.Desktop\Updates\SetupWindow`): Install with the folder, Change and Add to the Desktop; Is Installed with Open and Uninstall; or Update with Uninstall. It copies itself in through `LetsClip.exe.new`, starts the copy with `--installed-from` and `--setup`, whose twin of the window takes the same spot until LetsClip's window is drawn, so one window shows from the press to the app. The copy deletes the download after it exits. Update Now hands over the same way; a background update or a `--tray` start shows nothing.
- Every Release start rewrites the Run value `"<exe>" --tray` while Start with Windows is on, the Start menu shortcut (`Programs\01 Apps` where it exists), the crash restart and the Uninstall entry (`"<exe>" --uninstall`). The Desktop shortcut is made only by an install from a download with Add to the Desktop ticked (`--desktop`), so no update makes another. A good start as the installed exe deletes every other `LetsClip_v*` beside it, half downloads included, and the other unpacked folders under `%Temp%\.net\LetsClip`.
- Checks read the `releases/latest` redirect unfollowed, without a token: at launch, every 6 hours, 5 minutes after an unanswered check, whenever the window shows, and from More, Check for Updates. A newer release opens the offer once per release per run, or on every check by hand, and leaves a red dot on More.
- An update installs itself after 10 minutes hidden with nothing saving, exporting, shrinking or recording; Update Now runs the same install, joining one already running, checking again for a newer release first, then stopping and saving Record and waiting for every save before the new version starts. Exit meanwhile wins. `UserSettings.AttemptedUpdate` holds a launched update's tag: the background skips it, Update Now still installs it, and a good start at or above it clears it.
- What Changed shows once, on the first start on a new commit (`UserSettings.SeenCommit`, kept by Reset to Default), listing every commit title since the last from GitHub's compare API.
- `--uninstall` asks the running copy to exit and waits up to 3 minutes in total, also until nobody holds the exit signal, so a renamed copy counts. A copy still running refuses with `Close LetsClip first, then uninstall it` and touches nothing. Otherwise it removes the Run value, shortcuts, Uninstall entry, cache, thumbnails and logs, says where the clips stay, and a hidden `cmd` deletes the install folder, the WebView2 profile and the unpacked files about 3 s after the exe ends. Clips, exports, settings and details stay, and no folder holding the clips folder is deleted.
- Both restarts, the install's and an update's, drop every `WEBVIEW2_` variable (`ProcessStarts.WithoutWebView`), so a restarted test copy has no debug port.

### Shared Behaviour Taken On 12 December 2026

LetsClip's own updater differed from LetsPlay's in five edge cases, and the shared one keeps LetsPlay's. It was accepted without the owner; if he wants LetsClip's old paths back, they go into `LetsShared.Desktop\Updates` behind `ReleasedApp` options, never into LetsClip.

1. An older download over a newer install that is not running starts the newer install and leaves the download where it is. The old code downgraded the install, and through `--installed-from` made a deleted Desktop shortcut again.
2. A download over a same or newer running install starts the installed exe a second time, which signals Show, instead of signalling Show itself; the window shows either way.
3. Uninstall waits 3 minutes in total, not 3 minutes per running copy.
4. An `--after-update` start without `SeenCommit` (an update or a crash restart) lists this build's own commit in What Changed instead of nothing.
5. One offer dialog at a time: a check by hand while the offer is open no longer stacks a second.

Also, the exit signal is set until no copy takes it, up to 16 copies, and a set nobody took is taken back, so several running copies all exit and a stale set never closes the next copy that starts.

## The Real Install Update Test

Only when the updater or the install code changed; otherwise the signature verify is enough. Outside a sandbox a Release exe acts as an install: a lower version only starts or shows his install, a higher one replaces it. A test of a fresh install ends with `--uninstall` and his released version installed again.

- Back up the owner's Run value, shortcuts, settings, clip details and logs first. `settings.json` gets new DPAPI bytes on every save, so compare it parsed.
- Build the test copy with the previous release's version and commit, or it shows What Changed itself and the real update then shows none: `dotnet publish LetsClip.Desktop -c Release -p:Version=<old> -p:SourceRevisionId=<old release commit> -p:BaseOutputPath=<scratch>\`.
- Place it without the installer: close his copy through `LetsClip.Exit` or the tray, copy the build to `LetsClip.exe.new`, move that over `LetsClip.exe` and start `LetsClip.exe` directly. A Release exe started elsewhere counts as an install. Starting at the install path deletes older unpacked folders, the lone exe test's included.
- Drive Update Now over CDP until the restart; after it there is no debug port, so read the new version's log and capture the screen (`CopyFromScreen` of the `DwmGetWindowAttribute` 9 rect after `SetProcessDPIAware`; `PrintWindow` gives WebView2 black).
- Expected on v2.1.21: the 102 MB download in 2.3 s in whole MB steps, Starting… for about 3 s, the new copy up 2.2 s after the old one exited, `LetsClip_v<old>.exe` deleted, `AttemptedUpdate` cleared and What Changed shown, which uses up the owner's own. The dialog's main button keeps reading Downloading during Starting…, a known cosmetic flaw of the shared dialog.
- End by starting his copy again outside the Claude app's container, through a `.cmd` that `explorer.exe` opens running `LetsClip.exe --tray`, and check his Run value and shortcuts.

## The Screenshots

The README shows two screenshots side by side, `Screenshots/Clips.png` and `Screenshots/Editor.png`, never a video, the owner's rule of 12 December 2026. Retake one only when the screen it shows changed.

- They come from a Debug sandbox (`LETSCLIP_ROOT`) over CDP: `Emulation.setDeviceMetricsOverride` at 1784 x 942 and scale 2560 / 1784 gives 2560 x 1352 where `innerWidth` reads 1784 (`FitToScreen` zooms, so scale the size until it does), on `/clips`, since `/` marks no page in the app bar.
- The library is made new each time with LetsClip's own FFmpeg, eleven clips of 18 to 60 s: `gradients` in four colours a clip (`speed=0.012`, linear or radial, drawn at 480 x 270 and scaled up, since full size takes two minutes a clip, a light `noise` after `format=yuv420p`), `aevalsrc` swells for a waveform, H.264 at 12 Mbps with a keyframe a second, no B frames. Named like recordings (`Rocket League 2026-12-12 11-42-08.mp4`), five today, five yesterday, one last week, so two full rows show, with `Game` in their details files and their names typed on the cards.
- Nothing may name the owner, his games or his folders. Editor shows Ceiling Shot with Cut Start at 4 s and Cut End at 17 s, its picture a radial gradient with `seed=1:x0=300:y0=800:x1=1900:y1=300`.
