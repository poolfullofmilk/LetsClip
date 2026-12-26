using System.Globalization;
using System.IO.Compression;
using System.Net;
using System.Text;
using System.Text.Json;
using System.Text.RegularExpressions;
using LetsClip.Data.Helpers;
using LetsShared.Look;
using Microsoft.AspNetCore.Components;
using Microsoft.AspNetCore.Components.Web;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Logging.Abstractions;
using Microsoft.JSInterop;
using MudBlazor;

namespace LetsClip.Services.Integration;

public sealed record CloudPage(
    string Title,
    int Width,
    int Height,
    DateTimeOffset Recorded,
    string Details
);

public static partial class CloudUpload
{
    private const string Html = "text/html; charset=utf-8";
    private const string RareLetters = "Nunito-LatinExt.woff2";

    private static async Task<(string Name, string Type, byte[] Body)[]> SiteAsync()
    {
        return
        [
            ("site.css", "text/css; charset=utf-8", Packed(StylesOf(await ThemeAsync()))),
            ("site.js", "text/javascript; charset=utf-8", Packed(Script())),
            ("icon.ico", "image/x-icon", Embedded("Icon.ico")),
            ("icon.png", "image/png", Embedded("Touch.png")),
            ("start.png", "image/png", Embedded("Start.png")),
            (RareLetters, "font/woff2", Embedded(RareLetters)),
            ("card.json", "application/json; charset=utf-8", Encoding.UTF8.GetBytes(Card)),
            ("gallery", Html, Packed(Gallery())),
        ];
    }

    private static string Gallery()
    {
        return Shell(
            $"""
            <title>{AppInfo.DisplayName}</title>
            <meta name="theme-color" content="{AppTheme.BarOnPage}">
            <meta name="format-detection" content="telephone=no">
            <meta name="mobile-web-app-capable" content="yes">
            <meta name="apple-mobile-web-app-capable" content="yes">
            <meta name="apple-mobile-web-app-title" content="{AppInfo.DisplayName}">
            <link rel="apple-touch-startup-image" media="(device-width: 402px) and (device-height: 874px) and (-webkit-device-pixel-ratio: 3) and (orientation: portrait)" href="start.png">
            """,
            ""
        );
    }

    private static string PageOf(CloudPage page, string link, bool poster, bool previewed)
    {
        static string Tag(string property, string value) =>
            $"<meta property=\"{property}\" content=\"{WebUtility.HtmlEncode(value)}\">";

        var video = previewed ? link + PreviewSuffix : $"{link}.mp4";
        var sized = page.Width > 0 && page.Height > 0;
        var recorded = page.Recorded.ToString(
            "yyyy-MM-dd'T'HH:mm:sszzz",
            CultureInfo.InvariantCulture
        );
        string?[] tags =
        [
            $"<title>{WebUtility.HtmlEncode(page.Title)}</title>",
            Tag("og:site_name", AppInfo.DisplayName),
            $"<link rel=\"alternate\" type=\"application/json+oembed\" href=\"{Storage}/clips/card.json\">",
            Tag("og:title", page.Title),
            Tag("og:type", "video.other"),
            Tag("og:url", link),
            Tag("og:description", Formatter.FormatDateTime(page.Recorded, DateTime.MinValue)),
            Tag("og:pubdate", recorded),
            poster ? Tag("og:image", link + PosterSuffix) : null,
            Tag("og:video", video),
            Tag("og:video:secure_url", video),
            Tag("og:video:type", "video/mp4"),
            sized ? Tag("og:video:width", $"{page.Width}") : null,
            sized ? Tag("og:video:height", $"{page.Height}") : null,
            "<meta name=\"theme-color\" content=\"#3d8bfd\">",
            $"<meta name=\"clip\" content=\"{WebUtility.HtmlEncode(page.Details)}\">",
        ];
        var still = poster ? $" poster=\"{link}{PosterSuffix}\"" : "";
        return Shell(
            string.Join("\n", tags.OfType<string>()),
            $"<video src=\"{link}.mp4\"{still} controls autoplay playsinline></video>"
        );
    }

    private static string Shell(string head, string body)
    {
        return $$"""
            <!doctype html>
            <html lang="en">
            <head>
            <meta charset="utf-8">
            <meta name="viewport" content="width=device-width, initial-scale=1">
            {{head}}
            <meta name="robots" content="noindex">
            <link rel="icon" href="icon.ico">
            <link rel="apple-touch-icon" href="icon.png">
            <style>:where(html,body){margin:0;height:100%;background:#202020}:where(body>video){display:block;width:100%;height:100%;object-fit:contain}</style>
            <link rel="stylesheet" href="site.css">
            <script src="site.js" defer blocking="render"></script>
            </head>
            <body>{{body}}</body>
            </html>
            """;
    }

    private static string StylesOf(string theme)
    {
        static string FontOf(string name) =>
            name == RareLetters
                ? name
                : $"data:font/woff2;base64,{Convert.ToBase64String(Embedded(name))}";
        string[] styles =
        [
            "MudBlazor.min.css",
            "Look.css",
            "LetsClip.css",
            "Clips.css",
            "Editor.css",
        ];
        return FontFile()
            .Replace(
                string.Concat(styles.Select(TextOf))
                    + StyleTag().Replace(theme, "")
                    + TextOf("Site.css"),
                font => FontOf(font.Groups["name"].Value)
            );
    }

