---
paths:
  - "LetsClip.Services/Media/ClipExporter*.cs"
  - "LetsClip.Services/Media/ExportRunner.cs"
  - "LetsClip.Data/Helpers/SizeBudget.cs"
  - "LetsClip.Services/Integration/DiscordPost.cs"
  - "LetsClip.Desktop/Components/Shared/Media/DiscordChannel*"
  - "LetsClip.Desktop/Components/Shared/Dialogs/SoundboardDialog*"
---

# Copies And Discord

- Copy File is what was recorded without loss; only a crop, a cut out part, a sound pick, the sound alone for Discord or a needed fit encodes. A new copy of a clip sends its last one to the Recycle Bin. The sweep of leftover copies bins only dated names that no details name and no clip matches, since a person may keep videos in a folder called Exports: never widen it.
- A Discord fit is HEVC (`hvc1`) on the graphics card, then H.264, then x264 two pass, stepping down resolution and rate (`SizeBudget`); never Too Long while anything smaller fits. No AV1. Shown sizes and the encoder share `ClipExporter.WeighEncode`.
- AMF exports stay `-quality quality -rc vbr_peak`; only the cloud's light copy takes `balanced` and one B frame (`PlaysAnywhere`), 30 s in 6.4 instead of 8.5 s. A pass ends only after 15 s without progress, 10 s for a graphics card's first and 10 minutes past 95%, where the index moves to the front without a word. A full disk, a folder that refuses and a clip in use end an export at once, never another encoder's turn (`ReasonOf`, `IsEncoderFault`). Frames are thinned with `fps=<rate>:round=up`.
- Sound alone is Ogg Opus for Discord and an `.m4a` for Copy File, copied as recorded unless parts are mixed anew (one turned down, or left out beside two others) or a part is cut out. Only what is encoded for Discord is evened toward -14 LUFS. A save or a copy sounds as the editor played it, its mix limited where the recorder limits (`RecordedLimit`, `CaptureSession.Limiter`), and the cloud's light copy stands in for its clip (`PlaysAnywhere`).
- Upload tries the selection as it is (up to 100 MB as a trial, never where the mix alone fits), then the size the channel took (`DiscordLimit`), then 20 MB. Once Discord itself refused a size (`DiscordRefused`), a trial goes only up to the server step below it, counted in MiB; a dropped line refuses nothing. Discord asking for more than 30 s of patience ends the send instead of holding what waits. With a current cloud copy Discord gets the link alone.
- A webhook Discord calls gone is cleared while the channel name stays, on purpose: Link Stopped Working (`DiscordPost.Gone`). Discord tells the server's name, never the channel's.

**Soundboard**
- Discord lets only a bot add a sound, never the webhook, so the owner pastes the token of a bot of their own once (`SoundboardDialog`). It is kept like the webhook, never shown or logged, and asked for again only after Discord refused it.
- One row and one unlink in Settings hold both. Clips stay with the webhook: a bot sees only the channels its roles may see, none in the owner's server, so clips sent by it would stop arriving.
- Add to Soundboard stands in the editor's menu whenever Discord is connected and connects first where needed (`SoundboardDialog.ConnectAsync`). The browser opens only when the bot's own list of servers gives it neither Create Expressions nor Administrator in the channel's server (`DiscordPost.MayAddSoundsAsync`).
- The bot's invite asks for Create Expressions alone, and that list is read every 2 s for 3 minutes until it holds the right (`InviteAsync`, `JoinedAsync`). Closing the dialog ends the wait and keeps the token. The invite is `/api/oauth2/authorize` like the webhook's sign in, so a stand-in gets it too.
- `SoundboardBot` with `SoundboardServer` is connected, the token alone connects on the next press without a question. A 401 forgets both, a 403 or 404 only the server (`DiscordPost.BotGone`, `CaptureController.ForgetBot`).
- Connecting another server keeps the token alone, the same server keeps both, and so does a webhook called gone. Disconnecting forgets both here and leaves the bot in its server.
- The sound is the selection as the Audio row says, made the way sound alone goes to Discord, and nothing of the clip is saved or changed: a clip that is only in the cloud stays there and is read from its fetched copy (`ExportPanel.SoundSourceAsync`, `cloud.md`). It ends at 5.19 s, since a probe adds Opus's 6.5 ms lead to the length.
- The step goes by the shown length, so 5.2s may be up to 5.25 s.
- Discord's limits are 5.2 s, 512 KB, a name of 2 to 32 characters and 8 sounds without boosts; its codes 30000 to 30999 mean a maximum is reached.
- Discord takes Ogg Opus for a soundboard, as the owner's own server did, so this FFmpeg needs no MP3 encoder. A refusal logs `Failed To Add A Soundboard Sound` with Discord's `Code`.
- Undo deletes the sound with the token and server of its press, whatever is connected by then.
