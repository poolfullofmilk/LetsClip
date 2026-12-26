---
paths:
  - "LetsClip.Desktop/Components/Pages/Clips*"
  - "LetsClip.Desktop/Components/Shared/Media/Clip*"
  - "LetsClip.Desktop/Components/Shared/Media/PlayerVolume*"
  - "LetsClip.Desktop/Components/Layout/**"
  - "LetsClip.Desktop/wwwroot/**"
---

# Clips And Page Scripts

**Scripts**
- `Shared.js` holds what the app and the website share (the hover preview, the level of every player, `tint`, `write`) and must run alone. `AppShell.js` and `Editor.js` load after it and add to its `window.letsClip`.
- Its first lines are the one rule for every double press: the second half of one is dropped when it lands on another control than the first, so No, Undo, a menu's item or a closing list never open what lies under them. Never a guard of a control's own. It goes by the enclosing button, link, label or card, so a switch or step arrow takes quick presses.
- A text that changes while something plays goes through `write`, which changes the text node: a new node makes Chromium check every `:has()` rule again, most of what playing cost.
- `tint` blurs by halving and doubling a small picture, since Safari has no canvas filter and a CSS blur under a playing video is drawn anew for every picture.
- A blend runs inside `.page-scroll`, without one on `document`, never on `.page`, whose picture then flashes over the whole page.
- `blazor.webview.js` stands last in `index.html`: .NET calls the page the moment it ran, and on a busy PC a script below it was not there yet, so Clips came up empty.
- `Page.js` reloads a page whose Blazor broke (it watches `#blazor-error-ui`), and shows the bar only when that happens again within 10 s of a load.
- Pages blend with a view transition of the whole document (`MainLayout.TurnPageAsync`, `letsClip.turn`); a press ends the blend and is passed on. Changes on a page animate inside `.page-scroll`, since a document wide transition swallows clicks. Cards carry a `view-transition-name` only up to 120 drawn.
- A picture flies between its card and the player (`lift`, `land`): one canvas in the top layer, started only once the next page is drawn, hidden targets (`data-landing`), its frame dissolving into what it lands on, anchored (`--landing`) so it follows a scroll, masked under the app bar and title. It has its own `view-transition-name`, or the blend shows it twice. `lift` is never awaited.
- No `scroll-timeline` or `animation-timeline`: one stalled trackpads. Group titles are sticky positioning and `scroll-state` alone, opaque only while stuck, with their shadow and cover as elements of their own.

**Hover preview** (`startPreview`)
- It starts 250 ms after the pointer itself moves onto a card and plays once with sound at the level `letsClip.setVolume` got last, muted where a browser refuses sound. A clip never cut starts 10 s before its end (`data-start`), since what was worth saving happened just before the save's press. Leaving hushes it over its fade, and opening a clip ends a playing or waiting one first (`letsClip.leave`), so two sounds never play at once and no file loads twice.
- Its bar (`.clip-preview-bar`) seeks: a 24 px band at the picture's bottom edge round a 6 px bar, with a handle and the time over it. The time rests 8 px from the picture's left edge until the handle's centre comes under its own, stays centred on the handle from there and rests again beside the volume button: one `clamp` of `--played`, so playing, dragging and the website's card cannot differ. Its `clip-path` must leave the time its room above. A press or drag pauses, shows that picture at once and plays on after; released outside the card the preview ends. The next seek waits for `seeked`, or a heavy clip queues them (about 40 ms each at 28 Mbps). It never opens the clip or drags its file. While playing it moves by a timer once per pixel, never per frame.
- The volume button is drawn on a card's first hover, replaces the length chip while it plays, never ends the preview, and a slide on it never drags the card. Its slider opens above, where a card has no room there beside it and under the tooltip (`--beside`), never below, where it covers More.
- `PlayerVolume` is the one volume for playback, in the editor and on a playing card, one saved level (`PlayerVolume`, `PlayerMuted`). Every volume is LetsShared's `VolumeButton`: a press mutes and gives the level back, a slider above it in steps of 10 shows it, a slide to zero mutes.

**Cards**
- 10 px round the picture, source and length on it, name, then time. A clip within 12% of 16 by 9 fills the card (`FillsCard`). The thumbnail is `:scope > img` of `.clip-thumb`, since the source chip holds an image too. A newly recorded clip slides in (`Arriving`).
- One chip in the picture's top left corner holds every icon of a card (`Marks`), nothing stands beside the name: a crossed out pencil on a clip neither cut nor named (`ClipInfo.IsEdited`, as Only Unedited Clips counts), a microphone on one saved by saying "clip that" (`ClipMetadata.SavedByVoice`, kept through cuts and in the cloud, unknown for older clips), a cloud on one uploaded, amber while the cloud holds an older version, and beside the cloud On This PC. It fades with the other chips while the preview plays, but stays under the pointer, or its tooltip points at nothing.
- No render touches the disk. A card redraws only when `Shown` changes (`ShouldRender`), so anything it shows belongs in that tuple; its menu is built on the first press.
- `@key` and `view-transition-name` are a number that outlives the path (`KeyOf`), so a rename never draws a card anew, and one pressed while its rename still runs opens under the new name (`NowAtAsync`).
- A card's and the editor's menu is one `ClipMenu` ordered by `ClipMenu.Place`; a new item gets its place there. It closes before its step runs.
- A name is typed where it stands (`ClipName`): Enter or leaving saves, Escape keeps the old one, empty gives the default back. The new name stands at once and a snackbar tells it was saved, with no spinner while the cloud page follows: those rewrites run one after another (`s_retitling`), and an upload or removal waits for them (`RenamedAsync`).
- Dragging a card out is Windows' own drag of the file (`DesktopShell.DragClip`), a cloud card's its link as text. It starts after 12 px and never on a button, link, field, the volume or the preview's bar, so a press that slips still opens the clip.
- While a clip uploads, waits its turn, downloads or is removed, a spinner stands in its menu's place (`IsWorking`).
- An unreadable video shows as an amber chip, never a card. A deleted clip waits for its Undo snackbar (`RequireInteraction = false`, or it never closes); Exit, Recently Deleted, a folder change and a rename of that clip finish pending deletes first.

**Page**
- The header holds only Search, Sort Clips and Filter by Source. Search ignores capitals and accents (`Formatter.Finds`).
- Back by key puts the focus on the card just left. A page built anew after its release starts at the top with one batch of cards (`ForgetScroll`), without the old search and filter (`ForgetFilter`).

**Looks wrong but is not**
- The preview plays with sound while recording, so All Audio records it. `applySound` sets `muted` itself, since the attribute never mutes an element Blazor adds.
- The filter remembers the games left out, so a new game's clip shows, while its badge counts the ones shown. It binds a copy (`_draft`), or boxes flick back during the transition.
- A right press beside an open menu closes it too (`Page.js`).
- Nothing on a page can be marked by the mouse (`#app`), fields aside; text worth copying takes the shared look's class for it.
- A `MudButton` in a menu's `ActivatorContent` opens it itself (`ToggleMenuAsync`).
