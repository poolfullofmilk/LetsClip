using System.Buffers.Text;
using System.Net;
using System.Net.Http.Headers;
using System.Security.Cryptography;
using LetsClip.Data.Helpers;
using LetsClip.Services.Capture;
using LetsClip.Services.Media;

namespace LetsClip.Services.Integration;

public static partial class CloudUpload
{
    public static async Task<(string? Link, string? Problem)> UploadAsync(
        string token,
        string file,
        Task<string?> previewing,
        Task<string?> drawing,
        Task<string?> separating,
        CloudPage page,
        Action<double> sent,
        Func<string, bool> keep,
        CancellationToken cancel
    )
    {
        var bytes = new FileInfo(file).Length;
        var size = Formatter.FormatSize(bytes);
        var link =
            $"{Storage}/clips/{Base64Url.EncodeToString(RandomNumberGenerator.GetBytes(12))}";
        var isKept = false;
        CloudLeftovers.Begin(link);
        try
        {
            Task<HttpStatusCode?> SendAsync(string suffix, string video, Action<double> told) =>
                PutAsync(
                    token,
                    link + suffix,
                    () => new DiscordPost.Upload(video, told),
                    "video/mp4",
                    Lasting,
                    cancel
                );

            var status = await SendAsync(".mp4", file, fraction => sent(fraction * bytes));
            var preview = status is null ? await previewing : null;
            if (preview is not null)
            {
                var light = new FileInfo(preview).Length;
                status = await SendAsync(PreviewSuffix, preview, fraction =>
                    sent(bytes + (fraction * light))
                );
            }

            var poster = status is null ? await drawing : null;
            if (poster is not null)
            {
                status = await PutPictureAsync(token, link, PosterSuffix, poster, cancel);
            }

            if (status is null && await separating is { } parts)
            {
                status = await SendAsync(PartsSuffix, parts, _ => { });
            }

            status ??= await PutPageAsync(
                token,
                link,
                page,
                poster is not null,
                preview is not null,
                cancel
            );

            if (status is { } refused)
            {
                s_logger.Warn(
                    $"Failed To Upload A Clip To The Cloud: Clip={Path.GetFileName(file)}, Status={(int)refused}"
                );
                return (null, ProblemOf(refused));
            }

            s_logger.Info(
                $"Uploaded A Clip To The Cloud: Clip={Path.GetFileName(file)}, Size={size}"
            );
            if (!keep(link))
            {
                return (null, Unsaved);
            }

            CloudLeftovers.Clear(link);
            isKept = true;
            return (link, null);
        }
        catch (Exception exception) when (NetworkTrouble.IsPassing(exception, cancel))
        {
            s_logger.Warn(
                $"Failed To Upload A Clip To The Cloud: Clip={Path.GetFileName(file)}, Error={exception.GetType().Name}"
            );
            return (null, Unreachable);
        }
        finally
        {
            if (!isKept)
            {
                CloudLeftovers.Leave(link);
            }
        }
    }

    public static async Task<string?> RemoveAsync(string token, string link, bool keepsPage = false)
    {
        if (!IsOurs(link))
        {
            CloudLeftovers.Clear(link);
            return null;
        }

        var begun = false;
        string problem;
        try
        {
            HttpStatusCode? refused = null;
            foreach (var part in PartsOf(link).Where(part => !keepsPage || part != link))
            {
                refused = await SteadyAsync(() => DeleteAsync(token, part), CancellationToken.None);
                if (refused is not null)
                {
                    break;
                }

                if (!begun && !keepsPage)
                {
                    begun = true;
                    CloudLeftovers.Leave(link);
                }
            }

            if (refused is not { } status)
            {
                CloudLeftovers.Clear(link);
                s_logger.Info("Removed A Clip From The Cloud");
                return null;
            }

            s_logger.Warn(
                $"Failed To Remove A Clip From The Cloud: Status={(int)status}, Begun={begun}"
            );
            problem = ProblemOf(status);
        }
        catch (Exception exception)
            when (NetworkTrouble.IsPassing(exception, CancellationToken.None))
        {
            s_logger.Warn(
                $"Failed To Remove A Clip From The Cloud: Error={exception.GetType().Name}, Begun={begun}"
            );
            problem = Unreachable;
        }

        if (!begun)
        {
            return problem;
        }

        CloudLeftovers.Leave(link);
        return null;
    }

    private static async Task<HttpStatusCode?> DeleteAsync(string token, string part)
    {
        if (await AccessAsync(token, CancellationToken.None) is not { } access)
        {
            return HttpStatusCode.Unauthorized;
        }

        using var delete = Request(HttpMethod.Delete, part, access);
        using var answer = await s_client.SendAsync(delete);
        return answer.IsSuccessStatusCode || answer.StatusCode == HttpStatusCode.NotFound
            ? null
            : answer.StatusCode;
    }

    public static void EndDownloads()
    {
        s_downloadsEnd.Cancel();
    }

