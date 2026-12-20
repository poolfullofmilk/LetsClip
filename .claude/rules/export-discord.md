---
paths:
  - "LetsClip.Services/Media/ClipExporter*.cs"
  - "LetsClip.Services/Media/ExportRunner.cs"
  - "LetsClip.Data/Helpers/SizeBudget.cs"
  - "LetsClip.Services/Integration/DiscordPost.cs"
  - "LetsClip.Desktop/Components/Shared/Media/DiscordChannel*"
---

# Export And Discord

- Copy File is what was recorded without loss; only a crop, a cut out part, a sound pick, the sound alone or a needed Discord fit encodes. The sweep of leftover exports bins only dated names that no details name and no clip matches, since a person may keep videos in a folder called Exports: never widen it.
- A Discord fit is HEVC (`hvc1`) on the graphics card, then H.264, then x264 two pass, stepping down resolution and rate (`SizeBudget`); never Too Long while anything smaller fits. No AV1.
- AMF exports stay `-quality quality -rc vbr_peak`. A pass ends only after 15 s without progress. Frames are thinned with `fps=<rate>:round=up`.
- Sound alone is Ogg Opus. A re-encoded sound is evened toward -14 LUFS.
- Upload tries the selection as it is (up to 100 MB as a trial), then the size the channel took (`DiscordLimit`), then 20 MB. With a current cloud copy Discord gets the link alone.
- Shown sizes and the encoder share `ClipExporter.WeighEncode`.

## Looks Wrong But Is Not

- A webhook Discord calls gone is cleared while the channel name stays: Link Stopped Working (`DiscordPost.Gone`).
