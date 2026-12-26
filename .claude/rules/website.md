---
paths:
  - "LetsClip.Services/Integration/Site/**"
  - "LetsClip.Services/Integration/CloudUpload.Site.cs"
  - "LetsClip.Desktop/wwwroot/JS/Shared.js"
  - "LetsClip.Desktop/wwwroot/JS/Editor.js"
  - "LetsClip.Desktop/wwwroot/CSS/**"
  - "LetsShared.Look/wwwroot/**"
---

# Website

- `CloudUpload.Site.cs` packs `Integration/Site` with MudBlazor's, the shared look's and the app's own stylesheets, the theme, the fonts, the icons named in the markup, `Look.js`, `Shared.js` and `Editor.js` into `site.css` and `site.js`. So it follows the app and LetsShared by itself, but the real one changes only after a release: the first sync of a newer version writes it once (`StampOf`), `gallery` last, and an older app never overwrites it. A change to `PageOf` or `Shell` raises `PageVersion`, which writes every clip's page again.
- It looks and behaves like the app, the owner's order. `gallery` is the Clips page for who signed in (PKCE, keys in `localStorage`): sort, filter with Only Unedited Clips, search, the hover preview with its volume and its bar, the pencil and microphone on a picture, a card's menu with Copy Link, Download, Remove From Cloud and the facts. The app bar has no Clips link.
- A shared link is the owner's pick Full Picture, the clip's own colours blurred over the whole page and a clear app bar. From 600 px the clip fills the window, and the game's icon, the name, the facts and the controls lie over its lower edge until 2.5 s pass without a movement (`data-quiet`); on a phone it stands in the middle with them below. Download carries its size dimmed, Get LetsClip stands top right, and signed in Back, Copy Link and Edit join. The facts leave out a game the name already says.
- The time is as wide as its widest text (`data-widest`), so the bar beside it never moves.
- On a phone Copy Link is Share, no preview plays, and titles drop their counts, which would run under Sort, Filter and Search.
- `.clip-link` stands first in the card, for its name to be read first, and covers it whole at `z-index: 1`, so anything else to press on a card needs 2 (`.menu-place`, `.clip-volume`, `.clip-preview-bar`).
- The phone's layout starts below 600 px, where MudBlazor's own does, and its sizes come from the shared look. The month of another year is short there, a card's game chip shortens before the date breaks, and a phone on its side with a clip open drops the app bar.
- `site.css` and `site.js` go up packed with Brotli alone, which every browser asks for over HTTPS. Only the font for rare letters is a file of its own, read when a name needs it.
- Added to an iPhone's Home Screen the gallery has what every web app has: `Touch.png` as its icon (uploaded as `icon.png`), `Start.png` while it loads and LetsShared's pull to reload. Change `Site\Icon.svg`, then `powershell -File ..\LetsShared\HomeScreen.ps1 -Icon LetsClip.Services\Integration\Site\Icon.svg -Folder <a scratch folder>` and take those two, since every file in `Site` goes into the exe.
- The bar colour a phone draws round the page is `AppTheme.BarOnPage`, the app bar's own colour over the page's.
- A clip's page is a bare `<video controls>` until the script takes over, so it plays without the script or the stylesheet. Text from names and metadata reaches the page through `textContent` alone.
- Coming back to the gallery, by Back or to its tab after a minute, reads the list again (`refresh`), and nothing is drawn unless a clip changed; its card stays and takes the new facts. Back by key puts the focus on the card just left. A video that cannot play leaves the name, Back and Download. One that stalls for 2 s goes on at the same moment in its light copy, with the stalled picture as its poster meanwhile (`lighten`); Download stays the original.
- Every clip of a game shows the newest icon any of them brought, its time in the address, since a browser keeps pictures for a year.
- A browser refuses sound before the first press on the page: the first preview is silent and its button says Unmute.
- Menus and tooltips are native popovers with CSS anchors. They carry `mud-popover-open` all the time, since MudBlazor takes the pointer away without it and the shared look fades only what has it, so whether one is open is read from `checkVisibility()`. A press outside an open menu only closes it, also on a phone.
- `.page-scroll` has `view-transition-scope: none` there, or the picture does not fly between card and player. `.no-filter` blurs the backdrop by CSS where a canvas cannot (Safari).

**Editor** (`Edit.js` the page, `Save.js` the saving, `Mp4.js` reads and writes the files)
- Signed in, a card opens `<link>#edit`; a shared link stays the viewer, and `#edit` signed out is the viewer too. It is the app's editor less Discord, the soundboard and the Video button: `Editor.js` and `Editor.css` as they are, `edit-template` written after what `ClipEditor`, `TrimField` and `ExportPanel` render, and `told` in Blazor's place, which must answer every call `Editor.js` makes. A change to one of them is made here too. With nothing changed its button copies or shares the link.
- A save goes on when the page is left (a spinner on the card, the browser asks before the tab closes, a phone stays awake). Start and End alone need no download: a new head, and the storage copies the old bytes itself (`Put Block From URL`). A crop or a cut out part encodes the picture with WebCodecs at the clip's own rate, and what does not change is passed on sample by sample. Levels mix the parts into one track, and the new clip then has no parts. Without `.parts.mp4` (clips of older versions, one source) there is one Audio button.
- The new file is read back, and its picture is compared with the old one at the same moment (`looksLike`). A wrong one is encoded once more through a canvas, a second wrong one saves nothing.
- Safari: the AAC encoder swallows its first 1024 samples and describes its track wrong (WebKit 328491, 302253), so the old track's description stays and a click sent ahead shows the shift. `volume` cannot be set on an iPhone, only `muted` (`data-level` 0). It has no `device-pixel-content-box`, and `copyTo` or `visibleRect` with a part of a frame are not to be trusted.
- A touch screen plays the light copy, while frames and sizes always come from the original.
- A rename shows at once, everywhere, and keeps the card and its picture (`updateCard`); only a snackbar tells it was saved, and a failed one gives the old name back. Whatever reads or writes a page after it waits for `naming`, or an old name comes back or a page that was left is written again. A snackbar without Undo lets presses through, since it lies over Save on a phone.
- What an edit leaves in the cloud, and how the PC follows: `cloud.md`.
