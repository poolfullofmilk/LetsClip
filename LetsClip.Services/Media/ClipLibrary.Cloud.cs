using System.Text.Json;
using LetsClip.Data.ViewModels;
using LetsClip.Services.Capture;
using LetsClip.Services.Integration;

namespace LetsClip.Services.Media;

public sealed partial class ClipLibrary
{
    private static readonly TimeSpan s_uploadsItselfAfter = TimeSpan.FromHours(2);

    private sealed record CloudCard(string Name, ClipMetadata Details);

    public static List<string> DueIn(string folder)
    {
        return
        [
            .. UnlinkedIn(folder)
                .Where(clip => IsDue(clip.Stored))
                .OrderBy(clip => clip.Stored.RecordedAt)
                .Select(clip => clip.Path),
        ];
    }

    public static bool IsDue(ClipMetadata stored)
    {
        return stored
                is {
                    UploadsItself: true,
                    CloudLink: null,
                    Title: null,
                    Cut: false,
                    FileSize: <= CloudUpload.LargestFile
                }
            && DateTimeOffset.Now - stored.RecordedAt >= s_uploadsItselfAfter;
    }

    public async Task SyncCloudAsync(string token, CancellationToken cancel)
    {
        var folder = Folder;
        if (!Directory.Exists(folder))
        {
            return;
        }

        var local = CloudClipsIn(folder);
        var left = CloudLeftovers.Links;
        if (await CloudUpload.ListAsync(token, cancel) is not { } cloud)
        {
            return;
        }

        await CloudUpload.KeepGalleryAsync(token, cloud, cancel);

        var known = local.Select(clip => clip.Link).ToHashSet(StringComparer.Ordinal);
        var changed = false;
        foreach (var link in CloudLeftovers.Abandoned)
        {
            var holders = CloudClipsIn(folder).Where(clip => clip.Link == link).ToList();
            if (holders.Count > 0 && cloud.ContainsKey($"{link}.mp4"))
            {
                CloudLeftovers.Clear(link);
                continue;
            }

            if (await CloudUpload.RemoveAsync(token, link) is not null)
            {
                break;
            }

            foreach (var holder in holders)
            {
                LeaveCloud(holder.Path, link);
                changed = true;
            }
        }

        var strays = CloudUpload.StraysIn(cloud).Where(link => !known.Contains(link)).ToList();
        if (strays.Count > 0)
        {
            s_logger.Info($"Found Files Without A Page In The Cloud: Clips={strays.Count}");
        }

        foreach (var link in strays)
        {
            if (
                await CloudUpload.RemoveAsync(token, link, keepsPage: cloud.ContainsKey(link))
                is not null
            )
            {
                break;
            }
        }

        foreach (var (path, stored, link) in local)
        {
            if (ReadStored(path)?.CloudLink != link)
            {
                continue;
            }

            if (!cloud.TryGetValue(link, out var blob) || blob.IsLeft)
            {
                if (blob is not null || await CloudUpload.IsGoneAsync(link, cancel))
                {
                    LeaveCloud(path, link);
                    changed = true;
                }
            }
            else
            {
                if (
                    !stored.CloudRenamed
                    && CardOf(blob.Details) is { Details.Title: var title }
                    && title != stored.Title
                )
                {
                    UpdateMetadata(path, metadata =>
                        metadata.CloudRenamed || metadata.Title != stored.Title
                            ? metadata
                            : metadata with
                            {
                                Title = title,
                            }
                    );
                    changed = true;
                }

                if (blob.Version < CloudUpload.PageVersion || stored.CloudRenamed)
                {
                    await RewriteCloudPageAsync(token, path);
                }

                if (!stored.CloudBehind)
                {
                    await CloudUpload.ShareAsync(
                        token,
                        link,
                        [
                            .. (await SharedPicturesOfAsync(path)).Where(picture =>
                                !cloud.TryGetValue(link + picture.Suffix, out var sent)
                                || (picture.Suffix == IconSuffix && IsOutdated(sent, picture.File))
                            ),
                        ],
                        cancel
                    );
                }
            }
        }

        var linked = new Lazy<HashSet<string>>(() =>
            [.. CloudClipsIn(folder).Select(clip => clip.Link)]
        );
        var unlinked = new Lazy<List<(string Path, ClipMetadata Stored)>>(() => UnlinkedIn(folder));
        foreach (var (link, blob) in cloud)
        {
            if (
                blob.Details is not { } details
                || !cloud.ContainsKey($"{link}.mp4")
                || known.Contains(link)
                || left.Contains(link)
                || CardOf(details) is not { } card
                || linked.Value.Contains(link)
            )
            {
                continue;
            }

            if (TwinOf(card, unlinked.Value) is { } twin)
            {
                unlinked.Value.Remove(twin);
                UpdateMetadata(twin.Path, metadata =>
                    metadata with
                    {
                        CloudLink = link,
                        CloudBehind = metadata.FileSize != card.Details.FileSize,
                        CloudRenamed = metadata.Title != card.Details.Title,
                    }
                );
                changed = true;
                continue;
            }

            var path = ClipSaver.UniquePath(folder, Path.GetFileNameWithoutExtension(card.Name));
            var stored = card.Details with { CloudLink = link };
            if (WriteJson(MetadataPathOf(path), stored))
            {
                s_logger.Info($"Listed A Cloud Clip: Clip={Path.GetFileName(path)}");
                changed = true;
            }
        }

        if (changed)
        {
            Changed?.Invoke();
        }
    }

