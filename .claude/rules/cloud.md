---
paths:
  - "LetsClip.Services/Integration/**"
  - "LetsClip.Services/Media/ClipLibrary.Cloud.cs"
  - "LetsClip.Desktop/Components/Shared/Media/Cloud*"
---

# Cloud

- Both sign ins share one loopback page on `127.0.0.1` (`BrowserSignIn`, PKCE, no secret): Discord on ports 47611 to 47613 as registered, Microsoft on any free one. Discord's public application is `1581473135918588007`; Disconnect deletes its webhook once Undo is gone. Discord tells the server's name, never the channel's.
- The cloud is the owner's alone (single tenant), its row always shown. Account `poolfullofmilk`, container `clips`, public blobs under random 96 bit names, `x-ms-version` 2021-08-06 so ranges answer 206. Pictures and clips are immutable, pages `no-cache`.
- An upload moves the clip there: the file goes to the Recycle Bin, the details stay as a card. A later cut marks it behind (`IsCloudBehind`) and the next upload replaces it under a new link. Removed from the PC while behind, its details go to the bin too and the next sync lists the cloud's own version (`CloudCardLost`).
- An upload sends the video while its light copy is still being made, then that copy, the still and the page; the strip, the sound and the game's icon follow with the next sync. Every request asks for its key itself (`PutAsync`), since a long upload outlives one, and is tried 3 times, an upload's 6 with 1 to 16 s between. A download's part goes on from its last byte.
- A sync removes cards only from a listing read whole and a link that answers 404, and from the cloud only a video without a page that is older than a day and that no clip here names, the rest of an upload cut short (`CloudUpload.StraysIn`); ask before letting it remove more. Blob metadata is outside input (`textContent` only). A page without its video makes no card, here or on the website, and nothing syncs while the clips folder is away. Names not yet sent wait as `CloudRenamed`.
- Only a refused key signs out; anything else is passing trouble, which `NetworkTrouble.IsPassing` alone decides, with a site's own file errors listed beside it. Signed out keeps `CloudUser` without `CloudToken`.
- Disconnect leaves storage alone and nothing on the PC (`DisconnectCloudAsync`, `DropCloud`); connecting again gives links back (`TwinOf`).
- A link is written to `cloud-leftovers.txt` before its first byte and leaves once the details hold it; the next sync removes what stays, also the rest of a removal cut short, whose clip then leaves the cloud. A removal deletes the video first, the page last. A clip leaves the cloud through `ClipLibrary.LeaveCloud`.
- A clip's blobs all start with its link: `.mp4`, `.small.mp4` (over 25 MB, since Discord draws no card for a big `og:video`), `.jpg`, `.strip40.jpg`, `.sound.txt`, `.icon.png` (its game's icon, `ClipLibrary.IconOf`, which a sync sends again once the PC's is newer and of another size), `.json` (oEmbed) and the page itself. A new kind goes into `SharedSuffixes` or `RemoveAsync`, or a removal leaves it behind.
- The page is written together with its details, as metadata for the listing and as `<meta name="clip">` for itself. While a cut clip's cloud copy is behind, its page keeps that copy's length and size and takes only a new name (`CloudPageOf`).
- Some networks slow each connection, so downloads run 32 parts (`DownloadParts`) and a stalled preview or player plays a fetched copy (`StreamCopies`).
- Links stay on `blob.core.windows.net`, since a custom domain needs a paid front.

## Looks Wrong But Is Not

- A cloud card can vanish by itself, and a `(2)` card met a name already taken.
- Undo after Disconnect never replaces a sign in made meanwhile; Connect and Restore ignore a second click within 600 ms.
