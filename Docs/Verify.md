# Testing LetsClip

Each test runs once per round, on the final code, and only where the change reaches; publishing reruns nothing that passed.

| Always | |
|---|---|
| `powershell -File ~/.claude/scripts/Check.ps1` | Shared copy (`Sync.ps1 -Check`), build, analyzers, style, CSharpier, Razor, line endings (`git ls-files --eol`: no text file at `w/lf`, `w/mixed` or `w/-text`), comments. Without the script run each by hand |
| Changed words on screen | Title Case for names, sentence case for sentences, a capital after a colon |

| The change touches | Run |
|---|---|
| A screen | The sandbox on those screens: the sweep sizes, every touched control used for real |
| Capture, saves, the replay, the games list | The rows of the test pass that cover it (`Docs/Measure.md`) |
| FFmpeg arguments, encoders, copies, sound, `ClipLibrary`, Clear, a folder move | A measured harness (`Docs/Measure.md`) |
| Discord or the cloud | Stand-ins, never a real channel or the owner's account; then Breaking The Cloud |
| The website, or a style or script it shares with the app | The Website, in headless Edge against the stand-in cloud |
| The updater or installer | The probe (`..\LetsShared\.claude\rules\desktop.md`), then the real install update test (`Docs/Release.md`) |
| The FFmpeg build | `LetsClip.Desktop/FFmpeg/README.md` |

## Sandbox

```
node Tests/cloud.mjs 9400
powershell -File Tests/Sandbox.ps1 Start <root> -Port 9588 -Cloud http://127.0.0.1:9400
powershell -File Tests/Sandbox.ps1 Exit <root>
powershell -File Tests/Sandbox.ps1 Clean <root>
```

- `Start` runs the Debug build on its own folder, beside the owner's copy, and prints its process id; the page is there about 7 s later. A new root gets the five `TestClips`, one dated today and one yesterday, and settings without sound, voice or microphone, signed in to the stand-in only. `-Settings '{"CloudToken":null,"CloudUser":null}'` changes the seed, `-Tray` starts hidden, `-Executable` takes another build, a Release exe too (`LetsClip_v*`, whose folders and signals say `LetsClip`, so `Show` and `Exit` need it again). The cloud's address is a stand-in's by default, running or not, so nothing reaches the real one.
- `Show` brings a hidden one back: a page hidden to the tray suspends and drivers hang, so run each under `timeout`. `Exit` ends it cleanly, never `Stop-Process`: a killed LetsClip can leave AMF stuck. `Clean` empties the Recycle Bin of what was deleted under that root, nothing else. Logs: `<root>\LocalAppData\LetsClip Debug\Logs`.
- Its window sits on the owner's portrait second monitor and takes no focus; with that one off it opens centred on the main one. It shows the hotkey's warning chip, since the owner's copy keeps F10, and hears no sound devices when started from the Claude app, only through `explorer.exe` with its root outside `AppData`: both are expected. To test the hotkey or measure capture, close the owner's copy through `LetsClip.Exit` and start it again after.
- A stand-in app is recorded once the seed names it: `-Settings '{"AddedGames":[{"Key":"standin","Name":"Stand In","IsGame":true}]}'` for `StandIn.exe`, the key being the process name in small letters. Frames count only from a window on a monitor that is on, drawn anew after each `DwmFlush`: one off screen draws 9 times a second and one on a timer reads 48 FPS.
- For a fit or a light copy add a heavy clip before the start: `testsrc2` with `noise=alls=40:allf=t` at 16 to 28 Mbps, `-g 60 -bf 0`.
- Never: press or change a global key, use a real clip instead of a copy, upload or remove a copy with a real cloud link, name a stand-in app like one the owner runs (recording matches by process name), kill an AMF FFmpeg mid run outside the two rows of the test pass that ask for it (use `-frames:v` or `q`, wait 10 s after any kill), use the GPU encoder while the owner plays. A `Start` tests that encoder once (`WarmUpEncoderAsync`), so while the owner's copy records keep the build's `FFmpeg\ffmpeg.exe` renamed for its first seconds. Every test FFmpeg has a time limit. Say so when a test touched the owner's clipboard.
- Lock, sleep and display changes go to the sandbox's `.NET-BroadcastEventWindow` (`WM_WTSSESSION_CHANGE` 7 and 8, `WM_POWERBROADCAST` 4 and 7, `WM_DISPLAYCHANGE`); a real mode change only with the owner's go ahead. With the displays asleep the display hold stops recording. A shutdown is `WM_QUERYENDSESSION` to its windows: one must answer 0 while a save, cut, crop, Record or folder move runs. A save without the page is `WM_HOTKEY` (`0x312`, 1) to its message window.
- To see monitor mode without recording, rename the build's `FFmpeg\ffmpeg.exe`. A stand-in game that outlives a script runs as its own background task. The tray menu is native and checked by hand.
- On the work laptop a sandbox from the session's process tree ignores `WEBVIEW2_*`: start a self contained Release publish through a `.cmd` or `.vbs` that `explorer.exe` opens (a Debug exe loses `DOTNET_ROOT` there), kept behind the owner's windows with `SetWindowPos` to `HWND_BOTTOM`, `SWP_NOACTIVATE`.

