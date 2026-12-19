using System.Buffers.Binary;
using System.Diagnostics;
using System.Globalization;
using System.Text;

namespace LetsClip.Services.Media;

internal static class Mp4Index
{
    private const int LargestIndex = 1 << 28;

    static Mp4Index()
    {
        Debug.Assert(SelfTestPasses());
    }

    public static List<(int Stream, double Time, long Size, bool Key)> Read(
        string path,
        double? pictureSeconds
    )
    {
        using var file = new FileStream(
            path,
            FileMode.Open,
            FileAccess.Read,
            FileShare.ReadWrite | FileShare.Delete,
            bufferSize: 0
        );
        var header = new byte[16];
        for (long at = 0, size; at < file.Length; at += size)
        {
            file.Position = at;
            file.ReadAtLeast(header, 8, throwOnEndOfStream: false);
            (size, var start) = SizeOf(header, file.Length - at);
            if (TypeAt(header, 4) == "moov" && size - start <= LargestIndex)
            {
                var index = new byte[size - start];
                file.Position = at + start;
                file.ReadExactly(index);
                return PacketsOf(index, pictureSeconds);
            }
        }

        throw new InvalidDataException("No Index");
    }

    private static List<(int Stream, double Time, long Size, bool Key)> PacketsOf(
        ReadOnlyMemory<byte> index,
        double? pictureSeconds
    )
    {
        var boxes = BoxesOf(index);
        Require(!boxes.Exists(box => box.Type == "mvex"), "Fragmented");
        var movieScale = ScaleOf(Find(index, "mvhd"));
        List<(int, double, long, bool)> packets = [];
        foreach (
            var (stream, track) in boxes
                .Where(box => box.Type == "trak")
                .Select(box => box.Body)
                .Index()
        )
        {
            var media = Find(track, "mdia");
            var tables = Find(media, "minf", "stbl");
            Require(IntAt(Find(tables, "stts"), 4) > 0, "A Track Without Times");
            var kind = TypeAt(Find(media, "hdlr"), 8);
            if (kind is not ("vide" or "soun"))
            {
                continue;
            }

            var scale = ScaleOf(Find(media, "mdhd"));
            var edits = EditsOf(Find(track, "edts", "elst"), scale, movieScale);
            var (shown, seconds) = TrackOf(tables, edits, scale, isSound: kind == "soun");
            Require(
                kind == "soun"
                    || pictureSeconds is null
                    || Math.Abs(seconds - pictureSeconds.Value) * shown.Count <= seconds,
                "Another Length"
            );
            packets.AddRange(
                shown.Select(packet => (stream, packet.Time, packet.Size, packet.Key))
            );
        }

        return packets;
    }

    private static (List<(double Time, long Size, bool Key)> Packets, double Seconds) TrackOf(
        ReadOnlyMemory<byte> tables,
        (long Empty, long Start, long Length)? edit,
        long scale,
        bool isSound
    )
    {
        Require(IntAt(Find(tables, "stsd"), 4) == 1, "Several Formats");
        Require(
            !BoxesOf(tables)
                .Exists(box =>
                    box.Type == "stps" || (box.Type == "sbgp" && TypeAt(box.Body, 4) == "rap ")
                ),
            "Partial Keyframes"
        );

        var sizes = Find(tables, "stsz");
        var samples = IntAt(sizes, 8);
        Require(IntAt(sizes, 4) == 0 && samples > 0, "Samples Of One Size");
        var durations = SpreadOf(Find(tables, "stts"), samples);
        var composition = Find(tables, "ctts");
        var offsets = composition.IsEmpty ? null : SpreadOf(composition, samples);
        var shift = offsets is null ? 0 : ShiftOf(composition);
        var keys = KeysOf(Find(tables, "stss"), samples, isSound);

        var starts = new long[samples + 1];
        starts[0] = -shift;
        for (var sample = 0; sample < samples; sample++)
        {
            Require(durations[sample] >= 0, "A Long Sample");
            starts[sample + 1] = starts[sample] + durations[sample];
        }

        var length = starts[samples] + shift;
        var (first, last) = (0, samples);
        var times = starts;
        if (edit is var (empty, start, shown))
        {
            first = FirstOf(
                starts,
                offsets,
                keys,
                (isSound ? Math.Max(start - scale, starts[0]) : start) - shift
            );
            (times, last) = EditedOf(
                starts,
                offsets,
                keys,
                first,
                shift,
                (empty, start, shown),
                isSound
            );
            length = Math.Min(length, empty + shown);
        }

        var tick = 1.0 / scale;
        List<(double, long, bool)> packets = [];
        for (var sample = first; sample < last; sample++)
        {
            packets.Add(
                (
                    AsPrinted(tick * (times[sample] + shift + (offsets?[sample] ?? 0))),
                    IntAt(sizes, 12 + (sample * 4)),
                    keys[sample]
                )
            );
        }

        return (packets, length * tick);
    }

