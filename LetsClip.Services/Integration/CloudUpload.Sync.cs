using System.Globalization;
using System.Net;
using System.Xml.Linq;
using LetsClip.Data.Helpers;

namespace LetsClip.Services.Integration;

public static partial class CloudUpload
{
    public static async Task<Dictionary<string, CloudBlob>?> ListAsync(
        string token,
        CancellationToken cancel
    )
    {
        try
        {
            if (await AccessAsync(token, cancel) is not { } access)
            {
                return null;
            }

            Dictionary<string, CloudBlob> listed = [];
            var marker = "";
            do
            {
                using var list = Request(
                    HttpMethod.Get,
                    $"{Storage}/clips?restype=container&comp=list&include=metadata&marker={Uri.EscapeDataString(marker)}",
                    access
                );
                using var answer = await s_client.SendAsync(list, cancel);
                await using var body = await answer.Content.ReadAsStreamAsync(cancel);
                if (
                    !answer.IsSuccessStatusCode
                    || ListedIn(await XDocument.LoadAsync(body, LoadOptions.None, cancel), listed)
                        is not { } next
                )
                {
                    return ListFailed($"{(int)answer.StatusCode}");
                }

                marker = next;
            } while (marker.Length > 0);

            s_listFailed = false;
            return listed;
        }
        catch (Exception exception)
            when (NetworkTrouble.IsPassing(exception, CancellationToken.None))
        {
            return ListFailed(exception.GetType().Name);
        }
    }

    private static Dictionary<string, CloudBlob>? ListFailed(string reason)
    {
        if (!s_listFailed)
        {
            s_logger.Warn($"Failed To List The Cloud's Clips: Error={reason}");
        }

        s_listFailed = true;
        return null;
    }

    private static string? ListedIn(XDocument page, Dictionary<string, CloudBlob> listed)
    {
        if (page.Root is not { Name.LocalName: "EnumerationResults" } root)
        {
            return null;
        }

        foreach (var blob in root.Descendants("Blob"))
        {
            if (blob.Element("Name")?.Value is { Length: > 0 } name)
            {
                var metadata = blob.Element("Metadata")?.Elements().ToList() ?? [];
                string? Read(string key) =>
                    metadata
                        .FirstOrDefault(entry =>
                            entry.Name.LocalName.Equals(key, StringComparison.OrdinalIgnoreCase)
                        )
                        ?.Value;
                var properties = blob.Element("Properties");
                listed[$"{Storage}/clips/{name}"] = new(
                    Read(DetailsName),
                    int.TryParse(Read(VersionName), CultureInfo.InvariantCulture, out var version)
                        ? version
                        : 0,
                    (long?)properties?.Element("Content-Length") ?? 0,
                    DateTimeOffset.TryParse(
                        properties?.Element("Last-Modified")?.Value,
                        CultureInfo.InvariantCulture,
                        out var written
                    )
                        ? written.UtcDateTime
                        : default
                );
            }
        }

        return root.Element("NextMarker")?.Value ?? "";
    }

    public static async Task KeepGalleryAsync(
        string token,
        Dictionary<string, CloudBlob> listed,
        CancellationToken cancel
    )
    {
        var stamp = StampOf(AppInfo.Version);
        if (listed.GetValueOrDefault(GalleryUrl)?.Version >= stamp)
        {
            return;
        }

        try
        {
            if (await AccessAsync(token, cancel) is not { } access)
            {
                return;
            }

            foreach (var (name, type, body) in await SiteAsync())
            {
                var address = $"{Storage}/clips/{name}";
                var refused = await PutAsync(
                    access,
                    address,
                    () => new ByteArrayContent(body),
                    type,
                    Changing,
                    cancel,
                    packed: type.StartsWith("text/", StringComparison.Ordinal),
                    version: address == GalleryUrl ? stamp : null
                );
                if (refused is not null)
                {
                    s_logger.Warn(
                        $"Failed To Write The Cloud Gallery: File={name}, Status={(int)refused}"
                    );
                    return;
                }
            }

            s_logger.Info($"Wrote The Cloud Gallery: Version={AppInfo.VersionText}");
        }
        catch (Exception exception)
            when (NetworkTrouble.IsPassing(exception, CancellationToken.None))
        {
            s_logger.Warn($"Failed To Write The Cloud Gallery: Error={exception.GetType().Name}");
        }
    }

