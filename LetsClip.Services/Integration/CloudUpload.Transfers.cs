using System.Buffers.Text;
using System.Net;
using System.Net.Http.Headers;
using System.Security.Cryptography;
using System.Text.Json;
using LetsClip.Data.Helpers;
using LetsClip.Services.Capture;
using LetsClip.Services.Media;

namespace LetsClip.Services.Integration;

public static partial class CloudUpload
{
    public static async Task<(string? Link, string? Problem)> UploadAsync(
        string token,
        string file,
        string? preview,
        CloudPage page,
        IReadOnlyList<(string Suffix, string File)> pictures,
        Action<double> sent,
        Func<string, bool> keep,
        CancellationToken cancel
    )
    {
        var bytes = new FileInfo(file).Length;
        var size = Formatter.FormatSize(bytes);
        string? stranded = null;
        try
        {
            if (await AccessAsync(token, cancel) is not { } access)
            {
                return (null, SignInAgain);
            }

            var link =
                $"{Storage}/clips/{Base64Url.EncodeToString(RandomNumberGenerator.GetBytes(12))}";

            stranded = link;
            CloudLeftovers.Begin(link);

            var light = preview is null ? 0 : new FileInfo(preview).Length;
            var total = (double)(bytes + light);
            var status = await PutAsync(
                access,
                $"{link}.mp4",
                () => new DiscordPost.Upload(file, fraction => sent(fraction * bytes / total)),
                "video/mp4",
                Lasting,
                cancel
            );

            if (preview is not null)
            {
                status ??= await PutAsync(
                    access,
                    link + PreviewSuffix,
                    () =>
                        new DiscordPost.Upload(preview, fraction =>
                            sent((bytes + (fraction * light)) / total)
                        ),
                    "video/mp4",
                    Lasting,
                    cancel
                );
            }

            foreach (var (suffix, picture) in pictures)
            {
                status ??= await PutPictureAsync(access, link, suffix, picture, cancel);
            }

            var poster = pictures.Any(picture => picture.Suffix == PosterSuffix);
            status ??= await PutPageAsync(access, link, page, poster, preview is not null, cancel);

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
            stranded = null;
            return (link, null);
        }
        catch (Exception exception)
            when (exception is HttpRequestException or IOException or JsonException
                || (exception is TaskCanceledException && !cancel.IsCancellationRequested)
            )
        {
            s_logger.Warn(
                $"Failed To Upload A Clip To The Cloud: Clip={Path.GetFileName(file)}, Error={exception.GetType().Name}"
            );
            return (null, Unreachable);
        }
        finally
        {
            if (stranded is not null)
            {
                CloudLeftovers.Leave(stranded);
            }
        }
    }

    public static async Task<string?> RemoveAsync(string token, string link)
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
            if (await AccessAsync(token, CancellationToken.None) is not { } access)
            {
                return SignInAgain;
            }

            string[] parts =
            [
                $"{link}.mp4",
                link + PreviewSuffix,
                link + PosterSuffix,
                $"{link}.json",
                .. ClipLibrary.SharedSuffixes.Select(suffix => link + suffix),
                link,
            ];
            HttpStatusCode? refused = null;
            foreach (var part in parts)
            {
                refused = await SteadyAsync(
                    () => DeleteAsync(access, part),
                    CancellationToken.None
                );
                if (refused is not null)
                {
                    break;
                }

                if (!begun)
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
            when (exception is HttpRequestException or JsonException or TaskCanceledException)
        {
            s_logger.Warn(
                $"Failed To Remove A Clip From The Cloud: Error={exception.GetType().Name}, Begun={begun}"
            );
            problem = Unreachable;
        }

        return begun ? null : problem;
    }

