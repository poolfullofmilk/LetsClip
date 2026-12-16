using System.Runtime.InteropServices;

namespace LetsShared.Desktop.Interop;

public static partial class WindowIcon
{
    private const uint SetIcon = 0x0080;
    private const nint BigIcon = 1;
    private const int TaskbarIconSize = 24;
    private const int IconsChanged = 0x08000000;

    public static void Apply(nint window)
    {
        // WPF Hands Over 32 Px And The Taskbar Shrinks It
        var pixels = (int)(TaskbarIconSize * GetDpiForSystem() / 96);
        if (Extract(Environment.ProcessPath!, pixels) is var icon and not 0)
        {
            _ = SendMessage(window, SetIcon, BigIcon, icon);
        }
    }

    public static nint Extract(string executable, int pixels)
    {
        var icons = new nint[1];
        return PrivateExtractIcons(executable, 0, pixels, pixels, icons, 0, 1, 0) == 1
            ? icons[0]
            : 0;
    }

    public static void Refresh()
    {
        // Windows Keeps An Exe's Old Icon Until Told
        SHChangeNotify(IconsChanged, 0, 0, 0);
    }

    [LibraryImport("user32.dll")]
    private static partial uint GetDpiForSystem();

    [LibraryImport("user32.dll", EntryPoint = "SendMessageW")]
    private static partial nint SendMessage(nint window, uint message, nint wide, nint low);

    [LibraryImport("shell32.dll")]
    private static partial void SHChangeNotify(int change, uint flags, nint first, nint second);

    [LibraryImport(
        "user32.dll",
        EntryPoint = "PrivateExtractIconsW",
        StringMarshalling = StringMarshalling.Utf16
    )]
    private static partial uint PrivateExtractIcons(
        string file,
        int index,
        int width,
        int height,
        [Out] nint[] icons,
        nint ids,
        uint count,
        uint flags
    );
}
