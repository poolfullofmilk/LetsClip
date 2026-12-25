# Releasing LetsClip

How the updater and the setup window work: `..\LetsShared\.claude\rules\desktop.md` alone, LetsClip's own side: `.claude/rules/shell.md`.

## Steps

Only once the owner said publish. The release commit is the tested tree plus the version bump: nothing that passed this round runs again.

1. `git pull`. Commit and push whatever waits in `..\LetsShared`, then sync, so `LetsShared.pin` names a commit GitHub has.
2. Raise the patch of `<Version>` in `LetsClip.Desktop.csproj`, three parts, never a tag used before, since installs take only a higher version. README and screenshots only where a fact or a shown screen changed.
3. Commit and push, then publish from that commit, since What Changed compares from `ReleasedApp.Commit`, and to a scratch folder, since a running exe locks `bin\Release`: `dotnet publish LetsClip.Desktop -c Release -p:BaseOutputPath=<scratch>\`. The app is the 112 MB exe in its `publish` folder; the one of the same name above it is a 104 KB starter that runs only beside its files.
4. The lone exe test: the exe alone in an empty folder, started with `Tests/Sandbox.ps1 Start <root> -Tray -Executable <exe>` and a stand-in window as an added game (`Docs/Verify.md`, Sandbox), records that window, saves a clip and exits through its signal. Waiting or a monitor proves nothing: only a window needs the patched FFmpeg.
5. `powershell -File ..\LetsShared\Release.ps1 -Exe <scratch>\LetsClip_v<version>.exe` does the rest: signs, checks the signature as an install would, releases the exe as the only asset with the signature as the whole body, waits until GitHub names it, compares digest and body, deletes older `v*` releases two minutes later (a copy offered a deleted one gets a 404) and the runs of other commits, then calls the owner's copy, which installs it a minute after its window was hidden (`Began Installing An Update` in its log). Nobody waits for that. **Never delete the `ffmpeg` pre-release**; the script leaves it alone.

CI (`.github/workflows/build.yml`) builds Release on every push with the pinned FFmpeg and warnings as errors, then `dotnet format` and `csharpier check .`.

## Signing

- ECDSA P-256 over the exe's SHA-256, the release body its base64 DER signature, the public key `SigningKey` in `App.xaml.cs`.
- The key is read in place from `~/.letsclip/update-signing.pem` on the gaming PC (the work laptop reads the owner's backup), never copied into a repository, committed, uploaded or printed. Lost, it means a release with a new public key that people download themselves.
- The updater checks the digest, the signature and that the exe's version is its tag's. Every install refuses an update that fails, so a mistake here strands them all: watch the first real update after changing these checks.

## The Real Install Update Test

Only when the updater or the install code changed. Every flow runs on the probe first (`..\LetsShared\.claude\rules\desktop.md`, Verify). Then the owner's own copy takes the release by itself after a minute in the tray: watch its log and install folder. To drive Update Now itself:

- Outside a sandbox a Release exe acts as an install: a lower version only starts or shows the owner's copy, a higher one replaces it. Back up their Run value, shortcuts, settings (compare them parsed), clip details and logs first. A test of a fresh install ends with `--uninstall` and their released version installed again.
- Build the test copy with the previous release's version and commit, or it shows What Changed itself: `-p:Version=<old> -p:SourceRevisionId=<old release commit>`. Close the owner's copy through `LetsClip.Exit`, copy the build to `LetsClip.exe.new`, move that over `LetsClip.exe` and start it there.
- Drive Update Now over CDP until the restart, which drops every `WEBVIEW2_` variable; after it read the new version's log and capture the screen (`CopyFromScreen` of the `DwmGetWindowAttribute` 9 rect after `SetProcessDPIAware`; `PrintWindow` gives WebView2 black).
- Expected: the download in whole MB steps, Starting for about 3 s, the new copy up about 2 s after the old one exited, `LetsClip_v<old>.exe` deleted, `AttemptedUpdate` cleared, What Changed shown, which uses up the owner's own.
- End by starting the owner's copy outside the Claude app's container, through a `.cmd` that `explorer.exe` opens running `LetsClip.exe --tray`, and check their Run value and shortcuts.

## Screenshots

`Screenshots/Clips.png` and `Screenshots/Editor.png`, side by side in the README, never a video. Nothing in them may name the owner, their games or their folders.

- From a sandbox over CDP at 1784 x 942 and scale 2560 / 1784, divided by the page's zoom on a small monitor, which gives 2560 x 1352, on `/Clips`, since `/` marks no page in the app bar. A details file written by hand counts only with the clip's `FileSize`. The chip of a taken hotkey is hidden in the page.
- The library is made new each time with LetsClip's own FFmpeg, eleven clips of 18 to 60 s: `gradients` in four colours a clip (`speed=0.012`, linear or radial, drawn at 480 x 270 and scaled up, a light `noise` after `format=yuv420p`), `aevalsrc` swells for a waveform, H.264 at 12 Mbps with a keyframe a second, no B frames. Named like recordings (`Rocket League 2026-12-12 11-42-08.mp4`), five today, five yesterday, one last week, so two full rows show, with `Game` in their details and names typed on the cards. Two are uploaded to the stand-in cloud, three saved by voice and two without a name, so the icons on a picture show.
- Editor shows Ceiling Shot with Cut Start at 4 s and Cut End at 17 s, its picture `gradients=s=480x270:r=60:nb_colors=4:c0=0x1a55ff:c1=0xff8c00:c2=0x009fff:c3=0x0433b5:seed=1:x0=75:y0=200:x1=475:y1=75:type=radial:speed=0.012`, both points inside the drawn size, or FFmpeg picks its own.