    private static async Task<HttpStatusCode?> DeleteAsync(string access, string part)
    {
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
            long total;
            using (var head = await s_client.SendAsync(new(HttpMethod.Head, url), cancel))
            {
                total = head.Content.Headers.ContentLength ?? 0;
                if (!head.IsSuccessStatusCode || total <= 0)
                {
                    s_logger.Warn(
                        $"Failed To Download A Clip From The Cloud: Clip={Path.GetFileName(target)}, Status={(int)head.StatusCode}"
                    );
                    return head.StatusCode == HttpStatusCode.NotFound ? Removed : Unreachable;
                }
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
            using (var failed = CancellationTokenSource.CreateLinkedTokenSource(cancel))
            using (var gate = new SemaphoreSlim(DownloadParts))
            {
                await Task.WhenAll(
                    Enumerable
                        .Range(0, (int)((total + part - 1) / part))
                        .Select(async index =>
                        {
                            await gate.WaitAsync(failed.Token);
                            try
                            {
                                var from = index * part;
                                await FetchPartAsync(
                                    url,
                                    file,
                                    from,
                                    Math.Min(total, from + part) - 1,
                                    failed.Token
                                );
                            }
                            catch
                            {
                                await failed.CancelAsync();
                                throw;
                            }
                            finally
                            {
                                gate.Release();
                            }
                        })
                );
            }

            File.SetLastWriteTimeUtc(temporary, written);
            File.Move(temporary, target);
            s_logger.Info($"Downloaded A Clip From The Cloud: Clip={Path.GetFileName(target)}");
            return null;
        }
        catch (Exception exception)
            when (exception
                    is HttpRequestException
                        or IOException
                        or UnauthorizedAccessException
                        or OperationCanceledException
            )
        {
            s_logger.Warn(
                $"Failed To Download A Clip From The Cloud: Clip={Path.GetFileName(target)}, Error={exception.GetType().Name}"
            );
            return ClipSaver.IsDiskFull(exception) ? ClipExporter.FullMessage : Unreachable;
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
        var buffer = new byte[1 << 16];
        using var stall = CancellationTokenSource.CreateLinkedTokenSource(cancel);
        for (var at = from; at <= to; )
        {
            stall.CancelAfter(TimeSpan.FromSeconds(30));
            var read = await body.ReadAsync(buffer, stall.Token);
            if (read == 0)
            {
                throw new IOException();
            }

            await RandomAccess.WriteAsync(file, buffer.AsMemory(0, read), at, cancel);
            at += read;
        }
    }

    public static async Task<bool> FetchAsync(
        string link,
        string suffix,
        string target,
        CancellationToken cancel
    )
    {
        var address = link + suffix;
        if (s_missing.ContainsKey(address))
        {
            return false;
        }

        var temporary = $"{target}.{Guid.NewGuid():N}.tmp";
        try
        {
            using var answer = await s_client.GetAsync(address, cancel);
            if (answer.StatusCode == HttpStatusCode.NotFound)
            {
                s_missing[address] = 0;
                return false;
            }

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
            when (exception
                    is HttpRequestException
                        or IOException
                        or UnauthorizedAccessException
                        or OperationCanceledException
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
        if (pictures.Count == 0)
        {
            return;
        }

        try
        {
            if (await AccessAsync(token, cancel) is not { } access)
            {
                return;
            }

            foreach (var (suffix, picture) in pictures)
            {
                if (await PutPictureAsync(access, link, suffix, picture, cancel) is { } refused)
                {
                    s_logger.Warn($"Failed To Share A Cloud Picture: Status={(int)refused}");
                    return;
                }
            }

            s_logger.Info($"Shared Timeline Pictures With The Cloud: Count={pictures.Count}");
        }
        catch (Exception exception)
            when (exception
                    is HttpRequestException
                        or IOException
                        or UnauthorizedAccessException
                        or OperationCanceledException
            )
        {
            s_logger.Warn($"Failed To Share A Cloud Picture: Error={exception.GetType().Name}");
        }
    }

    private static Task<HttpStatusCode?> PutPictureAsync(
        string access,
        string link,
        string suffix,
        string picture,
        CancellationToken cancel
    )
    {
        return PutAsync(
            access,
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
