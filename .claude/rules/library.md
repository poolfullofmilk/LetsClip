---
paths:
  - "LetsClip.Services/Media/ClipLibrary*.cs"
  - "LetsClip.Services/Media/FFmpeg.cs"
  - "LetsClip.Services/Media/MediaProbe.cs"
  - "LetsClip.Services/Media/Mp4Index.cs"
  - "LetsClip.Data/Helpers/TrimRange.cs"
  - "LetsClip.Data/Helpers/ClipNames.cs"
  - "LetsClip.Desktop/Components/Shared/Dialogs/MoveDialog*"
  - "LetsClip.Desktop/Components/Shared/Media/DeletedClips*"
---

# Clips On Disk, Cuts And Pictures

**Files**
- A clip is `<source> yyyy-MM-dd HH-mm-ss.mp4` or its given name, its details `.Details\<file name>.json`, matched by name and size. One renamed in Explorer adopts them by size and write time within 2 s (`ClipLibrary.Adopt`).
- Another clips folder counts at once, so new clips land there, then everything moves in two passes round the saves still running (`MoveClipsAsync`), and the Clips page forgets its list, whose pictures are named by the old paths (`Clips.ForgetList`). A sync, Exit and shutdown wait for it; what a cut off move, a gone drive or a file in use left behind follows at the next start with room for it (`MovingFrom`). A clip lands on the card a sync already listed with its link, and one that already stands there with the same details, since somebody copied the folder first, stays in the old one instead of doubling.
- With the clips folder gone or refusing to be written (a full drive is not that), saves land in `Videos\LetsClip` (`FindFolder`, `ShownFolder`), with a chip in the app bar and Settings, which asks `IsUnavailable`, not `IsFallback`, since Controlled Folder Access can refuse `Videos\LetsClip` itself. Once it is back, or at the next start, only those go home (`ClipMetadata.Away`, `BringHomeAsync`).
- Every save over a clip is one `File.Replace` once the probed length matches (`SaveOverAsync`), its details written in one step before the old file leaves (`ReplaceClipAsync`). Meanwhile the clip is marked (`Clips.StartSaving`): nothing else may rename or change it, the hidden page stays awake (`ClipEditor.IsReplacing`), Exit waits and a folder change is refused.
- The original passes through `.Originals` into the Recycle Bin. A clip a crash left only there comes back at the next start (`ReturnSetAside`), and nothing is swept until it could.
- Undo gives back the file that save replaced (`UndoSaveAsync`), found in the bin by its size and write time. One that failed puts it back there and is offered again.
- Recently Deleted reads the bin's `$I` records and moves the `$R` file home. A file whose card is still there, as after an upload, is not listed. Clear deletes for good only the listed clips, their details, their originals (`IsOriginalOf`) and every recycled copy from `Exports` with a dated or a clip's name (`ClearDeleted`). A file the bin cannot hold is deleted for good without a dialog, the owner's pick.
- A clip or details file another program holds open is not a broken one (`ClipLibrary.IsHeld`): held details are never written over, and the clip is read again with the next list.

**Cutting**
- Trim points are frame starts read from the MP4's own index (`Mp4Index`) exactly as ffprobe lists them, edit list and pre-roll included. Anything unusual (fragmented, several edits, another codec than H.264, HEVC and AAC, a length the header disagrees with) takes ffprobe's listing, which reads the whole file. The header probe reads 100 KB past the index (`HeaderBytes`).
- What was read is remembered by size and write time, never by path (`MediaProbe.KeyOf`), so a save checked under its temporary name shows without a second read.
- A lossless cut is `-ss` before `-i` with `-c copy`, the pre-roll hidden by the edit list, starting 1 ms early (`TrimRange.EdgeMargin`), no `-shortest`, the last frame capped with `setts`, which must name `pts` and `dts` beside the duration, or it sets both alike and scrambles B frames. A copy runs like an encode (`RunPassAsync`), so no length is too long. A part from the very start has no `-ss` (`FFmpeg.PartOf`), which would jump to the first picture and lose the sound before it. A length counts from 0 even where the picture starts later (`MediaProbe`).
- A cut out part (`GapStart`, `GapEnd`) always encodes, with simple filters, since `filter_complex` loses track names (`KeptFilters`). A crop always encodes at the clip's own bits per pixel (`ReencodeAsync`, `RunRemadeAsync`). Encodes read with `-noaccurate_seek` and filters that keep the frame on screen (`KeptFilters`, `ShownSince`), or a still window's cut had no picture.
- `FFmpeg.TrustHeader` skips FFmpeg's look at the streams, which read tens of megabytes of a heavy clip first: for pictures, waves, copies, cuts, loudness and Discord fits. Never where the clip's own pace goes on into an encode (crop, cut out part), since uneven frames then come without a rate. Those take `-seek_timestamp 1` alone, which every `PartOf` has: `-ss` otherwise adds the file's start and cuts a silent clip whose picture starts late up to 0.5 s off.

**Pictures**
- A clip's pictures, waveform and sound tracks are named by path, size and write time. The sound tracks of a clip whose Audio was changed (`.track1.mp4`) go at a start an hour later.
- The filmstrip comes from one read (`StripOfOneRead`) of the first picture and the keyframes, or of every frame under 2 s and where that gives nothing. The first picture comes once more after the end, so the last keyframe fills up to there: `tpad` by time pads nothing on uneven frames. Above 7 minutes `noise=drop` leaves out every keyframe further than 11 s before a cell, unread by the decoder, since OBS writes them 8.3 s apart at 30 FPS.
- A card makes its own missing picture once it is drawn, four at a time (`ClipCard.MakePictureAsync`); nothing is made for a card never seen.
- Resting on a card for 250 ms reads the clip ahead (`PrepareAsync`), so the editor opens whole; pressed at once it starts from what the list knows (`Listed`). `ShareAsync` makes each picture once.

**Looks wrong but is not**
- A clip holds up to a second of hidden pre-roll, so a short selection's Size reads high and a still window's video can end before its audio.
- The probe reads the nominal rate, so a 32 FPS game reads 60.
- Thumbnails use `-noaccurate_seek` without `-skip_frame nokey`, which left short cuts bare.