    private static (long[] Times, int Last) EditedOf(
        long[] starts,
        int[]? offsets,
        bool[] keys,
        int first,
        long shift,
        (long Empty, long Start, long Length) edit,
        bool isSound
    )
    {
        var times = new long[starts.Length];
        var samples = keys.Length;
        var end = edit.Start + edit.Length;
        var clock = edit.Empty - shift;
        var earliest = -1L;
        var hasBegun = false;
        var passedKeyframe = false;
        var sample = first;
        for (; sample < samples; sample++)
        {
            var offset = offsets?[sample] ?? 0;
            var shown = starts[sample] + shift + offset;
            var lasts = sample + 1 < samples ? starts[sample + 1] - starts[sample] : edit.Length;
            var isInside = shown >= edit.Start && shown < end;
            var overlaps = isSound && shown < edit.Start && shown + lasts > edit.Start;
            if (isInside)
            {
                var corrected = clock + offset + shift;
                earliest = earliest < 0 ? corrected : Math.Min(earliest, corrected);
            }
            else if (overlaps)
            {
                clock -= edit.Start - shown;
            }

            if ((isInside || overlaps) && !hasBegun)
            {
                hasBegun = true;
                var before = clock;
                for (var earlier = sample - 1; earlier >= first; earlier--)
                {
                    before -= starts[earlier + 1] - starts[earlier];
                    times[earlier] = before;
                }
            }

            times[sample] = clock;
            if (hasBegun)
            {
                clock += lasts;
            }

            if (shown + lasts >= end && (isSound || keys[sample]))
            {
                if (offsets is null || isSound || passedKeyframe)
                {
                    sample++;
                    break;
                }

                passedKeyframe = true;
            }
        }

        var late = isSound ? 0 : Math.Max(0, earliest - edit.Empty);
        for (var listed = first; listed < sample; listed++)
        {
            times[listed] -= late;
        }

        return (times, sample);
    }

    private static int FirstOf(long[] starts, int[]? offsets, bool[] keys, long wanted)
    {
        var found = Array.FindLastIndex(starts, keys.Length - 1, start => start <= wanted);
        while (found >= 0 && !(keys[found] && starts[found] + (offsets?[found] ?? 0) <= wanted))
        {
            found--;
        }

        Require(found >= 0, "No Keyframe Before The Start");
        return found;
    }

    private static (long Empty, long Start, long Length)? EditsOf(
        ReadOnlyMemory<byte> list,
        long scale,
        long movieScale
    )
    {
        if (list.IsEmpty || IntAt(list, 4) == 0)
        {
            return null;
        }

        var isWide = list.Span[0] == 1;
        var empty = 0L;
        for (var at = 8; at < list.Length; at += isWide ? 20 : 12)
        {
            var asked = isWide ? LongAt(list, at) : (uint)IntAt(list, at);
            var start = isWide ? LongAt(list, at + 8) : IntAt(list, at + 4);
            var length = (long)((((Int128)asked * scale) + (movieScale / 2)) / movieScale);
            if (start >= 0)
            {
                Require(at + (isWide ? 20 : 12) == list.Length, "Several Edits");
                return (empty, start, length);
            }

            empty += length;
        }

        throw new InvalidDataException("Only Empty Edits");
    }

    private static bool[] KeysOf(ReadOnlyMemory<byte> list, int samples, bool isSound)
    {
        Require(list.IsEmpty == isSound, "Unusual Keyframes");
        var keys = new bool[samples];
        if (isSound)
        {
            Array.Fill(keys, true);
            return keys;
        }

        for (var key = 0; key < IntAt(list, 4); key++)
        {
            keys[IntAt(list, 8 + (key * 4)) - 1] = true;
        }

        return keys;
    }

    private static int[] SpreadOf(ReadOnlyMemory<byte> runs, int samples)
    {
        var values = new int[samples];
        var filled = 0;
        for (var run = 0; run < IntAt(runs, 4); run++)
        {
            var count = IntAt(runs, 8 + (run * 8));
            values.AsSpan(filled, count).Fill(IntAt(runs, 12 + (run * 8)));
            filled += count;
        }

        Require(filled == samples, "A Table Too Short");
        return values;
    }

