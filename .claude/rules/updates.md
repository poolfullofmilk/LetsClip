---
paths:
  - "LetsClip.Desktop/Tray*.cs"
  - "LetsClip.Desktop/App.xaml.cs"
  - "LetsShared.Desktop/Updates/**"
  - "Docs/Release.md"
---

# Updates

- The shared updater runs in the tray with 3 minute waits (`Docs/Release.md`). A background update needs 10 minutes hidden with nothing running (`Tray.InstallWhenIdleAsync`), never during Record; Update Now stops and saves Record and waits for all work (`CaptureHolds.Exiting`).
