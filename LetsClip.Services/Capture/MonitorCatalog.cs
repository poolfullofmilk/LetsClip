using System.Runtime.InteropServices;
using LetsClip.Data.ViewModels;

namespace LetsClip.Services.Capture;

public static unsafe partial class MonitorCatalog
{
    private const uint SoftwareAdapter = 0x2;
    private const uint OnlyActivePaths = 0x2;
    private const int SourceNameRequest = 1;
    private const int TargetNameRequest = 2;
    private const int AdvancedColorRequest = 9;
    private const int InsufficientBuffer = 122;
    private static readonly Guid s_factoryId = new("770aae78-f26f-4dba-a829-253c83d1b387");

    public static IReadOnlyList<MonitorInfo> Enumerate()
    {
        var details = DisplayDetails();
        var monitors = new List<MonitorInfo>();
        ForEachHardwareAdapter(
            (adapter, adapterIndex, adapterDescription) =>
            {
                for (uint outputIndex = 0; ; outputIndex++)
                {
                    if (Call(adapter, 7, outputIndex, out var output) < 0)
                    {
                        break;
                    }

                    try
                    {
                        OutputDescription description;
                        _ = (
                            (delegate* unmanaged[Stdcall]<nint, OutputDescription*, int>)Method(
                                output,
                                7
                            )
                        )(output, &description);
                        var gdiName = new string(description.DeviceName).TrimEnd('\0');
                        if (description.AttachedToDesktop == 0)
                        {
                            continue;
                        }

                        details.TryGetValue(gdiName, out var detail);
                        var width = description.Right - description.Left;
                        var height = description.Bottom - description.Top;
                        monitors.Add(
                            new MonitorInfo(
                                detail?.DevicePath ?? gdiName,
                                detail?.FriendlyName?.Trim() ?? "",
                                description.Left,
                                description.Top,
                                width,
                                height,
                                RotationOf(description.Rotation),
                                detail?.RefreshRate ?? 60,
                                description.Left == 0 && description.Top == 0,
                                detail?.IsHdr ?? false,
                                adapterIndex,
                                (int)outputIndex
                            )
                        );
                    }
                    finally
                    {
                        Release(output);
                    }
                }
            }
        );

        return
        [
            .. monitors
                .OrderBy(monitor => monitor.Left)
                .ThenBy(monitor => monitor.Top)
                .Select(
                    (monitor, index) =>
                        monitor with
                        {
                            FriendlyName =
                                monitor.FriendlyName.Length > 0
                                    ? $"{monitor.FriendlyName} (Monitor {index + 1})"
                                    : $"Monitor {index + 1}",
                        }
                ),
        ];
    }

    public static MonitorInfo? Find(IEnumerable<MonitorInfo> monitors, string? devicePath)
    {
        return monitors.FirstOrDefault(monitor =>
            string.Equals(monitor.DevicePath, devicePath, StringComparison.OrdinalIgnoreCase)
        );
    }

    public static MonitorInfo? MonitorOf(IEnumerable<MonitorInfo> monitors, nint window)
    {
        if (!GetWindowRect(window, out var bounds))
        {
            return null;
        }

        return MonitorAt(
            monitors,
            (bounds.Left + bounds.Right) / 2,
            (bounds.Top + bounds.Bottom) / 2
        );
    }

    public static MonitorInfo? PartHolding(IEnumerable<MonitorInfo> monitors, nint window)
    {
        var corner = default(ScreenPoint);
        if (
            MonitorOf(monitors, window) is not { } monitor
            || ClientSizeOf(window) is not { } size
            || !ClientToScreen(window, ref corner)
        )
        {
            return null;
        }

        var left = Math.Max(monitor.Left, corner.X);
        return monitor with
        {
            Left = left,
            Top = Math.Max(monitor.Top, corner.Y),
            Width = Math.Min(monitor.Left + monitor.Width, corner.X + size.Width) - left,
        };
    }

    public static MonitorInfo? UnderPointer(IEnumerable<MonitorInfo> monitors)
    {
        return GetCursorPos(out var point) ? MonitorAt(monitors, point.X, point.Y) : null;
    }

    private static MonitorInfo? MonitorAt(IEnumerable<MonitorInfo> monitors, int left, int top)
    {
        return monitors.FirstOrDefault(monitor =>
            left >= monitor.Left
            && left < monitor.Left + monitor.Width
            && top >= monitor.Top
            && top < monitor.Top + monitor.Height
        );
    }

