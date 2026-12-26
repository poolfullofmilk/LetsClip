using System.Windows.Media;
using System.Windows.Media.Effects;

namespace LetsShared.Desktop.Interop;

public static class WindowShadow
{
    public static DropShadowEffect Panel { get; } =
        (DropShadowEffect)
            new DropShadowEffect
            {
                BlurRadius = 30,
                ShadowDepth = 0,
                Opacity = 0.4,
                Color = Colors.Black,
            }.GetAsFrozen();
}
