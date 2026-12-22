---
paths:
  - "LetsClip.Services/Media/ClipExporter*.cs"
  - "LetsClip.Services/Media/ExportRunner.cs"
  - "LetsClip.Data/Helpers/SizeBudget.cs"
  - "LetsClip.Services/Integration/DiscordPost.cs"
  - "LetsClip.Desktop/Components/Shared/Media/DiscordChannel*"
---

# Export And Discord

- Copy File is what was recorded without loss; only a crop, a cut out part, a sound pick, the sound alone for Discord or a needed fit encodes. The sweep of leftover exports bins only dated names that no details name and no clip matches, since a person may keep videos in a folder called Exports: never widen it.
- A Discord fit is HEVC (`hvc1`) on the graphics card, then H.264, then x264 two pass, stepping down resolution and rate (`SizeBudget`); never Too Long while anything smaller fits. No AV1.
- AMF exports stay `-quality quality -rc vbr_peak`. A pass ends only after 15 s without progress, 10 s for a graphics card's first and 10 minutes past 95%, where the index moves to the front without a word. A full disk ends an export at once, never another encoder's turn (`IsEncoderFault`). Frames are thinned with `fps=<rate>:round=up`.
- Sound alone is Ogg Opus for Discord and a lossless `.m4a` for Copy File, encoded only where a part is cut out, never with the picture. A re-encoded sound is evened toward -14 LUFS.
- Upload tries the selection as it is (up to 100 MB as a trial, never where the mix alone fits), then the size the channel took (`DiscordLimit`), then 20 MB. Discord asking for more than 30 s of patience ends the send instead of holding what waits. With a current cloud copy Discord gets the link alone.
- Shown sizes and the encoder share `ClipExporter.WeighEncode`.

## Looks Wrong But Is Not

- A webhook Discord calls gone is cleared while the channel name stays: Link Stopped Working (`DiscordPost.Gone`).
