---
paths:
  - "LetsClip.Services/Integration/Site/**"
  - "LetsClip.Services/Integration/CloudUpload.Site.cs"
  - "LetsClip.Desktop/wwwroot/JS/Shared.js"
  - "LetsClip.Desktop/wwwroot/CSS/**"
  - "LetsShared.Look/wwwroot/**"
---

# Website

- `CloudUpload.Site.cs` packs `Integration/Site` with MudBlazor's, the shared look's and the app's own stylesheets, the theme, the fonts, the icons named in the markup, `Look.js` and `Shared.js` into `site.css` and `site.js`. So it follows the app and LetsShared by itself, but the real one changes only after a release: the first sync of a newer version writes it once (`StampOf`), `gallery` last, and an older app never overwrites it. A change to `PageOf` or `Shell` raises `PageVersion`, which writes every clip's page again.
- It looks and behaves like the app, the owner's order. `gallery` is the Clips page for who signed in (PKCE, keys in `localStorage`): sort, filter, search, the hover preview with its volume and its bar, a card's menu with Copy Link, Download and the facts. A shared link is the owner's pick Big Picture: the clip as large as fits, under it the game's icon, the name and one line of game, date, resolution and frame rate, Download with its size dimmed, and Get LetsClip top right, no timeline, no Details; signed in, Copy Link and the way back too. The line leaves out a game the name already says, and on a phone resolution and frame rate have a line of their own. The app bar has no Clips link.
- Whatever grows under the clip needs more room in `--clip-page-room`, or the page scrolls: try a portrait clip on a phone. The time is as wide as its widest text (`data-widest`), so the bar beside it never moves.
- On a phone Copy Link is Share, no preview plays, and titles drop their counts, which would run under Sort, Filter and Search.
- `.clip-link` stands first in the card, for its name to be read first, and covers it whole at `z-index: 1`, so anything else to press on a card needs 2 (`.menu-place`, `.clip-volume`, `.clip-preview-bar`).
- The phone's layout starts below 600 px, where MudBlazor's own does, and its sizes come from the shared look. The month of another year is short there, a card's game chip shortens before the date breaks, and a phone on its side with a clip open drops the app bar.
- `site.css` and `site.js` go up packed with Brotli alone, which every browser asks for over HTTPS. Only the font for rare letters is a file of its own, read when a name needs it.
- Added to an iPhone's Home Screen the gallery has what every web app has: `Touch.png` as its icon (uploaded as `icon.png`), `Start.png` while it loads and LetsShared's pull to reload. Change `Site\Icon.svg`, then `powershell -File ..\LetsShared\HomeScreen.ps1 -Icon LetsClip.Services\Integration\Site\Icon.svg -Folder <a scratch folder>` and take those two, since every file in `Site` goes into the exe.
- The bar colour a phone draws round the page is `AppTheme.BarOnPage`, the app bar's own colour over the page's.
- A clip's page is a bare `<video controls>` until the script takes over, so it plays without the script or the stylesheet. Text from names and metadata reaches the page through `textContent` alone.
- Coming back to the gallery, by Back or to its tab after a minute, reads the list again (`refresh`), and only a card that changed is drawn anew. Back by key puts the focus on the card just left. A video that cannot play leaves the name, Back and Download. One that stalls for 2 s goes on at the same moment in its light copy, with the stalled picture as its poster meanwhile (`lighten`); Download stays the original.
- Every clip of a game shows the newest icon any of them brought, its time in the address, since a browser keeps pictures for a year.
- A browser refuses sound before the first press on the page: the first preview is silent and its button says Unmute.
- Menus and tooltips are native popovers with CSS anchors. They carry `mud-popover-open` all the time, since MudBlazor takes the pointer away without it and the shared look fades only what has it, so whether one is open is read from `checkVisibility()`. A press outside an open menu only closes it, also on a phone.
- `.page-scroll` has `view-transition-scope: none` there, or the picture does not fly between card and player. `.no-filter` blurs the backdrop by CSS where a canvas cannot (Safari).
