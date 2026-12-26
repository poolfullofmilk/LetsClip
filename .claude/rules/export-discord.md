---
paths:
  - "LetsClip.Services/Media/ClipExporter*.cs"
  - "LetsClip.Services/Media/ExportRunner.cs"
  - "LetsClip.Data/Helpers/SizeBudget.cs"
  - "LetsClip.Services/Integration/DiscordPost.cs"
  - "LetsClip.Desktop/Components/Shared/Media/DiscordAccount*"
  - "LetsClip.Desktop/Components/Shared/Dialogs/DiscordDialog*"
---

# Copies And Discord

- Copy File is what was recorded without loss; only a crop, a cut out part, a sound pick, the sound alone for Discord or a needed fit encodes. A new copy of a clip sends its last one to the Recycle Bin. The sweep of leftover copies bins only dated names that no details name and no clip matches, since a person may keep videos in a folder called Exports: never widen it.
- A Discord fit is HEVC (`hvc1`) on the graphics card, then H.264, then x264 two pass, stepping down resolution and rate (`SizeBudget`); never Too Long while anything smaller fits. No AV1. Shown sizes and the encoder share `ClipExporter.WeighEncode`.
- AMF exports stay `-quality quality -rc vbr_peak`; only the cloud's light copy takes `balanced` and one B frame (`PlaysAnywhere`), 30 s in 6.4 instead of 8.5 s. A pass ends only after 15 s without progress, 10 s for a graphics card's first and 10 minutes past 95%, where the index moves to the front without a word. A full disk, a folder that refuses and a clip in use end an export at once, never another encoder's turn (`ReasonOf`, `IsEncoderFault`). Frames are thinned with `fps=<rate>:round=up`.
- Sound alone is Ogg Opus for Discord and an `.m4a` for Copy File, copied as recorded unless parts are mixed anew (one turned down, or left out beside two others) or a part is cut out. Only what is encoded for Discord is evened toward -14 LUFS. A save or a copy sounds as the editor played it, its mix limited where the recorder limits (`RecordedLimit`, `CaptureSession.Limiter`), and the cloud's light copy stands in for its clip (`PlaysAnywhere`).
- Upload tries the selection as it is (up to 100 MB as a trial, never where the mix alone fits), then the size the channel took (`DiscordLimit`), then 20 MB. Once Discord itself refused a size (`DiscordRefused`), a trial goes only up to the server step below it, counted in MiB; a dropped line refuses nothing. Discord asking for more than 30 s of patience ends the send instead of holding what waits. With a current cloud copy Discord gets the link alone.

**The bot**
- One bot of the owner's own sends the clips, the links and the sounds, since a webhook adds no sound. Its token is pasted once (`DiscordDialog`), never shown or logged, and asked for again only after Discord refused it or a disconnect.
- `DiscordBot` with `DiscordServer` is connected (`UserSettings.HasDiscord`), with `DiscordChannel` too a clip can be sent (`DiscordTarget`). The token alone connects on the next press without a question.
- `DiscordPost.ConnectAsync` takes the first server whose entry in the bot's own list holds all `Rights` or Administrator. Otherwise it hands out the bot's invite once and reads that list every 2 s for 3 minutes. The invite names the server the bot is in already, where authorizing again widens its role, and is `/api/oauth2/authorize`, so a stand-in gets it too.
- That list knows nothing of a channel's own permissions and the list of channels names only what the bot may view, so a private channel shows up only once its role was added to that channel in Discord.
- `DiscordPost.Lost` hands out what the settings lose: a 401 takes the token and the server, a 403 or 404 for the soundboard or the channels and an empty list of channels the server, a refused clip or link the channel alone. The server's name stays on purpose: Bot Stopped Working. A picked channel that left the list goes too (`DiscordAccount`).
- While the browser is waited for there is no unlink, or an invite accepted later would connect again. Disconnecting leaves the bot in its server.

**Soundboard**
- Add to Soundboard stands in the editor's menu whenever Discord is connected, with or without a channel.
- The sound is the selection as the Audio row says, made the way sound alone goes to Discord, and nothing of the clip is saved or changed: a clip that is only in the cloud stays there and is read from its fetched copy (`ExportPanel.SoundSourceAsync`, `cloud.md`). It ends at 5.19 s, since a probe adds Opus's 6.5 ms lead to the length.
- The step goes by the shown length, so 5.2s may be up to 5.25 s.
- Discord's limits are 5.2 s, 512 KB, a name of 2 to 32 characters and 8 sounds without boosts; its codes 30000 to 30999 mean a maximum is reached.
- Discord takes Ogg Opus for a soundboard, as the owner's own server did, so this FFmpeg needs no MP3 encoder. A refusal logs `Failed To Add A Soundboard Sound` with Discord's `Code`.
- Undo deletes the sound with the token and server of its press, whatever is connected by then.
