---
paths:
  - "LetsClip.Services/Capture/ClipSaver.cs"
  - "LetsClip.Services/Capture/SavedSpan.cs"
  - "LetsClip.Services/Capture/ReplayRecorder*.cs"
  - "LetsClip.Services/Capture/Segment*.cs"
  - "LetsClip.Services/Capture/CacheFolders.cs"
  - "LetsClip.Services/Capture/CaptureController.cs"
  - "LetsClip.Desktop/Tray*.cs"
---

# Saves And Record

- A save ends 2 s after the press and keeps exactly its replay length. A press during a save does nothing, one within 2 s of the last is ignored. The copy starts at the press and takes each segment as it closes (`SavedSpan`); when the recording ends meanwhile it is made again up to the real end. It writes a hidden `.LetsClip-<guid>.mp4`, renamed only once FFmpeg reports its end; a leftover is ignored, never deleted. `CacheFolders.Delete` deletes only segments and an export's pass logs, in a GUID folder under the cache.
- The last picture before the start goes onto the clip's first frame (`FFmpeg.HeldPicture`, in cuts and copies through `CopyRangeAsync`), since players drop a picture that starts before the edit list: without it a clip of a still window opens black.
- A clip's index is written in front in one pass: room is reserved (`FFmpeg.IndexInFront`, `-moov_size`, 24 bytes a packet, the measured need at most 11) where that is under 1% of the file, else a second pass moves it (`+faststart`), as the second try of a save or cut does. Encodes always take the second pass.
- MPEG-TS counts time in 33 bits and starts over every 26.5 hours, so a save shifts picture and sound each by the turn its own first segment lies in (`SavedSpan.VideoShift`, `AudioShift`); one shift for both lost the sound of a long session.
- A segment gone or unreadable is skipped and the rest saved, the details holding the length written (`Saved A Short Clip`).
- Free space counts only what spills; a save checks its size plus 50 MB on the clips drive. With that drive gone, Record watches the drive it falls back to.
- Record Until Stopped sits in Save's arrow menu, which then holds Stop and Save. It pins its segments, and a restart, update, Exit, shutdown or sign out saves it first. A press during a start waits up to 15 s (`StartRecordingAsync`). A Stop whose save failed, but for an empty one, keeps the recording and says so, also once its game closed, and the next Stop saves it whole; an Exit tries it once more and goes on. Encoder upgrades and background updates wait for it, and it stops before the drive fills, saying so.
- A Record cut short by a lock, sleep, a dark screen, a monitor change, a new setting or the recorder's end is saved and goes on by itself as a second clip once the same monitor or game process records again within 15 minutes (`Interruption`, `GoOnAsync`). Only Stop, the game closing, a full drive and Exit end it; a background update waits for that (`MayGoOn`). What a Record longer than the replay saved is covered for the next save too.
- Shutdown during a save, a cut, a crop or a folder move answers no and says which (`Saving the recording`, `Saving your clip`, `Moving your clips`), finishes it, then exits (`Tray.EndSession`), through a plain message window (`WindowMessages`), since WPF's `SessionEnding` alone was not enough.
