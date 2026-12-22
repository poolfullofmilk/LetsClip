---
paths:
  - "LetsClip.Services/Integration/Site/**"
  - "LetsClip.Services/Integration/CloudUpload.Site.cs"
  - "LetsClip.Desktop/wwwroot/JS/Shared.js"
  - "LetsClip.Desktop/wwwroot/CSS/**"
  - "LetsShared.Look/wwwroot/**"
---

# Website

- `Integration/Site` (`Site.html`, `Site.js`, `Site.css`, `TouchIcon.png`) and `CloudUpload.Site.cs`, which packs them with MudBlazor's, the shared look's and the app's own stylesheets, the theme, the fonts, the icons named in the markup, `Look.js` and `Shared.js` into `site.css` and `site.js`. The site carries the app's version (`StampOf`): the first sync of a newer version writes it once, `gallery` last, and an older app never overwrites it. A change to `PageOf` or `Shell` raises `PageVersion`, which writes every clip's page again.
- It looks and behaves like the app, the owner's order of 19 December 2026. `gallery` is the Clips page for who signed in (PKCE, keys in `localStorage`): sort, filter, search, the hover preview with its volume, and a card's menu with Copy Link, Download and the facts. A shared link is his pick Big Picture: the clip as large as fits, name, game and date on one line under it, Download, and Get LetsClip top right. No timeline, no Details. Signed in, the same page has Copy Link and the way back.
- Coming back to the gallery's tab after a minute reads the list again (`refresh`), and only a card that changed is drawn anew. Back by key puts the focus on the card just left, as in the app. A video that cannot play leaves the name, Back and Download. One that stalls for 2 s goes on at the same moment in its light copy, with the stalled picture as its poster meanwhile (`lighten`); Download stays the original.
- Every clip of a game shows the newest icon any of them brought, its time in the address, since a browser keeps pictures for a year.
- On a phone Copy Link is Share, and no preview plays.
- On a phone the titles drop their counts, which would run under Sort, Filter and Search.
- The app bar has no Clips link, since the site is one page and a clip has its own Back.
- Text from names and metadata reaches the page through `textContent` alone.
- A clip's page is a bare `<video controls>` until the script takes over, so it plays without the script or the stylesheet.
- A browser refuses sound before the first press on the page: the first preview is silent and its button says Unmute.
- Menus and tooltips are native popovers with CSS anchors. They carry `mud-popover-open` all the time, since MudBlazor takes the pointer away without it, so whether one is open is read from `checkVisibility()`, as `Look.js` does for the Tab key. A press outside an open menu only closes it, also on a phone.
- `.page-scroll` has `view-transition-scope: none` there, or the picture does not fly between card and player.
- `.no-filter` blurs the backdrop by CSS where a canvas cannot (Safari).
