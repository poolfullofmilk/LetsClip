using System.Runtime.InteropServices;
using LetsClip.Data.ViewModels;
using LetsShared.Desktop.Interop;

namespace LetsClip.Services.Capture;

public static unsafe partial class MonitorCatalog
{
    private const uint SoftwareAdapter = 0x2;
    private static readonly Guid s_factoryId = new("770aae78-f26f-4dba-a829-253c83d1b387");

    public static IReadOnlyList<MonitorInfo> Enumerate()
    {
        var details = DisplayDetails.Read();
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
                                detail?.Name ?? "",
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
                            FriendlyName = DisplayDetails.NameOf(monitor.FriendlyName, index),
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
}
