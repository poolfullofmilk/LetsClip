using System.Runtime.InteropServices;

namespace LetsShared.Desktop.Interop;

public sealed record DisplayDetail(string DevicePath, string Name, int RefreshRate, bool IsHdr);

public static unsafe partial class DisplayDetails
{
    private const uint OnlyActivePaths = 0x2;
    private const int SourceNameRequest = 1;
    private const int TargetNameRequest = 2;
    private const int AdvancedColorRequest = 9;
    private const int InsufficientBuffer = 122;

    public static string NameOf(string? name, int index)
    {
        return string.IsNullOrEmpty(name)
            ? $"Monitor {index + 1}"
            : $"{name} (Monitor {index + 1})";
    }

    public static Dictionary<string, DisplayDetail> Read()
    {
        var details = new Dictionary<string, DisplayDetail>(StringComparer.OrdinalIgnoreCase);
        PathInfo[] paths;
        uint pathCount;
        int result;
        var attempts = 0;

        do
        {
            if (GetDisplayConfigBufferSizes(OnlyActivePaths, out pathCount, out var modeCount) != 0)
            {
                return details;
            }

            paths = new PathInfo[pathCount];
            var modes = new ModeInfo[modeCount];
            fixed (PathInfo* pathPointer = paths)
            fixed (ModeInfo* modePointer = modes)
            {
                result = QueryDisplayConfig(
                    OnlyActivePaths,
                    ref pathCount,
                    pathPointer,
                    ref modeCount,
                    modePointer,
                    0
                );
            }
        } while (result == InsufficientBuffer && ++attempts < 3);

        if (result != 0)
        {
            return details;
        }

        foreach (var path in paths.AsSpan(0, (int)pathCount))
        {
            var source = new SourceName
            {
                Type = SourceNameRequest,
                Size = (uint)sizeof(SourceName),
                AdapterLow = path.SourceAdapterLow,
                AdapterHigh = path.SourceAdapterHigh,
                Id = path.SourceId,
            };
            var target = new TargetName
            {
                Type = TargetNameRequest,
                Size = (uint)sizeof(TargetName),
                AdapterLow = path.TargetAdapterLow,
                AdapterHigh = path.TargetAdapterHigh,
                Id = path.TargetId,
            };
            var color = new AdvancedColor
            {
                Type = AdvancedColorRequest,
                Size = (uint)sizeof(AdvancedColor),
                AdapterLow = path.TargetAdapterLow,
                AdapterHigh = path.TargetAdapterHigh,
                Id = path.TargetId,
            };
            if (
                DisplayConfigGetDeviceInfo(&source) != 0
                || DisplayConfigGetDeviceInfo(&target) != 0
            )
            {
                continue;
            }

            var isHdr =
                DisplayConfigGetDeviceInfo(&color) == 0
                && (color.Value & 0x2) != 0
                && (color.Value & 0x4) == 0;
            var hertz =
                path.RefreshDenominator == 0
                    ? 0
                    : (int)Math.Round(path.RefreshNumerator / (double)path.RefreshDenominator);
            details.TryAdd(
                new string(source.ViewGdiDeviceName).TrimEnd('\0'),
                new DisplayDetail(
                    new string(target.MonitorDevicePath).TrimEnd('\0'),
                    new string(target.MonitorFriendlyDeviceName).TrimEnd('\0').Trim(),
                    hertz > 1 ? hertz : 60,
                    isHdr
                )
            );
        }

        return details;
    }

    [StructLayout(LayoutKind.Sequential)]
    private struct PathInfo
    {
        public uint SourceAdapterLow;
        public int SourceAdapterHigh;
        public uint SourceId;
        public uint SourceModeIndex;
        public uint SourceStatus;
        public uint TargetAdapterLow;
        public int TargetAdapterHigh;
        public uint TargetId;
        public uint TargetModeIndex;
        public uint OutputTechnology;
        public uint Rotation;
        public uint Scaling;
        public uint RefreshNumerator;
        public uint RefreshDenominator;
        public uint ScanLineOrdering;
        public int TargetAvailable;
        public uint TargetStatus;
        public uint Flags;
    }

    [StructLayout(LayoutKind.Explicit, Size = 64)]
    private struct ModeInfo
    {
        [FieldOffset(0)]
        public uint InfoType;
    }

    [StructLayout(LayoutKind.Sequential)]
    private struct SourceName
    {
        public int Type;
        public uint Size;
        public uint AdapterLow;
        public int AdapterHigh;
        public uint Id;
        public fixed char ViewGdiDeviceName[32];
    }

    [StructLayout(LayoutKind.Sequential)]
    private struct TargetName
    {
        public int Type;
        public uint Size;
        public uint AdapterLow;
        public int AdapterHigh;
        public uint Id;
        public uint Flags;
        public uint OutputTechnology;
        public ushort ManufactureId;
        public ushort ProductCodeId;
        public uint ConnectorInstance;
        public fixed char MonitorFriendlyDeviceName[64];
        public fixed char MonitorDevicePath[128];
    }

    [StructLayout(LayoutKind.Sequential)]
    private struct AdvancedColor
    {
        public int Type;
        public uint Size;
        public uint AdapterLow;
        public int AdapterHigh;
        public uint Id;
        public uint Value;
        public uint ColorEncoding;
        public uint BitsPerColorChannel;
    }

    [LibraryImport("user32.dll")]
    private static partial int GetDisplayConfigBufferSizes(
        uint flags,
        out uint pathCount,
        out uint modeCount
    );

    [LibraryImport("user32.dll")]
    private static partial int QueryDisplayConfig(
        uint flags,
        ref uint pathCount,
        PathInfo* paths,
        ref uint modeCount,
        ModeInfo* modes,
        nint topology
    );

    [LibraryImport("user32.dll")]
    private static partial int DisplayConfigGetDeviceInfo(void* request);
}
