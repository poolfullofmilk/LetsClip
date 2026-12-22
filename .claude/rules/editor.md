---
paths:
  - "LetsClip.Desktop/Components/Pages/ClipEditor*"
  - "LetsClip.Desktop/Components/Shared/Media/ExportPanel*"
  - "LetsClip.Desktop/wwwroot/JS/Editor.js"
  - "LetsClip.Desktop/wwwroot/CSS/Editor.css"
  - "LetsClip.Services/Media/ClipLibrary*.cs"
  - "LetsClip.Services/Media/FFmpeg.cs"
  - "LetsClip.Services/Media/MediaProbe.cs"
  - "LetsClip.Services/Media/Mp4Index.cs"
  - "LetsClip.Data/Helpers/TrimRange.cs"
  - "LetsClip.Data/ViewModels/PacketMap.cs"
---

# Editor

- Trim points are frame starts, read from the MP4's own index (`Mp4Index`) exactly as ffprobe lists them, edit list and pre-roll included. Anything unusual (fragmented, several edits, another codec than H.264, HEVC and AAC, a length the header probe disagrees with) takes ffprobe's listing instead, which reads the whole file; Set Cut End Here takes the next frame's start, and the player seeks half a millisecond inside each edge. The header probe reads 100 KB past the index (`HeaderBytes`), enough for what LetsClip asks of it.
- A lossless cut is `-ss` before `-i` with `-c copy`, the pre-roll hidden by the MP4 edit list, starting 1 ms early (`TrimRange.EdgeMargin`), no `-shortest`, the last frame capped with `setts`. A part from the very start has no `-ss` (`FFmpeg.PartOf`), which would jump to the first picture and lose the sound before it, and a length counts from 0 even where the picture starts later (`MediaProbe`). Encodes read with `-noaccurate_seek` and filters that keep the frame on screen (`KeptFilters`, `ShownSince`), or a still window's cut had no picture.
- Reading a clip starts without FFmpeg's look at its streams (`FFmpeg.TrustHeader`), which read tens of megabytes of a heavy clip first: pictures, waves, copies, cuts, loudness and Discord fits. Never where the clip's own pace goes on into an encode (crop, cut out part, Shrink Clips): uneven frames then reach the encoder without a rate. Those take `FFmpeg.OwnTimes` alone, which every `PartOf` has, since `-ss` otherwise adds the file's start and cuts a silent clip whose picture starts late up to 0.5 s off.
- Every save over a clip is one `File.Replace` once the probed length matches (`SaveOverAsync`), its details written in one step before the old file leaves (`ReplaceClipAsync`). Meanwhile the clip is marked (`Clips.StartSaving`): nothing else may rename, change or shrink it, the hidden page stays awake (`ClipEditor.IsReplacing`), Exit waits and a folder change is refused. A crop always encodes at the clip's own bits per pixel (`ReencodeAsync`, `RunRemadeAsync`).
- A cut out part (`GapStart`, `GapEnd`) always encodes, with simple filters, since `filter_complex` loses track names (`KeptFilters`).
- The name is locked while the clip downloads, saves, exports, uploads or renames its link (`CanRename`), and an exporting clip cannot change (`Changeable`). A press that leaves the name field ends first (`letsClip.released`), then the clip is renamed, or the new page would swallow it. The rename waits for an Undo pressed from that field and, before the address changes, for an open question, since a new address closes every dialog. Leaving the editor or opening another clip meanwhile wins over the rename (`LiftPicture`, `_panelKey`), and every step waits for the new path (`SettledPathAsync`).
- Every visit starts anew (`StartPicks`): whole clip, nothing picked, only the preview's volume remembered. Each clip gets its own `_lifetime` and keyed `ExportPanel`.
- The player sounds the way the Audio row says (`PlaySoundAsync`). As recorded it plays the clip's mix. With a part muted or turned down, at the levels a save would use (`ClipExporter.LevelsOf`), every part's track is copied into Thumbnails once (`EnsureTrackAsync`, about 30 ms) and plays in an `<audio>` of its own beside the silent video. The mix plays on until the parts run in step, and `follow` in `Editor.js` keeps them within about 25 ms by a slightly changed speed. The preview's volume reaches all of them through `applySound`, which multiplies it with their `data-level`.
- One filled button does everything left (`ExportPanel.NextText`): Save, Upload, Send, less what is done or not possible; when nothing is left it copies the link or file. Shorter steps sit in the More menu beside it (`SharingSteps`, `FileSteps`). With anything changed every step saves first, and leaving the editor never drops what follows (`PassOnSavedAsync`).
- A clip over Longest Cloud Clip shows `Over 30s Limit`, a chip that only tells, and uploads like any other after one question (`CloudUpload.QuestionBefore`), in a card's menu too. The longest choice of that setting is the hard limit: past it the chip names it and nothing uploads (`CloudUpload.Fits`).
- Undo gives back the file that save replaced (`UndoSaveAsync`); Restore Original gives the first recording. The Undo of a save stays on Clips after Back, its snackbar keyed by the clip's path, and goes once that clip is renamed, deleted or uploaded or any clip is opened. The only questions left are for a clip over the cloud limit and a cloud copy about to be replaced, asked as one.
- The editor has no header: Back and the name stand over Details, which takes the width the clip leaves, up to half the page.
- The filmstrip comes from one read (`StripOfOneRead`) of the first picture and the keyframes, or of every frame under 2 s and where that gives nothing, since a cut can hold no keyframe. The first picture comes once more after the end, so the last keyframe fills up to there: `tpad` by time pads nothing on uneven frames, whose rate `TrustHeader` leaves unknown, and left the end black. Above 2 minutes it takes a seek a cell (`StripOfSeeks`).
- A video that fails is loaded once more by itself where it stopped (`_failedAt`), a cloud clip from its copy. Failing there again shows the notice, whose Try Again starts a clip on this PC from the beginning, so the part before the damage can still be cut.
- Escape in Cut Start or Cut End gives the old time back in the page itself (`putTimeBack`), since the field's blur reaches Blazor before the key does.
- Resting on a card for 250 ms reads the clip ahead (`ClipLibrary.PrepareAsync`), so the editor opens whole; pressed at once it starts from what the list knows (`Listed`). `ShareAsync` makes each picture once.
- The window takes the clip's colours from one blurred 160 x 90 canvas, half grey (`letsClip.tint`), never a live blur.