    private static string Script()
    {
        var page = TextOf("Site.html");
        string[] scripts = ["Mp4.js", "Save.js", "Edit.js", "Site.js"];
        var script = string.Concat(scripts.Select(TextOf));
        var icons = IconName()
            .Matches(page + script)
            .Select(icon => icon.Groups["name"].Value)
            .Distinct()
            .Select(name =>
                $"<symbol id=\"{name}\" viewBox=\"0 0 24 24\">{typeof(Icons.Material.Rounded).GetField(name)?.GetRawConstantValue()}</symbol>"
            );
        (string Place, string Text)[] parts =
        [
            (
                "__MARKUP__",
                JsonSerializer.Serialize($"<svg hidden>{string.Concat(icons)}</svg>{page}")
            ),
            ("__BAR__", AppTheme.BarOnPage),
            ("__HOME__", AppInfo.RepositoryUrl),
            ("__COPIED__", CopiedText),
            ("__CLIENT__", ClientId),
            ("__SCOPE__", Scope),
            ("__LOGIN__", LoginUrl),
            ("__VERSION__", StorageVersion),
            ("__SIGNEDOUT__", JsonSerializer.Serialize(s_signedOut)),
            ("__LOOP__", JsonSerializer.Serialize(RequestLoop)),
        ];
        return TextOf("Look.js")
            + TextOf("Shared.js")
            + TextOf("Editor.js")
            + parts.Aggregate(script, (text, part) =>
                text.Replace(part.Place, part.Text, StringComparison.Ordinal)
            );
    }

    private static string TextOf(string name)
    {
        return Encoding.UTF8.GetString(Embedded(name)).TrimStart('\uFEFF');
    }

    private static byte[] Embedded(string name)
    {
        using var stream = typeof(CloudUpload).Assembly.GetManifestResourceStream(name)!;
        var bytes = new byte[stream.Length];
        stream.ReadExactly(bytes);
        return bytes;
    }

    private static byte[] Packed(string text)
    {
        var bytes = Encoding.UTF8.GetBytes(text);
        var packed = new byte[BrotliEncoder.GetMaxCompressedLength(bytes.Length)];
        _ = BrotliEncoder.TryCompress(bytes, packed, out var length, quality: 11, window: 22);
        return packed[..length];
    }

    private static async Task<string> ThemeAsync()
    {
        await using var services = new ServiceCollection()
            .AddSingleton<IJSRuntime, NoScript>()
            .AddSingleton(typeof(ILogger<>), typeof(NullLogger<>))
            .BuildServiceProvider();
        await using var renderer = new HtmlRenderer(services, NullLoggerFactory.Instance);
        var theme = ParameterView.FromDictionary(
            new Dictionary<string, object?>
            {
                [nameof(MudThemeProvider.Theme)] = AppTheme.Custom,
                [nameof(MudThemeProvider.IsDarkMode)] = true,
                [nameof(MudThemeProvider.DefaultScrollbar)] = true,
            }
        );
        return await renderer.Dispatcher.InvokeAsync(async () =>
            (await renderer.RenderComponentAsync<MudThemeProvider>(theme)).ToHtmlString()
        );
    }

    private sealed class NoScript : IJSRuntime
    {
        public ValueTask<TValue> InvokeAsync<TValue>(string identifier, object?[]? arguments)
        {
            return default;
        }

        public ValueTask<TValue> InvokeAsync<TValue>(
            string identifier,
            CancellationToken cancellationToken,
            object?[]? arguments
        )
        {
            return default;
        }
    }

    [GeneratedRegex(@"\.\./Fonts/(?<name>[\w-]+\.woff2)")]
    private static partial Regex FontFile();

    [GeneratedRegex("</?style[^>]*>")]
    private static partial Regex StyleTag();

    [GeneratedRegex("\"#(?<name>[A-Z][A-Za-z]+)\"")]
    private static partial Regex IconName();

    [GeneratedRegex("__[A-Z]+__|>null<|></symbol>")]
    private static partial Regex Placeholder();

    private static bool SiteSelfTestPasses()
    {
        const string Link = "https://a.net/clips/Q";
        var recorded = new DateTimeOffset(new DateTime(2026, 12, 10, 14, 5, 0, DateTimeKind.Local));
        var page = PageOf(new("<b>\"x\"", 1920, 1080, recorded, "e30="), Link, false, false);
        var light = PageOf(new("x", 0, 0, recorded, "e30="), Link, true, true);
        var script = Script();
        var styles = StylesOf("<style class='x'>:root{}</style>");
        return page.Contains("<title>&lt;b&gt;&quot;x&quot;</title>", StringComparison.Ordinal)
            && !page.Contains("<b>", StringComparison.Ordinal)
            && !page.Contains("og:image", StringComparison.Ordinal)
            && page.Contains($"og:video\" content=\"{Link}.mp4\"", StringComparison.Ordinal)
            && page.Contains("/clips/card.json\"", StringComparison.Ordinal)
            && page.Contains("og:title\" content=\"&lt;b&gt;", StringComparison.Ordinal)
            && page.Contains("content=\"10th of December 2026 at 14h05\"", StringComparison.Ordinal)
            && page.Contains("og:pubdate\" content=\"2026-12-10T14:05:00", StringComparison.Ordinal)
            && page.Contains("<meta name=\"clip\" content=\"e30=\">", StringComparison.Ordinal)
            && page.Contains("og:video:width\" content=\"1920\"", StringComparison.Ordinal)
            && !light.Contains("og:video:width", StringComparison.Ordinal)
            && light.Contains($"og:video\" content=\"{Link}.small.mp4\"", StringComparison.Ordinal)
            && light.Contains(
                $"<video src=\"{Link}.mp4\" poster=\"{Link}.jpg\"",
                StringComparison.Ordinal
            )
            && script.Contains(ClientId, StringComparison.Ordinal)
            && !Placeholder().IsMatch(script)
            && !styles.Contains("../Fonts", StringComparison.Ordinal)
            && !styles.Contains("<style", StringComparison.Ordinal);
    }
}
