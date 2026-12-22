---
paths:
  - "LetsClip.Desktop/Components/Pages/Clips*"
  - "LetsClip.Desktop/Components/Shared/Media/Clip*"
  - "LetsClip.Desktop/Components/Layout/**"
  - "LetsClip.Desktop/wwwroot/**"
---

# Clips And Page Scripts

- Cards: 10 px round the picture, source and length on it, name, then time. A clip within 12% of 16 by 9 fills the card (`FillsCard`).
- `Shared.js` holds what the app and the website share (the hover preview, the level of every player, `nextFrame`, `tint`) and loads before `AppShell.js` and `Editor.js`, which add to its `window.letsClip`. It must run without them.
- The preview starts 250 ms after the pointer itself moves onto a card and plays once at the level `letsClip.setVolume` got last, muted where a browser refuses sound. A clip never cut starts 10 s before its end (`data-start`), where the press was. Leaving hushes it over its fade, and opening a clip ends a playing or waiting one first (`letsClip.leave`), so two sounds never play at once and no file loads twice. The volume button is drawn on a card's first hover, replaces the length chip while it plays, never ends the preview, and a slide on it never drags the card.
- Pages blend with a view transition of the whole document (`MainLayout.TurnPageAsync`, `letsClip.turn`); a press ends the blend and is passed on.
- A picture flies between its card and the player (`lift`, `land`): one canvas in the top layer, started only once the next page is drawn, hidden targets (`data-landing`), its frame dissolving into what it lands on, anchored (`--landing`) so it follows a scroll, masked under the app bar and title. It has its own `view-transition-name`, or the blend shows it twice. `lift` is never awaited.
- The thumbnail is `:scope > img` of `.clip-thumb`, since the source chip holds an image too.
- A newly recorded clip slides in and glows once (`Arriving`).
- Group titles are sticky positioning and `scroll-state` alone, opaque only while stuck, with their shadow and cover as elements of their own (`Clips.css`).
- Cards carry a `view-transition-name` only up to 120 drawn; changes animate inside `.page-scroll`, since a document wide transition swallows clicks.
- A card's `@key` and its `view-transition-name` are a number that outlives its path (`KeyOf`), so a rename never draws it anew, and one pressed while its rename still runs opens under the new name (`NowAtAsync`).
- No card render touches the disk. A card redraws only when `Shown` changes (`ShouldRender`), so anything it shows belongs in that tuple; its menu is built on the first press.
- A card's and the editor's menu is one `ClipMenu` ordered by `ClipMenu.Place`; a new item gets its place there. It closes before its step runs.
- A name is typed where it stands (`ClipName`): Enter or leaving saves, Escape keeps the old one, empty gives the default back.
- Search ignores capitals and accents (`Formatter.Finds`); a typed time may be `90`, `1m30s` or `1:30`.
- Back by key puts the focus on the card just left. A page built anew after its release starts at the top with one batch of cards (`ForgetScroll`), without the old search and filter (`ForgetFilter`).
- An unreadable video shows as an amber chip, never a card. A deleted clip waits for its Undo snackbar (`RequireInteraction = false`, or it never closes); Exit, Recently Deleted, Shrink Clips, a folder change and a rename of that clip finish pending deletes first.

## Looks Wrong But Is Not

- The preview plays with sound while recording, so All Audio records it. `applySound` sets `muted` itself, since the attribute never mutes an element Blazor adds.
- The filter binds a copy (`_draft`), or boxes flick back during the transition.
- No `scroll-timeline` or `animation-timeline`: one stalled trackpads.