    private static bool IsOutdated(CloudBlob sent, string file)
    {
        var picture = new FileInfo(file);
        return picture.Length != sent.Size && picture.LastWriteTimeUtc > sent.WrittenUtc;
    }

    private static List<(string Path, ClipMetadata Stored)> UnlinkedIn(string folder)
    {
        return [.. StoredIn(folder, File.Exists).Where(clip => clip.Stored.CloudLink is null)];
    }

    private static (string Path, ClipMetadata Stored)? TwinOf(
        CloudCard card,
        List<(string Path, ClipMetadata Stored)> clips
    )
    {
        var twins = clips
            .Where(clip =>
                clip.Stored.RecordedAt == card.Details.RecordedAt
                && (
                    clip.Stored.FileSize == card.Details.FileSize
                    || clip.Stored.FileWriteTimeUtc >= card.Details.FileWriteTimeUtc
                )
            )
            .ToList();
        var named = twins.FindIndex(clip =>
            Path.GetFileName(clip.Path).Equals(card.Name, StringComparison.OrdinalIgnoreCase)
        );
        var index =
            named >= 0
                ? named
                : twins.FindIndex(clip => clip.Stored.FileSize == card.Details.FileSize);
        return index < 0 ? null : twins[index];
    }

    public void DropCloud()
    {
        var dropped = StoredIn(Folder, _ => true)
            .Where(clip => clip.Stored.CloudLink is not null)
            .ToList();
        foreach (var (path, _) in dropped)
        {
            if (File.Exists(path))
            {
                UpdateMetadata(path, metadata =>
                    metadata with
                    {
                        CloudLink = null,
                        CloudBehind = false,
                        CloudRenamed = false,
                    }
                );
            }
            else
            {
                DeletePictures(path);
                TryDelete(MetadataPathOf(path));
            }
        }

        if (dropped.Count > 0)
        {
            s_logger.Info($"Dropped The Cloud's Clips: Count={dropped.Count}, Reason=Disconnected");
            Changed?.Invoke();
        }
    }

    public static async Task RewriteCloudPageAsync(string token, string path)
    {
        if (ReadStored(path) is not { CloudLink: { } link } stored || !CloudUpload.IsOurs(link))
        {
            return;
        }

        using var limit = new CancellationTokenSource(TimeSpan.FromSeconds(30));
        var written = await CloudUpload.RewritePageAsync(
            token,
            link,
            shared => CloudPageOf(path, stored, shared),
            limit.Token
        );
        if (written && stored.CloudRenamed)
        {
            UpdateMetadata(path, metadata =>
                metadata.Title == stored.Title ? metadata with { CloudRenamed = false } : metadata
            );
        }
    }

    public static CloudPage CloudPageOf(string path, ClipMetadata stored, string? shared = null)
    {
        var shown =
            stored.CloudBehind && CardOf(shared) is { } card
                ? card.Details with
                {
                    Title = stored.Title,
                }
                : stored;
        return new(
            TitleOf(path, stored),
            shown.Width,
            shown.Height,
            stored.RecordedAt,
            EncodedCardOf(path, shown)
        );
    }

    private static ClipMetadata Named(ClipMetadata stored, string? title)
    {
        return stored with { Title = title, CloudRenamed = stored.CloudLink is not null };
    }

    private static List<(string Path, ClipMetadata Stored, string Link)> CloudClipsIn(string folder)
    {
        return
        [
            .. StoredIn(folder, _ => true)
                .Where(clip => clip.Stored.CloudLink is { } link && CloudUpload.IsOurs(link))
                .Select(clip => (clip.Path, clip.Stored, clip.Stored.CloudLink!)),
        ];
    }

