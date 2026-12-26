---
paths:
  - "LetsClip.Desktop/Components/Pages/ClipEditor*"
  - "LetsClip.Desktop/Components/Shared/Media/ExportPanel*"
  - "LetsClip.Desktop/Components/Shared/Media/TrimField*"
  - "LetsClip.Desktop/wwwroot/JS/Editor.js"
  - "LetsClip.Services/Integration/Site/Edit.js"
  - "LetsClip.Desktop/wwwroot/CSS/Editor.css"
---

# Editor

How a cut, a crop and the filmstrip are made: `library.md`. The website's editor (`website.md`) runs the same `Editor.js` and `Editor.css` with its own markup, so a change here is made and looked at there too.

- Every visit starts anew (`StartPicks`): whole clip, nothing picked, only the preview's volume remembered. Each clip gets its own `_lifetime` and keyed `ExportPanel`.
- No header: Back and the name stand over Details, which takes the width the clip leaves, up to half the page. Values on the right follow a drag live. Drags call Blazor one at a time, the newest waiting (`OnRanging`, `OnCropping`).
- One filled button does everything left (`ExportPanel.NextText`): Save, Upload, Send, less what is done or not possible; when nothing is left it copies the link or file. Shorter steps sit in the More menu beside it (`SharingSteps`, `FileSteps`). With anything changed every step saves first, and leaving the editor never drops what follows (`PassOnSavedAsync`), not even while the clip is still fetched from the cloud for it (`FetchAsync`). A save ends a Remove From PC that still waits for its Undo (`Clips.KeepHere`), or the new file would go to the bin. Only Add to Soundboard saves nothing (`SoundboardAsync`, `export-discord.md`). The panel shows a copy's or upload's progress, so the app bar's chip stays away while that clip's editor is open (`ExportChip`).
- An upload the owner presses asks nothing but whether a cloud copy may be replaced (`ExportPanel.MayUploadAsync`). Over 5 minutes (`LongestSeconds`, no setting) a chip names that limit and nothing uploads (`CloudUpload.Fits`); an upload by itself knows no such limit (`cloud.md`).
- The Undo of a save comes when the upload or send behind it has ended, unless the cloud then holds the clip, and never to a hidden window (`ExportPanel.OfferUndoAsync`). It stays on Clips after Back, its snackbar keyed by the clip's path, and goes once that clip is renamed, deleted or uploaded or any clip is opened.
- The name is locked while the clip downloads, saves, exports or uploads (`CanRename`), and an exporting clip cannot change (`Changeable`). A press that leaves the name field ends first (`letsClip.released`), then the clip is renamed, or the new page would swallow it. The rename waits for an Undo pressed from that field and, before the address changes, for an open question, since a new address closes every dialog. It moves nothing on screen (`GoOnAsync`, `OnlyRenamed`): a clip streamed from the cloud keeps its player, one on this PC is swapped under its held frame, and no control locks. Leaving or opening another clip meanwhile wins over the rename (`LiftPictureAsync`, `_panelKey`), and every step waits for the new path (`SettledPathAsync`).
- Set Cut End Here takes the next frame's start, and the player seeks half a millisecond inside each edge. Escape in Cut Start or Cut End gives the old time back in the page itself (`putTimeBack`), since the field's blur reaches Blazor before the key does.
- A set or typed edge past the other one opens that one to the clip's start or end and drops a cut out part it passes (`place`). Arrows and handles stop there.
- The player sounds the way the Audio row says (`PlaySoundAsync`). With a part muted or turned down, at the levels a save would use (`ClipExporter.LevelsOf`), every part's track is copied into Thumbnails once (`EnsureTrackAsync`, about 30 ms) and plays in an `<audio>` of its own beside the silent video. The mix plays on until the parts run in step, and `follow` in `Editor.js` keeps them within about 25 ms by a slightly changed speed. The preview's volume reaches all through `applySound`, which multiplies it with their `data-level`.
- A video that fails is loaded once more by itself where it stopped (`_failedAt`), a cloud clip from its copy. Failing there again shows the notice, whose Try Again starts a clip on this PC from the beginning, so the part before the damage can still be cut.
- The window takes the clip's colours from one blurred 160 x 90 canvas, half grey (`letsClip.tint`), never a live blur.

**Looks wrong but is not**
- A save shows its bar and Cancel once it takes over a second, whatever its kind (`s_quickSave`), and its time left counts from the press.
- After a save the old filmstrip stays until the new one fades over it, but the sound line goes at once, since a new one would pop over the old.
- The crop box hangs on the video (`--picture`) and needs `position-visibility: always`, since the video is hidden while a frame is held.
- The player's address is set once per load (`VideoUrl`), since a changed `src` starts over; a reload goes on where it was (`left` in `Editor.js`).
- The video's own volume is 0 while its parts play, and `volumechange` puts it back there, since the arrow keys raise it in full screen. Web Audio would give silence, since the mapped folders deny CORS.
- The player is `object-fit: cover` with no background, or a hairline shows, except in full screen, where it is `contain`, like the website. The playhead, the stop at the selection's end and the jump over a cut out part follow the video's own frames (`nextFrame` in `Editor.js`), also every 100 ms where a still part shows none and at the moment the selection ends; `requestAnimationFrame` serves seeks, pauses and a start until the first picture is there (`state.flows`): Safari starts its picture reports anew whenever the last request is taken back, so the 100 ms timer alone let the time jump while a clip loaded. A clip that opens at 0 is not seeked.
- The trim frame is padding and a spread on `--device-pixel`, never borders; `--grabber` is nearly the panel's grey on purpose.
