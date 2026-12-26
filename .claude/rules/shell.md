---
paths:
  - "LetsClip.Desktop/App.xaml*"
  - "LetsClip.Desktop/MainWindow*"
  - "LetsClip.Desktop/Tray*.cs"
  - "LetsClip.Desktop/Interop/**"
  - "LetsShared.Desktop/**"
---

# Window, Tray, Notices And Updates

- Closing the window hides it to the tray without a question; only the tray's Exit ends LetsClip, once a recording, a cut or crop being saved is whole, a folder move is through and a pressed upload had 30 s more, which a pill then says. Windows' own end holds for all but the upload.
- Every notice outside the window is one `OverlayNotice` pill: never a Windows notification, never clickable, top middle of what is recorded, only with nothing recorded on the monitor in use (`Tray.Notify`). A save's pill and chime start together. Notifications gates only a save and the game being recorded; problems always show.
- A hotkey another app holds is asked for again every 15 s (`RetryHotkey`).
- WPF draws in software (`RenderMode.SoftwareOnly`): only the frame and the pills are WPF's, and a graphics device for them held 37 MB, 24 MB of graphics memory and 500 handles all day. The page keeps the graphics card.
- `Gen0MaxBudget` in the project file is about what .NET picks for a processor with a small cache; without it a large one lets 50 MB pile up. Microsoft documents it nowhere, so measure the tray's memory again after a .NET update.
- Start with Windows follows Windows: switched off in Task Manager, the app's own switch goes off at the next start (`IsStartupTurnedOff`), and turning it on clears both.
- Settings that could not be read say so in a pill, and nothing is written over them in that run (`UserSettings.IsRead`).
- The app icon is Viewfinder: four black corners round a black ring with a `#666666` lens on the light tile every app has (`..\LetsShared\.claude\rules\look.md`), two thirds of it up to 48 px and half above, each size drawn for itself on whole pixels. `Tray.cs` recolours by the tile's grey and the black (`TileGrey`, `GlyphGrey`), so change them together.

**WebView2**
- The hidden page suspends after 1 s and is released after 10 minutes. Memory is cleaned then and again two minutes later, since .NET lets its shared buffers go only at a full collection more than 60 s after the first. Never set its memory target to Low.
- The window follows the page into full screen and back only while it is visible (`FollowFullScreen`), and once more after it is shown and restored, or one closed in full screen comes back without a title bar and one minimised in it comes back maximised. Inside the Claude app's container WebView2 refuses full screen (`not granted`), so it is tested through `explorer.exe`.
- The right click menu holds Cut, Copy and Paste alone, by name. `MenuItems.Remove(item)` removes nothing, `RemoveAt` does.
- It keeps a mapped folder until the next page load, so another clips folder reloads the page once, at the next page change (`MainWindow._reloads`).
- `--autoplay-policy=no-user-gesture-required` stays: previews play with sound without a press, and changed flags refuse a profile still in use.
- An inherited `WEBVIEW2_USER_DATA_FOLDER` would win over the folder in code, so `App.Start` clears it. A test's `WEBVIEW2_ADDITIONAL_BROWSER_ARGUMENTS` stays, its flags come on top.
- Nothing LetsClip starts carries its profile or flags (`ProcessStarts.WithoutWebView`, links through `explorer.exe`).

**Updates** (LetsClip's own side; the shared updater is described in `..\LetsShared\.claude\rules\desktop.md`)
- `App.OnStartup` sets the log up, then calls `Updater.Use`, so the installer's own lines reach the log. The older versions are deleted last, before the page renders, since a start that fails goes back to one. A start beside a copy run as administrator says so and ends, with `--tray` without a word.
- It sets `RunsInTray`, as LetsControl does while its `Phone` is on, and alone has 3 minute waits. Every version runs as `LetsClip.exe` in one folder, since Windows keys the tray icon's place, the GPU preference and Controlled Folder Access by path. Every Release start rewrites the Run value (`"<exe>" --tray` while Start with Windows is on), the Start menu shortcut, the crash restart and the Uninstall entry.
- Checks run at launch, every 10 minutes, 5 minutes after an unanswered one, whenever the window shows, from the More menu, and on the `Check` signal (`Tray.CheckNow`) at once and then every 20 s for 3 minutes, since GitHub names the previous release for up to two.
- A background update needs 1 minute hidden with nothing running (`Tray.InstallWhenIdleAsync`), never during Record, the owner's pick over a longer replay. Update Now stops and saves Record and waits for all work (`CaptureHolds.Exiting`); Exit meanwhile wins. `UserSettings.AttemptedUpdate` holds a launched update's tag: the background skips it, Update Now still installs it, a good start at or above it clears it.
- What Changed waits for the window's first opening on a new commit, from GitHub's compare API: `UserSettings.SeenCommit` moves on only once the page took the list, so an update of the night is still told.
- Uninstall also removes the cache, thumbnails, logs and WebView2 profile. Clips, copies, settings and details stay, and no folder holding the clips folder is deleted.
