using System.Drawing;
using System.Drawing.Drawing2D;
using System.Drawing.Imaging;
using System.Runtime.InteropServices;
using LetsClip.Data.Helpers;
using LetsClip.Services.Games;
using LetsClip.Services.Integration;
using LetsClip.Services.Media;

namespace LetsClip.Desktop.Interop;

public static class GameTile
{
    private const int Side = 128;
    private const int TileSide = 64;

    private static readonly double[] s_marks = [0.2, 0.35, 0.5, 0.65, 0.8];

    private static readonly SemaphoreSlim s_making = new(4);

    public static async Task<string?> FileAsync(string? path, string? name)
    {
        if (path is null && string.IsNullOrEmpty(name))
        {
            return null;
        }

        await s_making.WaitAsync();
        try
        {
            var executable = path is null ? null : new FileInfo(path);
            var version = executable is { Exists: true }
                ? $"{executable.Length:x}-{executable.LastWriteTimeUtc.Ticks:x}"
                : "0";
            var key = path is null ? GameIcons.PlainName(name!) : FilePaths.KeyOf(path);
            var file = Path.Combine(
                AppInfo.ThumbnailsDirectory,
                $"icon-{key}-{version}-{GameIcons.ListedAt:x}.png"
            );
            if (File.Exists(file))
            {
                return file;
            }

            var older = Directory.GetFiles(AppInfo.ThumbnailsDirectory, $"icon-{key}-*.png");
            Bitmap? picture;
            try
            {
                picture = await GameIcons.PictureAsync(path, name) is { } bytes
                    ? new Bitmap(new MemoryStream(bytes))
                    : OwnIconOf(executable);
            }
            catch (Exception exception)
                when (NetworkTrouble.IsPassing(exception, CancellationToken.None))
            {
                if (older.Length > 0)
                {
                    return older[0];
                }

                picture = OwnIconOf(executable);
                file = Path.Combine(AppInfo.ThumbnailsDirectory, $"icon-{key}-{version}-0.png");
            }

            if (picture is null)
            {
                return null;
            }

            using (picture)
            using (var tile = TileOf(picture))
            {
                var temporary = $"{file}.{Guid.NewGuid():N}.tmp";
                tile.Save(temporary, ImageFormat.Png);
                foreach (var old in older)
                {
                    ClipLibrary.TryDelete(old);
                }

                File.Move(temporary, file, overwrite: true);
            }

            return file;
        }
        catch (Exception exception)
            when (exception
                    is IOException
                        or UnauthorizedAccessException
                        or ExternalException
                        or ArgumentException
            )
        {
            return null;
        }
        finally
        {
            s_making.Release();
        }
    }

    private static Bitmap? OwnIconOf(FileInfo? executable)
    {
        if (executable is not { Exists: true })
        {
            return null;
        }

        using var icon = Icon.ExtractIcon(executable.FullName, 0, 256)
            ?? executable
                .Directory?.EnumerateFiles("*.ico")
                .Select(file => new Icon(file.FullName, 256, 256))
                .FirstOrDefault();
        return icon?.ToBitmap();
    }

    private static Bitmap TileOf(Bitmap picture)
    {
        using var whole = Drawn(
            picture,
            new Rectangle(default, picture.Size),
            (float)Side / Math.Max(picture.Width, picture.Height),
            Side,
            Color.Transparent
        );
        List<(Point Spot, Color Color)> solid =
        [
            .. from top in Enumerable.Range(0, Side)
            from left in Enumerable.Range(0, Side)
            let color = whole.GetPixel(left, top)
            where color.A > 128
            select (new Point(left, top), color),
        ];
        if (solid.Count == 0)
        {
            return new Bitmap(whole, TileSide, TileSide);
        }

        var box = Rectangle.FromLTRB(
            solid.Min(pixel => pixel.Spot.X),
            solid.Min(pixel => pixel.Spot.Y),
            solid.Max(pixel => pixel.Spot.X) + 1,
            solid.Max(pixel => pixel.Spot.Y) + 1
        );
        var isSquare = IsSquare(whole, box);
        if (isSquare)
        {
            var frame = FrameOf(whole, box);
            box.Inflate(-frame, -frame);
        }

        return Drawn(
            whole,
            box,
            isSquare
                ? (float)TileSide / Math.Min(box.Width, box.Height)
                : 0.74f * TileSide / Math.Max(box.Width, box.Height),
            TileSide,
            GroundOf([.. solid.Select(pixel => pixel.Color)])
        );
    }

