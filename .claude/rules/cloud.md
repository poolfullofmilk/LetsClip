---
paths:
  - "LetsClip.Services/Integration/**"
  - "LetsClip.Services/Media/ClipLibrary.Cloud.cs"
  - "LetsClip.Desktop/Components/Shared/Media/Cloud*"
---

# Cloud

- Both sign ins share one loopback page on `127.0.0.1` (`BrowserSignIn`, PKCE, no secret): Discord on ports 47611 to 47613 as registered, Microsoft on any free one. Discord's public application is `1581473135918588007`; Disconnect deletes its webhook once Undo is gone.
- The cloud is the owner's alone (single tenant), its row always shown. Account `poolfullofmilk`, container `clips`, public blobs under random 96 bit names, `x-ms-version` 2021-08-06 so ranges answer 206. Pictures and clips are immutable, pages `no-cache`. Links stay on `blob.core.windows.net`, since a custom domain needs a paid front.
- A clip's blobs all start with its link: `.mp4`, `.small.mp4` (for a clip over 25 MB, itself at most that and 1.5 MB a second, since Discord draws no card for a big `og:video`), `.jpg`, `.strip40.jpg`, `.sound.txt`, `.icon.png` (sent again by a sync once the PC's is newer and of another size), and the page itself. Their one oEmbed answer is the site's `card.json`. A new kind goes into `ClipLibrary.SharedSuffixes` when it is a file from Thumbnails, sent by a sync, otherwise into `CloudUpload.PartsOf`, or a removal leaves it behind.

**Upload and removal**
- An upload moves the clip there: the file goes to the Recycle Bin at once and without Undo, since Download to PC is the way back, the details stay as a card. A later cut marks it behind (`IsCloudBehind`) and the next upload replaces it under a new link; until then its page keeps the old copy's length and size and takes only a new name (`CloudPageOf`). Removed from the PC while behind, its details go to the bin too and the next sync lists the cloud's own version (`CloudCardLost`).
- The video goes while its light copy is still being made, then that copy, the still and the page, the bar showing the slower of the two; the strip, the sound and the icon follow with the next sync. Every write and delete asks for its key itself, since a long upload outlives one. A write is tried 6 times with 1 to 16 s between, a delete and a download's first look 3 times. A download goes on from its last byte.
- A link is written to `cloud-leftovers.txt` before its first byte and leaves once the details hold it; the next sync removes what stays, also the rest of a removal cut short, whose clip then leaves the cloud. A removal deletes the video first, the page last. A clip leaves the cloud through `ClipLibrary.LeaveCloud`; the question before it tells whether the bin still holds the file (`HasFileLeft`).
- Some networks slow each connection, so downloads run 32 parts (`DownloadParts`) and a stalled preview or player plays a fetched copy (`StreamCopies`). Add to Soundboard reads a clip that is only in the cloud from that copy too, fetched for it where none is (`StreamCopies.CopyAsync`), so nothing lands in the clips folder or the Recycle Bin. The copies stay in Thumbnails as the player's own, the newest and a gigabyte of older ones (`KeepNewest`), until a start an hour later sweeps them.

**Sync**
- It removes cards only from a listing read whole and a link that answers 404, and from the cloud only a video without a page that is older than a day and that no clip here names (`CloudUpload.StraysIn`); ask before letting it remove more. A page without its video makes no card, here or on the website, and nothing syncs while the clips folder is away. Names not yet sent wait as `CloudRenamed`; every other clip takes the listing's name, so a rename on another PC arrives.
- The page is written together with its details, as metadata for the listing and as `<meta name="clip">` for itself. Metadata is outside input (`textContent` only).
- Only a refused key signs out; anything else is passing trouble, which `NetworkTrouble.IsPassing` alone decides, with a site's own file errors listed beside it. Signed out keeps `CloudUser` without `CloudToken`.
- Disconnect leaves storage alone and nothing on the PC (`DisconnectCloudAsync`, `DropCloud`); connecting again gives links back (`TwinOf`).

**Looks wrong but is not**
- A cloud card can vanish by itself, and a `(2)` card met a name already taken.
- Undo after Disconnect never replaces a sign in made meanwhile.