## Driving The Page

`Tests/cdp.mjs` works on LetsClip and on Edge alike:

```js
import { connect, pause } from "<repo as file URL>/Tests/cdp.mjs";
const page = await connect(9588);
await page.until(`document.querySelector(".clip-card")`);
await page.go("Settings");
await page.press(page.byText("Edit Games and Apps"));
await page.size(1600, 845);
const height = await page.run(`return document.querySelector(".mud-appbar").offsetHeight;`);
await page.shot("clips.png");
console.log(page.errors);
page.end();
```

Also `hover`, `click`, `drag`, `key`, `type`, `text`, `byLabel`, `boxOf`, `move`, `send`. Elements are JavaScript expressions. Errors must stay empty. Pages: `Clips` by default, `Settings` (Recording), `Settings/1` (Saving), `Settings/2` (Sharing), `Settings/3` (Audio).

- Presses are real mouse events: a `MudSelect`, a preview and a drag need them. The preview starts only when the pointer itself moves, not when a card slides under it: wait out a blend (about 0.7 s) first. A screenshot moves the pointer off a card and ends its preview, unless a press holds its bar. Two calls of `boxOf` can scroll between them, so take the boxes last.
- `size` lasts while its connection is open and undoes the zoom `FitToScreen` gives on a small monitor. Media queries are read again only when a size starts or ends, and its pictures are resampled: check scales and scrollbar edges at the window's own size.
- Full screen is refused (`not granted`) to a driver's press while another window is in front: put the window topmost and click it for real (`SetCursorPos`, `mouse_event`).
- A card dragged out starts Windows' own drag at the real pointer: stop `dragstart` on `document.documentElement` first.
- The file picker behind Browse takes a path through `WM_SETTEXT` on control 1148 and a click on 1, the folder picker behind Change on its Edit 1152; the page gets no events meanwhile.
- `-p:Version=0.9 -p:BaseOutputPath=<scratch>\` builds a Debug copy that shows the Update dialog.
- Sweep at `1920 x 1009`, `1600 x 845` and `1264 x 680`; the window allows down to about `1264 x 500`. Read texts and measure rects before taking pictures, which cost far more to read; zoom 4 to 6 times on alignment, shadows and radii. No sideways scroll, nothing past its panel, no wrapping label, no overlap, dots only on long names. False alarms: shapes inside one SVG icon, the joined Games and Apps buttons (1 px).
- Before and after: run the same pictures on both builds and count pixels that differ. A before build comes from the index (`git checkout-index -a --prefix=<scratch>\`, FFmpeg copied in, built there), never from a copied `bin`, whose `staticwebassets.runtime.json` serves the worktree's `wwwroot`.
- Trackpads and their momentum only the owner can check.

## Stand-Ins

- `Tests/cloud.mjs` answers sign in (PKCE, `refresh-N` keys renewed), listing, `PUT` whole or in blocks, blocks copied from another blob, `GET` with ranges, `HEAD` and `DELETE`, all in memory. A second sandbox on the same stand-in finds the first one's clips and gives its own copies their links, so start it anew for one. `/_state` lists its blobs, `/_seen` the requests since the last look, `/_drop?match=` deletes, `/_set?denied=1&expired=1` refuses sign ins and keys. `POST /_rules` takes `[{ method, match, times, ... }]`, each doing one of `status`, `drop`, `hang`, `wait` (ms), `rate` (bytes a second), `after` (bytes, then the line drops) or `storedThenDrop`. It serves the website too, `http://127.0.0.1:9400/clips/gallery`, once a sandbox synced.
- What only real storage can show needs the owner's yes first: a test blob with an Azure CLI token (`az account get-access-token --resource https://storage.azure.com/`), never a clip of theirs.
- Its Discord knows `Authorization: Bot bot-…`, anything else answers 401. `GET /oauth2/authorize?scope=bot&permissions=<rights>` lets the bot into the server `guild_id`, 1001 without one, and only with View Channels (1024) does `/v10/guilds/<id>/channels` name the channels 2001, 2002 and 2004. `POST /v10/channels/<id>/messages` answers 403 without that right and 404 for another channel, and `/_messages` lists what came since the last look, with each file's name and size. `/_sounds` lists the soundboard with its bytes, and what is no Ogg gets 400. A 413, 429 or 500 is a `status` rule, which may carry Discord's `code` (30045 for a full soundboard).
- .NET asks a dropped `GET` or `DELETE` again three times by itself, so drop those with `times: 4`.
- Connecting Discord opens the stand-in's invite in the owner's real browser, a page that closes itself, unless the bot was let in before; the dialog's link opens Discord's own site. Start the sandbox with `HTTPS_PROXY=http://127.0.0.1:9` in the shell so no real host is reached, and type a made up token, `bot-abc.def.ghi` for one the stand-in knows.