    private static Bitmap Drawn(Bitmap picture, Rectangle part, float scale, int side, Color ground)
    {
        var drawn = new Bitmap(side, side);
        using var canvas = Graphics.FromImage(drawn);
        using var edges = new ImageAttributes();
        edges.SetWrapMode(WrapMode.TileFlipXY);
        canvas.InterpolationMode = InterpolationMode.HighQualityBicubic;
        canvas.PixelOffsetMode = PixelOffsetMode.HighQuality;
        canvas.Clear(ground);

        var (width, height) = (part.Width * scale, part.Height * scale);
        var (left, top) = ((side - width) / 2, (side - height) / 2);
        canvas.DrawImage(
            picture,
            [new PointF(left, top), new PointF(left + width, top), new PointF(left, top + height)],
            part,
            GraphicsUnit.Pixel,
            edges
        );
        return drawn;
    }

    private static Color Inside(Bitmap picture, Rectangle box, int edge, int along, int depth)
    {
        return edge switch
        {
            0 => picture.GetPixel(box.Left + along, box.Top + depth),
            1 => picture.GetPixel(box.Left + along, box.Bottom - 1 - depth),
            2 => picture.GetPixel(box.Left + depth, box.Top + along),
            _ => picture.GetPixel(box.Right - 1 - depth, box.Top + along),
        };
    }

    private static bool IsSquare(Bitmap picture, Rectangle box)
    {
        return Math.Abs(box.Width - box.Height) < Side / 25
            && Math.Min(box.Width, box.Height) > Side / 2
            && Enumerable
                .Range(0, 4)
                .All(edge =>
                {
                    var length = edge < 2 ? box.Width : box.Height;
                    return Enumerable
                            .Range(0, length)
                            .Count(along => Inside(picture, box, edge, along, 1).A > 200)
                        > length / 2;
                });
    }

    private static int FrameOf(Bitmap picture, Rectangle box)
    {
        var limit = Side / 8;
        List<(int Depth, Color Color)> walks =
        [
            .. from edge in Enumerable.Range(0, 4)
            from mark in s_marks
            let along = (int)(mark * (edge < 2 ? box.Width : box.Height))
            let first = Inside(picture, box, edge, along, 1)
            let depth = Enumerable
                .Range(1, limit)
                .FirstOrDefault(
                    depth => Distance(first, Inside(picture, box, edge, along, depth)) > 60,
                    limit
                )
            select (depth, first),
        ];
        var deepest = walks.Max(walk => walk.Depth);
        return
            deepest < limit
            && deepest - walks.Min(walk => walk.Depth) <= 3
            && walks.TrueForAll(walk => Distance(walk.Color, walks[0].Color) < 90)
            ? deepest + 2
            : 0;
    }

    private static double Distance(Color one, Color other)
    {
        return Math.Sqrt(
            Math.Pow(one.R - other.R, 2)
                + Math.Pow(one.G - other.G, 2)
                + Math.Pow(one.B - other.B, 2)
        );
    }

    private static Color GroundOf(IReadOnlyList<Color> colors)
    {
        double Weight(Color color) =>
            1
            + (
                Math.Pow(
                    Math.Max(color.R, Math.Max(color.G, color.B))
                        - Math.Min(color.R, Math.Min(color.G, color.B)),
                    2
                ) / 400
            );

        var weight = colors.Sum(Weight);
        double[] mean =
        [
            colors.Sum(color => color.R * Weight(color)) / weight,
            colors.Sum(color => color.G * Weight(color)) / weight,
            colors.Sum(color => color.B * Weight(color)) / weight,
        ];
        var brightest = Math.Max(1, mean.Max());
        var tint = Math.Min(1, (brightest - mean.Min()) / brightest * 1.1);
        int Dark(double channel) =>
            (int)Math.Round((channel * 58 / brightest * tint) + (36 * (1 - tint)));

        return Color.FromArgb(Dark(mean[0]), Dark(mean[1]), Dark(mean[2]));
    }
}
