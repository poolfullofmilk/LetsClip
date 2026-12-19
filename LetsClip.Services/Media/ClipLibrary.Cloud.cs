using System.Text.Json;
using LetsClip.Data.ViewModels;
using LetsClip.Services.Capture;
using LetsClip.Services.Integration;

namespace LetsClip.Services.Media;

public sealed partial class ClipLibrary
{
    private sealed record CloudCard(string Name, ClipMetadata Details);

    public async Task SyncCloudAsync(string token, CancellationToken cancel)
    {
        var folder = Folder;
        var local = CloudClipsIn(folder);
        var left = CloudLeftovers.Links;
        if (await CloudUpload.ListAsync(token, cancel) is not { } cloud)
        {
            return;
        }

        await CloudUpload.KeepGalleryAsync(token, cloud, cancel);

        var known = local.Select(clip => clip.Link).ToHashSet(StringComparer.Ordinal);
        foreach (var link in CloudLeftovers.Abandoned)
        {
            if (CloudClipsIn(folder).Any(clip => clip.Link == link))
            {
                CloudLeftovers.Clear(link);
            }
            else if (await CloudUpload.RemoveAsync(token, link) is not null)
            {
                break;
            }
        }

        var changed = false;
        foreach (var (path, stored, link) in local)
        {
            if (ReadStored(path)?.CloudLink != link)
            {
                continue;
            }

            if (!cloud.TryGetValue(link, out var blob))
            {
                if (await CloudUpload.IsGoneAsync(link, cancel))
                {
                    LeaveCloud(path, link);
                    changed = true;
                }
            }
            else
            {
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
                            .. SharedPicturesOf(path)
                                .Where(picture => !cloud.ContainsKey(link + picture.Suffix)),
                        ],
                        cancel
                    );
                }
            }
        }

        var unlinked = new Lazy<List<(string Path, ClipMetadata Stored)>>(() => UnlinkedIn(folder));
        foreach (var (link, blob) in cloud)
        {
            if (
                blob.Details is not { } details
                || known.Contains(link)
                || left.Contains(link)
                || CardOf(details) is not { } card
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

    private static List<(string Path, ClipMetadata Stored)> UnlinkedIn(string folder)
    {
        return
        [
            .. DetailsIn(folder)
                .Where(clip => File.Exists(clip.Path))
                .Select(clip => (clip.Path, Stored: ReadJson(clip.File)))
                .Where(clip => clip.Stored is { CloudLink: null })
                .Select(clip => (clip.Path, clip.Stored!)),
        ];
    }

    private static (string Path, ClipMetadata Stored)? TwinOf(
        CloudCard card,
        List<(string Path, ClipMetadata Stored)> clips
    )
    {
        var twins = clips.Where(clip => clip.Stored.RecordedAt == card.Details.RecordedAt).ToList();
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
        var dropped = 0;
        foreach (var (file, path) in DetailsIn(Folder).ToList())
        {
            if (ReadJson(file) is not { CloudLink: not null })
            {
                continue;
            }

            dropped++;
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
                TryDelete(file);
            }
        }

        if (dropped > 0)
        {
            s_logger.Info($"Dropped The Cloud's Clips: Count={dropped}, Reason=Disconnected");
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
        return new(
            TitleOf(path, stored),
            stored.Width,
            stored.Height,
            stored.RecordedAt,
            EncodedCardOf(
                path,
                stored.CloudBehind && CardOf(shared) is { } card
                    ? card.Details with
                    {
                        Title = stored.Title,
                    }
                    : stored
            )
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
            .. DetailsIn(folder)
                .Select(clip => (clip.Path, Stored: ReadJson(clip.File)))
                .Where(clip => clip.Stored?.CloudLink is { } link && CloudUpload.IsOurs(link))
                .Select(clip => (clip.Path, clip.Stored!, clip.Stored!.CloudLink!)),
        ];
    }

    public static void LeaveCloud(string path, string link)
    {
        var here = File.Exists(path);
        UpdateMetadata(path, metadata =>
            metadata.CloudLink == link ? metadata with { CloudLink = null } : metadata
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
            WholeClip = null,
            WholeClipRecycled = null,
            CloudBehind = false,
            CloudRenamed = false,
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
        };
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
        return TwinOf(card, [Here("Kept (2).mp4", 5), Here("kept.mp4", 4)])
                is (@"C:\Clips\kept.mp4", _)
            && TwinOf(card, [Here("Cut.mp4", 4), Here("Renamed.mp4", 5)])
                is (@"C:\Clips\Renamed.mp4", _)
            && TwinOf(card, [Here("Cut.mp4", 4), Here("Kept.mp4", 5, recorded: 1)]) is null
            && CardOf(EncodedCardOf(@"C:\Clips\Overwatch 2026-12-03 21-05-33.mp4", stored))
                is { Name: "Overwatch 2026-12-03 21-05-33.mp4", Details: var read }
            && read == stored with { Export = null }
            && CardOf(
                CloudPageOf(
                    @"C:\Clips\Kept.mp4",
                    stored with
                    {
                        Title = "Ace",
                        Duration = 3,
                        CloudBehind = true,
                    },
                    Named("Kept.mp4", stored)
                ).Details
            )
                is { Details: { Title: "Ace", Duration: 12 } }
            && CardOf(null) is null
            && CardOf(Named("Clip.mp4", stored with { WholeClip = @"C:\Elsewhere.mp4" }))
                is { Details: { Export: null, WholeClip: null, Game: "Overwatch" } }
            && CardOf(Named(@"..\Elsewhere.mp4")) is null
            && CardOf(Named("C:Clip.mp4")) is null
            && CardOf(Named("Clip.exe")) is null
            && CardOf("{") is null
            && CardOf("e30=") is null;
    }
}