## The Website

Edge runs as `msedge --headless=new --guest --disable-sync --remote-debugging-port=<port> --user-data-dir=<scratch>`. **Never without `--guest`: a fresh profile signs in with Windows' own account by itself and starts to sync.** Look at `gallery` and a link at `1920 x 1009`, `1264 x 680` and as a phone (`page.size(390, 844, { deviceScaleFactor: 3, mobile: true })`), beside the app at the same size: the same clip, card, menu and tooltip match to the pixel.

- Signed in: sort, filter, search, a card's menu, the preview with its volume and bar, the picture flying to the player and back, Back and Forward, the tab left for a minute; then by keys alone.
- A link signed in and out: Download, Get LetsClip, Copy Link, Share on a phone, the title and picture a chat reads.
- The editor on every size, by mouse and by touch: a cut, a cut out part, a crop, a level, Cancel, Back while it saves, Undo, a name, Remove From Cloud and its Undo. After any change to `Save.js`, `Mp4.js` or `ClipLibrary.PartsAsync`: `node Tests/edit.mjs <the new root's clips folder>` before a sandbox's start makes a clip, which goes up like one by itself, and `node Tests/edit.mjs <its link>` saves it seven ways and compares each with its source, picture, sound and Undo, since a wrong save loses the clip. A real iPhone only the owner can check.
- Trouble, each alone, since it changes the stand-in for everyone: an expired key, a refused sign in and listing, a missing picture, a slow or missing video, an empty cloud, storage busy or gone.
- Without popovers, anchors, view transitions, a canvas filter, a clipboard or any script the clip still plays.
- Press the page once before judging sound. Headless Edge refuses full screen, so check its controls with a simulated one.

## Breaking The Cloud

After any change to an upload, removal or sync, run `ExportRunner`, `CloudUpload` and `SyncCloudAsync` against the stand-in with rules. Storage and `cloud-leftovers.txt` both end empty each time.

- Storage busy twice, the line dropped once on the video, the page refused, the answer lost offline, a cancel mid upload, a process killed mid upload
- A removal refused at the video, then at a later blob, with a sync before and after
- The line dropped in the middle of a page a sync reads to rewrite it: the sync goes on to the next clip, and the next one writes it
- A replaced copy whose removal fails, Discord refusing the link, a removal while Undo still shows, a restore from the bin over a minute after
- By itself: a copy whose details get `"UploadsItself":true` and a `RecordedAt` of 3 hours ago goes up within a minute and without a word; one named, cut, younger or without the mark stays. It gives way to a pressed upload, to its own editor and to `StandIn.exe`, and goes up after
- A clip cut, renamed and removed on the website: the PC's card follows at the next sync (close the window and `Show` it), never as a `(2)`
- On screen, with a crop, whose save takes seconds: leave the editor 1.2 s after Save, Upload and Send, on a clip here, a cloud clip while it downloads and one over 5 minutes

## A Sweep By Reviewers

- Give them a frozen copy (`git checkout-index`, FFmpeg copied in, built once), so the checkout stays free, and one area each with the real logs and settings, masked. `flow` and `screen` reviewers get a sandbox of their own.
- A second reviewer must try to refute every finding: about one in fourteen fell, and most proposals got better.
- One area with its second reviewer costs 6 to 7% of a five hour window on Opus at max effort. Write each result to disk the moment it lands: a run stopped halfway has reported nothing.
