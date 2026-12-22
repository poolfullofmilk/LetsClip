using System.Runtime.InteropServices;

namespace LetsShared.Desktop.Interop;

public static partial class WindowFocus
{
    public static void HandOver(uint process = uint.MaxValue)
    {
        _ = AllowSetForegroundWindow(process);
    }

    [LibraryImport("user32.dll")]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static partial bool AllowSetForegroundWindow(uint processId);
}