    private static int StampOf(Version version)
    {
        return (version.Major * 1_000_000) + (version.Minor * 1_000) + Math.Max(0, version.Build);
    }

    private static async Task<HttpStatusCode?> PutPageAsync(
        string access,
        string link,
        CloudPage page,
        bool poster,
        bool previewed,
        CancellationToken cancel
    )
    {
        return await PutAsync(
            access,
            $"{link}.json",
            () => new StringContent(Card),
            "application/json; charset=utf-8",
            Changing,
            cancel
        )
            ?? await PutAsync(
                access,
                link,
                () => new StringContent(PageOf(page, link, poster, previewed)),
                Html,
                Changing,
                cancel,
                version: PageVersion,
                details: page.Details
            );
    }

    public static async Task<bool> RewritePageAsync(
        string token,
        string link,
        Func<string?, CloudPage> write,
        CancellationToken cancel
    )
    {
        try
        {
            if (await AccessAsync(token, cancel) is not { } access)
            {
                return false;
            }

            using var get = Request(HttpMethod.Get, link, access);
            using var old = await s_client.SendAsync(
                get,
                HttpCompletionOption.ResponseHeadersRead,
                cancel
            );
            if (
                old.StatusCode == HttpStatusCode.NotFound
                || (
                    old.IsSuccessStatusCode
                    && old.Content.Headers.ContentType?.MediaType != "text/html"
                )
            )
            {
                return true;
            }

            if (!old.IsSuccessStatusCode)
            {
                s_logger.Warn($"Failed To Read A Cloud Page: Status={(int)old.StatusCode}");
                return false;
            }

            var html = await old.Content.ReadAsStringAsync(cancel);
            var page = write(
                old.Headers.TryGetValues($"x-ms-meta-{DetailsName}", out var details)
                    ? details.First()
                    : null
            );
            if (
                SizeOf(html, "width") is > 0 and var width
                && SizeOf(html, "height") is > 0 and var height
            )
            {
                page = page with { Width = width, Height = height };
            }

            if (
                await PutPageAsync(
                    access,
                    link,
                    page,
                    html.Contains(link + PosterSuffix, StringComparison.Ordinal),
                    html.Contains(link + PreviewSuffix, StringComparison.Ordinal),
                    cancel
                ) is
                { } refused
            )
            {
                s_logger.Warn($"Failed To Write A Cloud Page: Status={(int)refused}");
                return false;
            }
        }
        catch (Exception exception)
            when (NetworkTrouble.IsPassing(exception, CancellationToken.None))
        {
            s_logger.Warn($"Failed To Write A Cloud Page: Error={exception.GetType().Name}");
            return false;
        }

        s_logger.Info($"Wrote A Cloud Page: Version={PageVersion}");
        return true;
    }

    public static async Task<bool> IsGoneAsync(string link, CancellationToken cancel)
    {
        try
        {
            using var head = new HttpRequestMessage(HttpMethod.Head, link);
            using var answer = await s_client.SendAsync(head, cancel);
            return answer.StatusCode == HttpStatusCode.NotFound;
        }
        catch (Exception exception)
            when (NetworkTrouble.IsPassing(exception, CancellationToken.None))
        {
            return false;
        }
    }

    private static int SizeOf(string page, string side)
    {
        var marker = $"og:video:{side}\" content=\"";
        var start = page.IndexOf(marker, StringComparison.Ordinal);
        if (start < 0)
        {
            return 0;
        }

        start += marker.Length;
        var end = page.IndexOf('"', start);
        return
            end > start
            && int.TryParse(page[start..end], CultureInfo.InvariantCulture, out var size)
            ? size
            : 0;
    }
}
