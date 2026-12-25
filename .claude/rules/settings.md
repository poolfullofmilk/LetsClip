---
paths:
  - "LetsClip.Services/Storage/UserSettings.cs"
  - "LetsClip.Services/Games/GameIcons.cs"
  - "LetsClip.Desktop/Components/Pages/Settings*"
  - "LetsClip.Desktop/Components/Shared/Common/CostSelect*"
  - "LetsClip.Desktop/Components/Shared/Dialogs/GamesDialog*"
  - "LetsClip.Desktop/Components/Shared/Media/CaptureSettings*"
  - "LetsClip.Desktop/Components/Shared/Media/DeletedClips*"
  - "LetsClip.Desktop/Components/Shared/Media/DeviceSelect*"
  - "LetsClip.Desktop/Components/Shared/Media/Game*"
  - "LetsClip.Desktop/Components/Shared/Media/Source*"
  - "LetsClip.Desktop/Interop/GameTile.cs"
---

# Settings And Game Icons

**The file**
- `settings.json` is written about 300 ms after a change through a flushed temporary file and a rename, at once before Exit, an update and after Reset; a write that failed goes along with the next. Unreadable: kept as `.damaged`. Still locked: defaults, saving off for that run. The webhook, the cloud token and the soundboard's bot token are DPAPI encrypted (`dpapi:`), so its bytes differ on every save.
- Defaults are the owner's own settings, for a first start and Reset to Default: 1 minute, 1080p60, Games and Apps Only, Game and Voice Chat at 80%, the microphone on at 20%, Noise Cancellation, Save Sound as Chime, Notifications, Save by Saying "Clip That" and Start with Windows on. An existing install keeps its choices; a new default reaches it only when the owner asks.
- Reset acts at once and offers Undo. It keeps the clips folder, games, Discord, the cloud and what pages remember (`UserSettings.WithChoicesOf`), so a new setting resets by itself.

**The page**
- Tabs Recording, Saving, Sharing and Audio in one centred column of at most 960 px. Fix chips open `Settings.SavingRoute` and `SharingRoute`, which are tab numbers.
- No line under a title, so the title says it all. A greyed control shows Not Used where its value was, never a tooltip; only an empty Recently Deleted says No Deleted Clips in one.
- A row holds one account and its one red unlink icon, or nobody can tell which account it ends. What else needs that account connects where it is used and has no row (the soundboard's bot, `export-discord.md`).
- Save Sound is its volume button, whose mute is off, beside a select of `SaveTone`, and a pick plays at once.
- The default or recommended choice of a select carries that word greyed on its right (`CostSelect`), never as an item. Automatic in a device list is a real choice: it follows Windows and shows the device it follows. A select marks its picked item by itself, so only the microphones carry a check mark, where Automatic also checks the device it follows. No select has a label of its own beside a row's title, only an `aria-label`.
- Everything counts at once, a game's own length, resolution and frame rate too: no Save anywhere, a pick equal to the general one is forgotten (`GameSettingsButton`).
- Storage shows LetsClip (clips and copies), Used (the whole drive) and Free over one bar, with Recently Deleted (Restore, Restore All, Clear) left of it.
- Games and Apps shows the games at once; only its Apps tab waits for the Start menu. A row that is off has no settings button. It lists by name. An exe added with Browse goes to the open tab and scrolls into view, never typed into the search. All shows on Games only, since on Apps it would record every listed app.

**Game icons**
- `GameIcon` (an exe's path, a game's name) or `SourceIcon` (a clip's source) shows one everywhere: the one Discord shows, from its public list of games read once a week (`GameIcons`, `game-icons.tsv`), found by the exe's path, then by name, so a game no longer installed has one too.
- `GameTile` puts each on one rounded tile: a full square fills it, its own frame cut away, a loose shape sits on a dark tone of its own colour. An app, or a game the list lacks, gets its exe's icon there, or the `.ico` beside an exe that has none. They are made off the page thread and again once the exe or the list changed (`GameIcon.Renew`).