    public static void LeaveCloud(string path, string link)
    {
        var here = File.Exists(path);
        UpdateMetadata(path, metadata =>
            metadata.CloudLink == link
                ? metadata with
                {
                    CloudLink = null,
                    UploadsItself = false,
                }
                : metadata
        );

        if (!here && ReadStored(path) is { CloudLink: null })
        {
            Forget(path, "Left The Cloud");
        }

        s_logger.Info(
            $"Unlisted A Cloud Clip: Clip={Path.GetFileName(path)}, Reason=Left The Cloud"
        );
    }

    private static string EncodedCardOf(string path, ClipMetadata stored)
    {
        return Convert.ToBase64String(
            JsonSerializer.SerializeToUtf8Bytes(
                new CloudCard(Path.GetFileName(path), WithoutLocalFiles(stored))
            )
        );
    }

    private static ClipMetadata WithoutLocalFiles(ClipMetadata details)
    {
        return details.WithoutPicks() with
        {
            Export = null,
            CloudBehind = false,
            CloudRenamed = false,
            UploadsItself = false,
        };
    }

    private static CloudCard? CardOf(string? details)
    {
        try
        {
            return
                JsonSerializer.Deserialize<CloudCard>(Convert.FromBase64String(details ?? ""))
                    is { Name: { } name, Details: not null } card
                && name == Path.GetFileName(name)
                && name.EndsWith(".mp4", StringComparison.OrdinalIgnoreCase)
                && name.IndexOfAny(Path.GetInvalidFileNameChars()) < 0
                ? card with
                {
                    Details = WithoutLocalFiles(card.Details),
                }
                : null;
        }
        catch (Exception exception) when (exception is FormatException or JsonException)
        {
            return null;
        }
    }

    private static bool CloudSelfTestPasses()
    {
        var stored = new ClipMetadata(DateTimeOffset.UnixEpoch, 12, null, null, 5, default)
        {
            Game = "Overwatch",
            Export = "Kept.mp4",
            Width = 1920,
            UploadsItself = true,
        };
        var behind = stored with { Title = "Ace", Duration = 3, Width = 640, CloudBehind = true };
        static string Named(string name, object? details = null) =>
            Convert.ToBase64String(
                JsonSerializer.SerializeToUtf8Bytes(
                    new { Name = name, Details = details ?? new { } }
                )
            );
        var card = new CloudCard("Kept.mp4", stored);
        (string, ClipMetadata) Here(string name, long size, double recorded = 0) =>
            (
                @"C:\Clips\" + name,
                stored with
                {
                    FileSize = size,
                    RecordedAt = stored.RecordedAt.AddSeconds(recorded),
                }
            );
        var edited = stored with { FileSize = 2, FileWriteTimeUtc = DateTime.UnixEpoch };
        return IsDue(stored)
            && !IsDue(stored with { RecordedAt = DateTimeOffset.Now.AddHours(-1.9) })
            && !IsDue(stored with { UploadsItself = false })
            && !IsDue(stored with { Title = "Ace" })
            && !IsDue(stored with { Cut = true })
            && !IsDue(stored with { CloudLink = "link" })
            && TwinOf(new CloudCard("Kept.mp4", edited), [Here("Kept.mp4", 5)]) is null
            && TwinOf(card, [Here("Kept (2).mp4", 5), Here("kept.mp4", 4)])
                is (@"C:\Clips\kept.mp4", _)
            && TwinOf(card, [Here("Cut.mp4", 4), Here("Renamed.mp4", 5)])
                is (@"C:\Clips\Renamed.mp4", _)
            && TwinOf(card, [Here("Cut.mp4", 4), Here("Kept.mp4", 5, recorded: 1)]) is null
            && CardOf(EncodedCardOf(@"C:\Clips\Overwatch 2026-12-03 21-05-33.mp4", stored))
                is { Name: "Overwatch 2026-12-03 21-05-33.mp4", Details: var read }
            && read == stored with { Export = null, UploadsItself = false }
            && CardOf(CloudPageOf(@"C:\Clips\Kept.mp4", behind, Named("Kept.mp4", stored)).Details)
                is { Details: { Title: "Ace", Duration: 12 } }
            && CloudPageOf(@"C:\Clips\Kept.mp4", behind, Named("Kept.mp4", stored)).Width == 1920
            && CardOf(null) is null
            && CardOf(Named("Clip.mp4", stored)) is { Details: { Export: null, Game: "Overwatch" } }
            && CardOf(Named(@"..\Elsewhere.mp4")) is null
            && CardOf(Named("C:Clip.mp4")) is null
            && CardOf(Named("Clip.exe")) is null
            && CardOf("{") is null
            && CardOf("e30=") is null;
    }
}
