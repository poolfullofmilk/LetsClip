---
paths:
  - "LetsClip.Services/Media/ClipExporter*.cs"
  - "LetsClip.Services/Media/ExportRunner.cs"
  - "LetsClip.Data/Helpers/SizeBudget.cs"
  - "LetsClip.Services/Integration/DiscordPost.cs"
  - "LetsClip.Desktop/Components/Shared/Media/DiscordChannel*"
---

# Copies And Discord

- Copy File is what was recorded without loss; only a crop, a cut out part, a sound pick, the sound alone for Discord or a needed fit encodes. A new copy of a clip sends its last one to the Recycle Bin. The sweep of leftover copies bins only dated names that no details name and no clip matches, since a person may keep videos in a folder called Exports: never widen it.
- A Discord fit is HEVC (`hvc1`) on the graphics card, then H.264, then x264 two pass, stepping down resolution and rate (`SizeBudget`); never Too Long while anything smaller fits. No AV1. Shown sizes and the encoder share `ClipExporter.WeighEncode`.
- AMF exports stay `-quality quality -rc vbr_peak`; only the cloud's light copy takes `balanced` and one B frame (`PlaysAnywhere`), 30 s in 6.4 instead of 8.5 s. A pass ends only after 15 s without progress, 10 s for a graphics card's first and 10 minutes past 95%, where the index moves to the front without a word. A full disk, a folder that refuses and a clip in use end an export at once, never another encoder's turn (`ReasonOf`, `IsEncoderFault`). Frames are thinned with `fps=<rate>:round=up`.
- Sound alone is Ogg Opus for Discord and an `.m4a` for Copy File, copied as recorded unless parts are mixed anew (one turned down, or left out beside two others) or a part is cut out. Only what is encoded for Discord is evened toward -14 LUFS. A save or a copy sounds as the editor played it, its mix limited where the recorder limits (`RecordedLimit`, `CaptureSession.Limiter`), and the cloud's light copy stands in for its clip (`PlaysAnywhere`).
- Upload tries the selection as it is (up to 100 MB as a trial, never where the mix alone fits), then the size the channel took (`DiscordLimit`), then 20 MB. Once Discord itself refused a size (`DiscordRefused`), a trial goes only up to the server step below it, counted in MiB; a dropped line refuses nothing. Discord asking for more than 30 s of patience ends the send instead of holding what waits. With a current cloud copy Discord gets the link alone.
- A webhook Discord calls gone is cleared while the channel name stays, on purpose: Link Stopped Working (`DiscordPost.Gone`). Discord tells the server's name, never the channel's.
