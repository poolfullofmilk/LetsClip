---
paths:
  - "LetsClip.Desktop/Tray*.cs"
  - "LetsClip.Desktop/App.xaml.cs"
  - "LetsShared.Desktop/Updates/**"
  - "Docs/Release.md"
---

# Updates

- The shared updater runs in the tray with 3 minute waits (`Docs/Release.md`). Checks run every 10 minutes, and at once on the `Check` signal (`Tray.CheckNow`), then every 20 s for 3 minutes, since GitHub names the previous release for up to two. A background update needs 1 minute hidden with nothing running (`Tray.InstallWhenIdleAsync`), never during Record, the owner's pick over a longer replay; Update Now stops and saves Record and waits for all work (`CaptureHolds.Exiting`).
- `App.OnStartup` sets the log up before `Updater.Use`, so the installer's own lines reach it, and deletes the older versions last, since a start that fails goes back to one. A start beside a copy run as administrator says so and ends, with `--tray` without a word.
