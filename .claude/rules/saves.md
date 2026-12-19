---
paths:
  - "LetsClip.Services/Capture/ClipSaver.cs"
  - "LetsClip.Services/Capture/ReplayRecorder*.cs"
  - "LetsClip.Services/Capture/Segment*.cs"
  - "LetsClip.Services/Capture/CacheFolders.cs"
  - "LetsClip.Services/Capture/CaptureController.cs"
  - "LetsClip.Desktop/Tray*.cs"
---

# Saves And Record

- A save ends two seconds after the press and keeps exactly its replay length. It writes a hidden `.LetsClip-<guid>.mp4`, renamed only once FFmpeg reports its end; a leftover is ignored, never deleted. `CacheFolders.Delete` deletes only segment files in a GUID folder under the cache.
- A still window sends no pictures, so a segment lasts until the next one begins (`SegmentCache`) and the last picture before the start goes onto the clip's first frame (`FFmpeg.HeldPicture`, in cuts and copies through `CopyRangeAsync`): players drop a picture that starts before the edit list. Without both, such a clip came out short or opened black.
- A clip's index is written in front in one pass: room for it is reserved (`FFmpeg.IndexInFront`, `-moov_size`, 24 bytes a packet, the measured need at most 11) where that is under 1% of the file, else a second pass moves it (`+faststart`), as the second try of a save or a cut does. Encodes always take the second pass.
- A segment gone from the disk is skipped and the rest saved, the details holding the length written (`Saved A Short Clip`).
- Free space counts only what spills; a save checks its size plus 50 MB on the clips drive.
- Record Until Stopped sits in Save's arrow menu, which then holds Stop and Save. It pins its segments, and a restart, update, Exit, shutdown or sign out saves it first. A press during a start waits up to 15 s (`StartRecordingAsync`). Encoder upgrades and background updates wait for it, and it stops before the drive fills.
- Shutdown during a save answers no with `Saving the recording`, saves, then exits (`Tray.EndSession`), through a plain message window (`WindowMessages`), since WPF's `SessionEnding` alone was not enough.