    private static long ShiftOf(ReadOnlyMemory<byte> composition)
    {
        var shift = 0L;
        for (var run = 0; run + 2 < IntAt(composition, 4); run++)
        {
            shift = Math.Max(shift, -(long)IntAt(composition, 12 + (run * 8)));
        }

        return shift;
    }

    private static List<(string Type, ReadOnlyMemory<byte> Body)> BoxesOf(ReadOnlyMemory<byte> data)
    {
        List<(string, ReadOnlyMemory<byte>)> boxes = [];
        while (data.Length >= 8)
        {
            var (size, start) = SizeOf(data.Span, data.Length);
            boxes.Add((TypeAt(data, 4), data[start..(int)size]));
            data = data[(int)size..];
        }

        return boxes;
    }

    private static ReadOnlyMemory<byte> Find(
        ReadOnlyMemory<byte> data,
        params ReadOnlySpan<string> path
    )
    {
        foreach (var type in path)
        {
            data = BoxesOf(data).Find(box => box.Type == type).Body;
        }

        return data;
    }

    private static (long Size, int Start) SizeOf(ReadOnlySpan<byte> header, long left)
    {
        var size = (long)BinaryPrimitives.ReadUInt32BigEndian(header);
        var start = size == 1 ? 16 : 8;
        size = size switch
        {
            0 => left,
            1 => BinaryPrimitives.ReadInt64BigEndian(header[8..]),
            _ => size,
        };
        Require(size >= start && size <= left, "A Broken Box");
        return (size, start);
    }

    private static long ScaleOf(ReadOnlyMemory<byte> header)
    {
        var scale = IntAt(header, header.Span[0] == 1 ? 20 : 12);
        Require(scale > 0, "No Time Scale");
        return scale;
    }

    private static int IntAt(ReadOnlyMemory<byte> data, int at)
    {
        return BinaryPrimitives.ReadInt32BigEndian(data.Span[at..]);
    }

    private static long LongAt(ReadOnlyMemory<byte> data, int at)
    {
        return BinaryPrimitives.ReadInt64BigEndian(data.Span[at..]);
    }

    private static string TypeAt(ReadOnlyMemory<byte> data, int at)
    {
        return Encoding.Latin1.GetString(data.Span.Slice(at, 4));
    }

    private static double AsPrinted(double seconds)
    {
        Span<char> text = stackalloc char[40];
        _ = seconds.TryFormat(text, out var length, "F6", CultureInfo.InvariantCulture);
        return double.Parse(text[..length], CultureInfo.InvariantCulture);
    }

    private static void Require(bool condition, string otherwise)
    {
        if (!condition)
        {
            throw new InvalidDataException(otherwise);
        }
    }

    private static bool SelfTestPasses()
    {
        static byte[] Ints(params int[] values)
        {
            return [.. values.SelectMany(value => BitConverter.GetBytes(value).Reverse())];
        }

        static byte[] Box(string type, params byte[][] parts)
        {
            return
            [
                .. Ints(8 + parts.Sum(part => part.Length)),
                .. Encoding.Latin1.GetBytes(type),
                .. parts.SelectMany(part => part),
            ];
        }

        static byte[] Track(string kind, int start, int length, params byte[][] tables)
        {
            return Box(
                "trak",
                Box("edts", Box("elst", Ints(0, 1, length, start, 1 << 16))),
                Box(
                    "mdia",
                    Box("mdhd", Ints(0, 0, 0, 1000, 0)),
                    Box("hdlr", Ints(0, 0), Encoding.Latin1.GetBytes(kind)),
                    Box("minf", Box("stbl", [Box("stsd", Ints(0, 1)), .. tables]))
                )
            );
        }

        byte[] index =
        [
            .. Box("mvhd", Ints(0, 0, 0, 1000, 0)),
            .. Track(
                "vide",
                100,
                400,
                Box("stts", Ints(0, 1, 4, 100)),
                Box("ctts", Ints(0, 3, 1, 100, 1, 300, 2, 0)),
                Box("stss", Ints(0, 1, 1)),
                Box("stsz", Ints(0, 0, 4, 10, 20, 30, 40))
            ),
            .. Track(
                "soun",
                150,
                200,
                Box("stts", Ints(0, 1, 4, 100)),
                Box("stsz", Ints(0, 0, 4, 1, 2, 3, 4))
            ),
        ];
        return PacketsOf(index, 0.4)
            .SequenceEqual([
                (0, 0, 10, true),
                (0, 0.3, 20, false),
                (0, 0.1, 30, false),
                (0, 0.2, 40, false),
                (1, -0.15, 1, true),
                (1, -0.05, 2, true),
                (1, 0.05, 3, true),
                (1, 0.15, 4, true),
            ]);
    }
}