    public static MonitorInfo? FilledBy(IEnumerable<MonitorInfo> monitors, nint window)
    {
        return GetWindowRect(window, out var bounds)
            ? monitors.FirstOrDefault(monitor =>
                bounds.Left <= monitor.Left
                && bounds.Top <= monitor.Top
                && bounds.Right >= monitor.Left + monitor.Width
                && bounds.Bottom >= monitor.Top + monitor.Height
            )
            : null;
    }

    public static bool IsOpen(nint window)
    {
        return GetWindowRect(window, out _);
    }

    public static (int Width, int Height)? ClientSizeOf(nint window)
    {
        return
            GetClientRect(window, out var bounds)
            && bounds.Right - bounds.Left > 1
            && bounds.Bottom - bounds.Top > 1
            ? (bounds.Right - bounds.Left, bounds.Bottom - bounds.Top)
            : null;
    }

    public static IReadOnlyList<int> AdapterVendors(int first)
    {
        var vendors = new List<(int Index, int Vendor)>();
        ForEachHardwareAdapter(
            (_, index, description) => vendors.Add((index, (int)description.VendorId))
        );
        return [.. vendors.OrderBy(card => card.Index != first).Select(card => card.Vendor)];
    }

    private static void ForEachHardwareAdapter(Action<nint, int, AdapterDescription> visit)
    {
        if (CreateDXGIFactory1(s_factoryId, out var factory) < 0)
        {
            return;
        }

        try
        {
            for (uint index = 0; Call(factory, 12, index, out var adapter) >= 0; index++)
            {
                try
                {
                    AdapterDescription description;
                    _ = (
                        (delegate* unmanaged[Stdcall]<nint, AdapterDescription*, int>)Method(
                            adapter,
                            10
                        )
                    )(adapter, &description);
                    if ((description.Flags & SoftwareAdapter) == 0)
                    {
                        visit(adapter, (int)index, description);
                    }
                }
                finally
                {
                    Release(adapter);
                }
            }
        }
        finally
        {
            Release(factory);
        }
    }

    private static int RotationOf(int dxgiRotation)
    {
        return dxgiRotation switch
        {
            2 => 90,
            3 => 180,
            4 => 270,
            _ => 0,
        };
    }

    private sealed record DisplayDetail(
        string DevicePath,
        string FriendlyName,
        bool IsHdr,
        int RefreshRate
    );

    private static Dictionary<string, DisplayDetail> DisplayDetails()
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
            var gdiName = new string(source.ViewGdiDeviceName).TrimEnd('\0');
            details.TryAdd(
                gdiName,
                new DisplayDetail(
                    new string(target.MonitorDevicePath).TrimEnd('\0'),
                    new string(target.MonitorFriendlyDeviceName).TrimEnd('\0'),
                    isHdr,
                    hertz > 1 ? hertz : 60
                )
            );
        }

        return details;
    }

    private static nint Method(nint instance, int slot)
    {
        return (*(nint**)instance)[slot];
    }

    private static int Call(nint instance, int slot, uint index, out nint result)
    {
        nint value = 0;
        var status = ((delegate* unmanaged[Stdcall]<nint, uint, nint*, int>)Method(instance, slot))(
            instance,
            index,
            &value
        );
        result = value;
        return status;
    }

    private static void Release(nint instance)
    {
        if (instance != 0)
        {
            _ = ((delegate* unmanaged[Stdcall]<nint, uint>)Method(instance, 2))(instance);
        }
    }

    [StructLayout(LayoutKind.Explicit, Size = 312)]
    private struct AdapterDescription
    {
        [FieldOffset(256)]
        public uint VendorId;

        [FieldOffset(304)]
        public uint Flags;
    }

    [StructLayout(LayoutKind.Sequential)]
    private struct OutputDescription
    {
        public fixed char DeviceName[32];
        public int Left;
        public int Top;
        public int Right;
        public int Bottom;
        public int AttachedToDesktop;
        public int Rotation;
        public nint Monitor;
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

    [LibraryImport("dxgi.dll")]
    private static partial int CreateDXGIFactory1(in Guid interfaceId, out nint factory);

    [LibraryImport("user32.dll")]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static partial bool GetWindowRect(nint window, out WindowBounds bounds);

    [LibraryImport("user32.dll")]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static partial bool GetClientRect(nint window, out WindowBounds bounds);

    private struct WindowBounds
    {
        public int Left;
        public int Top;
        public int Right;
        public int Bottom;
    }

    [LibraryImport("user32.dll")]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static partial bool GetCursorPos(out ScreenPoint point);

    [LibraryImport("user32.dll")]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static partial bool ClientToScreen(nint window, ref ScreenPoint point);

    private struct ScreenPoint
    {
        public int X;
        public int Y;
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
