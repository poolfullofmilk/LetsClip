using Microsoft.Extensions.DependencyInjection;
using MudBlazor;
using MudBlazor.Services;

namespace LetsShared.Look;

public static class AppTheme
{
    public const string InfoIcon = Icons.Material.Rounded.Notes;
    public const string UpdateIcon = Icons.Material.Rounded.SystemUpdateAlt;

    public const string BarOnPage = "#181818";

    private const string ChromeSurface = "#141414";
    private const string PageBackground = "#202020";
    private const string RaisedSurface = "#2a2a2a";

    private const string AccentBlue = "#3d8bfd";
    private const string AccentLight = "#b1d1fe";

    private const string TextStrong = "rgba(255,255,255, 0.85)";
    private const string TextMedium = "rgba(255,255,255, 0.60)";
    private const string TextFaint = "rgba(255,255,255, 0.35)";
    private const string LineStrong = "rgba(255,255,255, 0.15)";
    private const string LineFaint = "rgba(255,255,255, 0.10)";

    private const string SlightShadow = "0 0 10px rgba(0,0,0, 0.2)";
    private const string PanelShadow = "0 0 20px rgba(0,0,0, 0.4)";

    private const string BarShadow = "0 -16px 20px 20px rgba(0,0,0, 0.4)";

    public static readonly MudTheme Custom = new()
    {
        PaletteDark = new PaletteDark
        {
            Primary = Colors.Gray.Lighten1,
            Secondary = AccentBlue,
            Tertiary = TextMedium,

            Info = AccentLight,
            Warning = "#f5b544",

            PrimaryContrastText = ChromeSurface,
            InfoContrastText = ChromeSurface,

            AppbarBackground = ChromeSurface,
            AppbarText = TextStrong,
            DrawerIcon = TextStrong,

            Background = PageBackground,
            Surface = RaisedSurface,
            BackgroundGray = PageBackground,

            TextPrimary = TextStrong,
            TextSecondary = TextMedium,
            TextDisabled = TextFaint,

            ActionDefault = TextMedium,
            ActionDisabled = TextFaint,

            HoverOpacity = 0.12,

            PrimaryDarken = Colors.Gray.Darken2,
            PrimaryLighten = Colors.Gray.Lighten4,
            TertiaryDarken = Colors.Gray.Darken3,
            TertiaryLighten = Colors.Gray.Lighten2,

            Divider = LineStrong,
            DividerLight = LineFaint,
            LinesDefault = LineStrong,
            LinesInputs = LineStrong,

            Dark = RaisedSurface,
            DarkContrastText = TextStrong,
            DarkLighten = Colors.Gray.Darken3,
            DarkDarken = PageBackground,

            TableLines = LineStrong,
            TableStriped = "rgba(255,255,255, 0.05)",
            TableHover = "rgba(0,0,0, 0.12)",

            OverlayDark = "rgba(0, 0, 0, 0.5)",
            Black = "#000000",
            GrayLight = Colors.Gray.Lighten2,
            Skeleton = LineFaint,
        },
        Shadows = new Shadow
        {
            Elevation = ["none", SlightShadow, .. Enumerable.Repeat(PanelShadow, 23), BarShadow],
        },
        Typography = BuildTypography(),
        LayoutProperties = new LayoutProperties
        {
            DefaultBorderRadius = "15px",
            AppbarHeight = "55px",
        },
    };

    public static IServiceCollection AddLook(this IServiceCollection services)
    {
        return services.AddMudServices(configuration =>
        {
            var snackbars = configuration.SnackbarConfiguration;
            snackbars.ShowCloseIcon = false;
            snackbars.SuccessIcon = Icons.Material.Rounded.CheckCircle;
            snackbars.WarningIcon = Icons.Material.Rounded.Warning;
            snackbars.InfoIcon = InfoIcon;
            snackbars.ErrorIcon = Icons.Material.Rounded.Error;
            snackbars.PositionClass = Defaults.Classes.Position.BottomRight;

            snackbars.MaximumOpacity = 90;
            snackbars.ShowTransitionDuration = 220;
            snackbars.HideTransitionDuration = 220;

            var popovers = configuration.PopoverOptions;
            popovers.FlipMargin = 8;
            popovers.OverflowPadding = 8;
            popovers.ModalOverlay = true;
        });
    }

    private static Typography BuildTypography()
    {
        var typography = new Typography
        {
            Default = new DefaultTypography
            {
                FontFamily = ["Nunito", "Segoe UI", "Roboto", "Helvetica", "Arial"],
                FontSize = "1rem",
                LineHeight = "1.5",
            },
            Button = new ButtonTypography { LineHeight = "24px", TextTransform = "none" },
        };
        BaseTypography[] headings =
        [
            typography.H1,
            typography.H2,
            typography.H3,
            typography.H4,
            typography.H5,
            typography.H6,
        ];
        BaseTypography[] others =
        [
            typography.Default,
            typography.Subtitle1,
            typography.Subtitle2,
            typography.Body1,
            typography.Body2,
            typography.Button,
            typography.Caption,
            typography.Overline,
        ];
        foreach (var heading in headings)
        {
            heading.FontWeight = "700";
        }

        foreach (var variant in headings.Concat(others))
        {
            variant.LetterSpacing = "normal";
        }

        return typography;
    }
}