## Looks Wrong But Is Not

- A clip holds up to a second of hidden pre-roll, so a short selection's Size reads high and a still window's video can end before its audio.
- The probe reads the nominal rate, so a 32 FPS game reads 60.
- Save Crop takes seconds, Save Cut is instant. Restore Original hides while a cloud copy exists.
- Thumbnails use `-noaccurate_seek` without `-skip_frame nokey`, which left short cuts bare.
- The player's address is set once per load (`VideoUrl`), since a changed `src` starts over; a reload goes on where it was (`left` in `Editor.js`).
- The video's own volume is 0 while its parts play, and `volumechange` puts it back there, since the arrow keys raise it in full screen. Web Audio would give silence, since the mapped folders deny CORS.
- The player is `object-fit: cover` with no background, or a hairline shows, except in full screen, where it is `contain`, like the website. The playhead, the stop at the selection's end and the jump over a cut out part follow the video's own frames while it plays (`letsClip.nextFrame`), also every 100 ms where a still part shows none and at the very moment the selection ends; `requestAnimationFrame` serves only seeks and pauses.
- The trim frame is padding and a spread on `--device-pixel`, never borders; `--grabber` is nearly the panel's grey on purpose.
- Shrink Clips skips clips under 4 Mbps and cloud copies. A file the Recycle Bin cannot hold is deleted for good without a dialog, the owner's pick.