    public static async Task<string?> DownloadAsync(string link, string target, DateTime written)
    {
        var temporary = ClipLibrary.PartialPathIn(Path.GetDirectoryName(target) ?? "");
        var cancel = s_downloadsEnd.Token;
        Interlocked.Increment(ref s_downloads);
        try
        {
            var url = $"{link}.mp4";
            var total = 0L;
            var refused = await SteadyAsync(
                async () =>
                {
                    using var head = await s_client.SendAsync(new(HttpMethod.Head, url), cancel);
                    total = head.Content.Headers.ContentLength ?? 0;
                    return head.IsSuccessStatusCode && total > 0 ? null : head.StatusCode;
                },
                cancel
            );
            if (refused is { } status)
            {
                s_logger.Warn(
                    $"Failed To Download A Clip From The Cloud: Clip={Path.GetFileName(target)}, Status={(int)status}"
                );
                return status == HttpStatusCode.NotFound ? Removed : Unreachable;
            }

            var part = Math.Clamp(total / DownloadParts, 1L << 20, 16L << 20);
            using (
                var file = File.OpenHandle(
                    temporary,
                    FileMode.CreateNew,
                    FileAccess.Write,
                    FileShare.None,
                    FileOptions.Asynchronous,
                    total
                )
            )
            {
                await Parallel.ForEachAsync(
                    Enumerable.Range(0, (int)((total + part - 1) / part)),
                    new ParallelOptions
                    {
                        MaxDegreeOfParallelism = DownloadParts,
                        CancellationToken = cancel,
                    },
                    async (index, stop) =>
                    {
                        var from = index * part;
                        await FetchPartAsync(
                            url,
                            file,
                            from,
                            Math.Min(total, from + part) - 1,
                            stop
                        );
                    }
                );
            }

            File.SetLastWriteTimeUtc(temporary, written);
            File.Move(temporary, target);
            s_logger.Info($"Downloaded A Clip From The Cloud: Clip={Path.GetFileName(target)}");
            return null;
        }
        catch (Exception exception)
            when (NetworkTrouble.IsPassing(exception, CancellationToken.None)
                || exception is UnauthorizedAccessException
            )
        {
            s_logger.Warn(
                $"Failed To Download A Clip From The Cloud: Clip={Path.GetFileName(target)}, Error={exception.GetType().Name}"
            );
            return ClipSaver.ProblemOf(exception) ?? Unreachable;
        }
        finally
        {
            ClipLibrary.TryDelete(temporary);
            Interlocked.Decrement(ref s_downloads);
        }
    }

    private static async Task FetchPartAsync(
        string url,
        Microsoft.Win32.SafeHandles.SafeFileHandle file,
        long from,
        long to,
        CancellationToken cancel
    )
    {
        var buffer = new byte[1 << 16];
        for (var attempt = 1; from <= to; attempt++)
        {
            try
            {
                using var request = new HttpRequestMessage(HttpMethod.Get, url);
                request.Headers.Range = new RangeHeaderValue(from, to);
                using var answer = await s_client.SendAsync(
                    request,
                    HttpCompletionOption.ResponseHeadersRead,
                    cancel
                );
                if (answer.StatusCode != HttpStatusCode.PartialContent)
                {
                    throw new HttpRequestException(null, null, answer.StatusCode);
                }

                await using var body = await answer.Content.ReadAsStreamAsync(cancel);
                using var stall = CancellationTokenSource.CreateLinkedTokenSource(cancel);
                while (from <= to)
                {
                    stall.CancelAfter(TimeSpan.FromSeconds(30));
                    var read = await body.ReadAsync(buffer, stall.Token);
                    if (read == 0)
                    {
                        throw new IOException();
                    }

                    await RandomAccess.WriteAsync(file, buffer.AsMemory(0, read), from, cancel);
                    from += read;
                }
            }
            catch (Exception exception)
                when (attempt < RequestAttempts
                    && NetworkTrouble.IsPassing(exception, cancel)
                    && !ClipSaver.IsDiskFull(exception)
                )
            {
                await Task.Delay(TimeSpan.FromSeconds(attempt), cancel);
            }
        }
    }

    public static async Task<bool> FetchAsync(
        string link,
        string suffix,
        string target,
        CancellationToken cancel
    )
    {
        var temporary = $"{target}.{Guid.NewGuid():N}.tmp";
        try
        {
            using var answer = await s_client.GetAsync(link + suffix, cancel);
            if (!answer.IsSuccessStatusCode)
            {
                return false;
            }

            var picture = await answer.Content.ReadAsByteArrayAsync(cancel);
            Directory.CreateDirectory(Path.GetDirectoryName(target)!);
            await File.WriteAllBytesAsync(temporary, picture, cancel);
            File.Move(temporary, target, overwrite: true);
            return true;
        }
        catch (Exception exception)
            when (NetworkTrouble.IsPassing(exception, CancellationToken.None)
                || exception is UnauthorizedAccessException
            )
        {
            if (!cancel.IsCancellationRequested)
            {
                s_logger.Warn(
                    $"Failed To Fetch A Cloud Picture: Kind={suffix}, Error={exception.GetType().Name}"
                );
            }

            return false;
        }
        finally
        {
            ClipLibrary.TryDelete(temporary);
        }
    }

    public static async Task ShareAsync(
        string token,
        string link,
        IReadOnlyList<(string Suffix, string File)> pictures,
        CancellationToken cancel
    )
    {
        try
        {
            foreach (var (suffix, picture) in pictures)
            {
                if (await PutPictureAsync(token, link, suffix, picture, cancel) is { } refused)
                {
                    s_logger.Warn($"Failed To Share A Cloud Picture: Status={(int)refused}");
                    return;
                }
            }
        }
        catch (Exception exception)
            when (NetworkTrouble.IsPassing(exception, CancellationToken.None)
                || exception is UnauthorizedAccessException
            )
        {
            s_logger.Warn($"Failed To Share A Cloud Picture: Error={exception.GetType().Name}");
        }
    }

    private static Task<HttpStatusCode?> PutPictureAsync(
        string token,
        string link,
        string suffix,
        string picture,
        CancellationToken cancel
    )
    {
        return PutAsync(
            token,
            link + suffix,
            () => new StreamContent(File.OpenRead(picture)),
            Path.GetExtension(suffix) switch
            {
                ".jpg" => "image/jpeg",
                ".png" => "image/png",
                _ => "text/plain; charset=utf-8",
            },
            Lasting,
            cancel
        );
    }
}
