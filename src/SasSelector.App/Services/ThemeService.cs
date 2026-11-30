using System.Windows;
using System.Windows.Media;
using SasSelector.App.Interop;
using SasSelector.Core.Models;

namespace SasSelector.App.Services;

public sealed record ThemeOption(AppTheme Theme, string DisplayName, string SwatchHex)
{
    public override string ToString() => DisplayName;
}

public sealed class ThemePalette
{
    public required AppTheme Theme { get; init; }
    public required bool IsDark { get; init; }
    public required Color Bg { get; init; }
    public required Color Card { get; init; }
    public required Color Surface { get; init; }
    public required Color SurfaceHover { get; init; }
    public required Color SurfaceAlt { get; init; }
    public required Color Line { get; init; }
    public required Color Text { get; init; }
    public required Color Muted { get; init; }
    public required Color Accent { get; init; }
    public required Color AccentBorder { get; init; }
    public required Color AccentSoftText { get; init; }
    public required Color AccentSelectedRow { get; init; }
    public required Color ActiveTileText { get; init; }
    public required Color SelectedTabText { get; init; }
    public required Color ToggleTrack { get; init; }
    public required Color ToggleKnobOff { get; init; }
    public required Color PowerOffRing { get; init; }
    public required Color PowerOffIcon { get; init; }
    public required Color PowerOnTop { get; init; }
    public required Color PowerOnBottom { get; init; }
    public required Color Ok { get; init; }
    public required Color Bad { get; init; }
    public required Color DangerText { get; init; }
    public required Color WarnBg { get; init; }
    public required Color WarnBorder { get; init; }
    public required Color WarnText { get; init; }
    public required Color OverlayBg { get; init; }
}

public static class ThemeService
{
    private static readonly IReadOnlyList<ThemeOption> AllOptions =
    [
        new(AppTheme.HiFiMidnight, "현재 기본 (HiFi Midnight)", "#3B82F6"),
        new(AppTheme.WindowsDark, "Windows Dark (Fluent 다크)", "#0078D4"),
        new(AppTheme.WindowsLight, "Windows Light (라이트 모드)", "#2563EB"),
        new(AppTheme.McIntoshBlue, "McIntosh Blue (오디오 블루)", "#0284C7"),
        new(AppTheme.TubeAmber, "Tube Amber (진공관 앰버 골드)", "#D97706"),
        new(AppTheme.EmeraldStudio, "Emerald Studio (에메랄드)", "#059669"),
        new(AppTheme.CrimsonBurgundy, "Crimson HiFi (버건디 레드)", "#E11D48")
    ];

    public static IReadOnlyList<ThemeOption> GetAvailableThemes() => AllOptions;

    public static AppTheme CurrentTheme { get; private set; } = AppTheme.HiFiMidnight;

    public static void ApplyTheme(AppTheme theme)
    {
        if (!Enum.IsDefined(typeof(AppTheme), theme))
            theme = AppTheme.HiFiMidnight;

        CurrentTheme = theme;
        var p = GetPalette(theme);
        var res = Application.Current?.Resources;
        if (res is null)
            return;

        res["BgColor"] = p.Bg;
        res["CardColor"] = p.Card;
        res["SurfaceColor"] = p.Surface;
        res["SurfaceHoverColor"] = p.SurfaceHover;
        res["SurfaceAltColor"] = p.SurfaceAlt;
        res["LineColor"] = p.Line;
        res["TextColor"] = p.Text;
        res["MutedColor"] = p.Muted;
        res["AccentColor"] = p.Accent;
        res["OkColor"] = p.Ok;
        res["BadColor"] = p.Bad;

        res["BgBrush"] = new SolidColorBrush(p.Bg);
        res["CardBrush"] = new SolidColorBrush(p.Card);
        res["SurfaceBrush"] = new SolidColorBrush(p.Surface);
        res["SurfaceHoverBrush"] = new SolidColorBrush(p.SurfaceHover);
        res["SurfaceAltBrush"] = new SolidColorBrush(p.SurfaceAlt);
        res["PopupBgBrush"] = new SolidColorBrush(p.Card);
        res["LineBrush"] = new SolidColorBrush(p.Line);
        res["TextBrush"] = new SolidColorBrush(p.Text);
        res["MutedBrush"] = new SolidColorBrush(p.Muted);
        res["AccentBrush"] = new SolidColorBrush(p.Accent);
        res["AccentBorderBrush"] = new SolidColorBrush(p.AccentBorder);
        res["AccentSoftTextBrush"] = new SolidColorBrush(p.AccentSoftText);
        res["AccentSelectedRowBrush"] = new SolidColorBrush(p.AccentSelectedRow);
        res["ActiveTileTextBrush"] = new SolidColorBrush(p.ActiveTileText);
        res["SelectedTabTextBrush"] = new SolidColorBrush(p.SelectedTabText);
        res["ToggleTrackBrush"] = new SolidColorBrush(p.ToggleTrack);
        res["ToggleKnobOffBrush"] = new SolidColorBrush(p.ToggleKnobOff);
        res["PowerOffRingBrush"] = new SolidColorBrush(p.PowerOffRing);
        res["PowerOffIconBrush"] = new SolidColorBrush(p.PowerOffIcon);
        res["OkBrush"] = new SolidColorBrush(p.Ok);
        res["BadBrush"] = new SolidColorBrush(p.Bad);
        res["DangerTextBrush"] = new SolidColorBrush(p.DangerText);
        res["WarnBgBrush"] = new SolidColorBrush(p.WarnBg);
        res["WarnBorderBrush"] = new SolidColorBrush(p.WarnBorder);
        res["WarnTextBrush"] = new SolidColorBrush(p.WarnText);
        res["OverlayBgBrush"] = new SolidColorBrush(p.OverlayBg);

        res["PowerOnRadialBrush"] = new RadialGradientBrush
        {
            GradientOrigin = new Point(0.5, 0.35),
            GradientStops =
            [
                new GradientStop(p.PowerOnTop, 0),
                new GradientStop(p.PowerOnBottom, 1)
            ]
        };

        if (Application.Current is not null)
        {
            foreach (Window win in Application.Current.Windows)
            {
                Win32WindowStyles.SetWindowTitleBarDarkMode(win, p.IsDark);
            }
        }
    }

    public static void ApplyWindowChrome(Window window)
    {
        Win32WindowStyles.SetWindowTitleBarDarkMode(window, GetPalette(CurrentTheme).IsDark);
    }

    public static ThemePalette GetPalette(AppTheme theme) => theme switch
    {
        AppTheme.WindowsDark => new ThemePalette
        {
            Theme = AppTheme.WindowsDark,
            IsDark = true,
            Bg = Hex("#1C1C1E"),
            Card = Hex("#262629"),
            Surface = Hex("#313135"),
            SurfaceHover = Hex("#3D3D42"),
            SurfaceAlt = Hex("#18181A"),
            Line = Hex("#3A3A3F"),
            Text = Hex("#F3F4F6"),
            Muted = Hex("#9CA3AF"),
            Accent = Hex("#0078D4"),
            AccentBorder = Hex("#60CDFF"),
            AccentSoftText = Hex("#7DD3FC"),
            AccentSelectedRow = Hex("#1F3B57"),
            ActiveTileText = Colors.White,
            SelectedTabText = Colors.White,
            ToggleTrack = Hex("#45454B"),
            ToggleKnobOff = Hex("#BDBDC4"),
            PowerOffRing = Hex("#4B4B52"),
            PowerOffIcon = Hex("#8E8E96"),
            PowerOnTop = Hex("#1B3D28"),
            PowerOnBottom = Hex("#0F2418"),
            Ok = Hex("#22C55E"),
            Bad = Hex("#EF4444"),
            DangerText = Hex("#FCA5A5"),
            WarnBg = Hex("#3A2A08"),
            WarnBorder = Hex("#7A5A12"),
            WarnText = Hex("#FCD34D"),
            OverlayBg = Hex("#F2262629")
        },

        AppTheme.WindowsLight => new ThemePalette
        {
            Theme = AppTheme.WindowsLight,
            IsDark = false,
            Bg = Hex("#F3F5F8"),
            Card = Hex("#FFFFFF"),
            Surface = Hex("#EAEEF5"),
            SurfaceHover = Hex("#DCE3EE"),
            SurfaceAlt = Hex("#F8FAFC"),
            Line = Hex("#CBD5E1"),
            Text = Hex("#111827"),
            Muted = Hex("#64748B"),
            Accent = Hex("#2563EB"),
            AccentBorder = Hex("#1D4ED8"),
            AccentSoftText = Hex("#1D4ED8"),
            AccentSelectedRow = Hex("#DBEAFE"),
            ActiveTileText = Colors.White,
            SelectedTabText = Hex("#111827"),
            ToggleTrack = Hex("#CBD5E1"),
            ToggleKnobOff = Hex("#FFFFFF"),
            PowerOffRing = Hex("#CBD5E1"),
            PowerOffIcon = Hex("#64748B"),
            PowerOnTop = Hex("#DCFCE7"),
            PowerOnBottom = Hex("#BBF7D0"),
            Ok = Hex("#16A34A"),
            Bad = Hex("#DC2626"),
            DangerText = Hex("#DC2626"),
            WarnBg = Hex("#FEF3C7"),
            WarnBorder = Hex("#F59E0B"),
            WarnText = Hex("#92400E"),
            OverlayBg = Hex("#F5FFFFFF")
        },

        AppTheme.McIntoshBlue => new ThemePalette
        {
            Theme = AppTheme.McIntoshBlue,
            IsDark = true,
            Bg = Hex("#070B10"),
            Card = Hex("#0F1722"),
            Surface = Hex("#162131"),
            SurfaceHover = Hex("#1E2D42"),
            SurfaceAlt = Hex("#0B1119"),
            Line = Hex("#233349"),
            Text = Hex("#EBF4FF"),
            Muted = Hex("#8BA2BE"),
            Accent = Hex("#0284C7"),
            AccentBorder = Hex("#38BDF8"),
            AccentSoftText = Hex("#7DD3FC"),
            AccentSelectedRow = Hex("#153A5B"),
            ActiveTileText = Colors.White,
            SelectedTabText = Colors.White,
            ToggleTrack = Hex("#243447"),
            ToggleKnobOff = Hex("#A0B2C6"),
            PowerOffRing = Hex("#2E4259"),
            PowerOffIcon = Hex("#6F88A3"),
            PowerOnTop = Hex("#134229"),
            PowerOnBottom = Hex("#0B2618"),
            Ok = Hex("#22C55E"),
            Bad = Hex("#EF4444"),
            DangerText = Hex("#FCA5A5"),
            WarnBg = Hex("#3A2A08"),
            WarnBorder = Hex("#7A5A12"),
            WarnText = Hex("#FCD34D"),
            OverlayBg = Hex("#F20F1722")
        },

        AppTheme.TubeAmber => new ThemePalette
        {
            Theme = AppTheme.TubeAmber,
            IsDark = true,
            Bg = Hex("#120E0B"),
            Card = Hex("#1C1612"),
            Surface = Hex("#261E18"),
            SurfaceHover = Hex("#32271F"),
            SurfaceAlt = Hex("#16110D"),
            Line = Hex("#382B22"),
            Text = Hex("#F5EFEA"),
            Muted = Hex("#A9988B"),
            Accent = Hex("#D97706"),
            AccentBorder = Hex("#FBBF24"),
            AccentSoftText = Hex("#FCD34D"),
            AccentSelectedRow = Hex("#4B2E12"),
            ActiveTileText = Colors.White,
            SelectedTabText = Colors.White,
            ToggleTrack = Hex("#3D2F26"),
            ToggleKnobOff = Hex("#C2B3A7"),
            PowerOffRing = Hex("#4A392E"),
            PowerOffIcon = Hex("#8F7C6D"),
            PowerOnTop = Hex("#3B2B11"),
            PowerOnBottom = Hex("#241908"),
            Ok = Hex("#22C55E"),
            Bad = Hex("#EF4444"),
            DangerText = Hex("#FCA5A5"),
            WarnBg = Hex("#3A2A08"),
            WarnBorder = Hex("#926514"),
            WarnText = Hex("#FDE68A"),
            OverlayBg = Hex("#F21C1612")
        },

        AppTheme.EmeraldStudio => new ThemePalette
        {
            Theme = AppTheme.EmeraldStudio,
            IsDark = true,
            Bg = Hex("#0A110F"),
            Card = Hex("#121D19"),
            Surface = Hex("#192822"),
            SurfaceHover = Hex("#22362E"),
            SurfaceAlt = Hex("#0E1714"),
            Line = Hex("#253B32"),
            Text = Hex("#E8F5F0"),
            Muted = Hex("#8BA89D"),
            Accent = Hex("#059669"),
            AccentBorder = Hex("#34D399"),
            AccentSoftText = Hex("#6EE7B7"),
            AccentSelectedRow = Hex("#144233"),
            ActiveTileText = Colors.White,
            SelectedTabText = Colors.White,
            ToggleTrack = Hex("#253931"),
            ToggleKnobOff = Hex("#A3BCB2"),
            PowerOffRing = Hex("#2F483E"),
            PowerOffIcon = Hex("#6C8A7E"),
            PowerOnTop = Hex("#144632"),
            PowerOnBottom = Hex("#0B2A1E"),
            Ok = Hex("#10B981"),
            Bad = Hex("#EF4444"),
            DangerText = Hex("#FCA5A5"),
            WarnBg = Hex("#3A2A08"),
            WarnBorder = Hex("#7A5A12"),
            WarnText = Hex("#FCD34D"),
            OverlayBg = Hex("#F2121D19")
        },

        AppTheme.CrimsonBurgundy => new ThemePalette
        {
            Theme = AppTheme.CrimsonBurgundy,
            IsDark = true,
            Bg = Hex("#120B0E"),
            Card = Hex("#1C1216"),
            Surface = Hex("#26191F"),
            SurfaceHover = Hex("#33222A"),
            SurfaceAlt = Hex("#150E11"),
            Line = Hex("#3A252E"),
            Text = Hex("#F7ECF0"),
            Muted = Hex("#AB8F9B"),
            Accent = Hex("#E11D48"),
            AccentBorder = Hex("#FB7185"),
            AccentSoftText = Hex("#FDA4AF"),
            AccentSelectedRow = Hex("#4F1627"),
            ActiveTileText = Colors.White,
            SelectedTabText = Colors.White,
            ToggleTrack = Hex("#3A2730"),
            ToggleKnobOff = Hex("#C2A7B2"),
            PowerOffRing = Hex("#48303B"),
            PowerOffIcon = Hex("#8D6D7B"),
            PowerOnTop = Hex("#1B3D28"),
            PowerOnBottom = Hex("#0F2418"),
            Ok = Hex("#22C55E"),
            Bad = Hex("#F87171"),
            DangerText = Hex("#FDA4AF"),
            WarnBg = Hex("#3A2A08"),
            WarnBorder = Hex("#7A5A12"),
            WarnText = Hex("#FCD34D"),
            OverlayBg = Hex("#F21C1216")
        },

        _ => new ThemePalette
        {
            Theme = AppTheme.HiFiMidnight,
            IsDark = true,
            Bg = Hex("#0E1014"),
            Card = Hex("#171A21"),
            Surface = Hex("#1E222B"),
            SurfaceHover = Hex("#252A36"),
            SurfaceAlt = Hex("#12151B"),
            Line = Hex("#262B36"),
            Text = Hex("#E8EAF0"),
            Muted = Hex("#8B93A5"),
            Accent = Hex("#3B82F6"),
            AccentBorder = Hex("#60A5FA"),
            AccentSoftText = Hex("#93C5FD"),
            AccentSelectedRow = Hex("#253654"),
            ActiveTileText = Colors.White,
            SelectedTabText = Colors.White,
            ToggleTrack = Hex("#2A2F3B"),
            ToggleKnobOff = Hex("#AAAAAA"),
            PowerOffRing = Hex("#3A4050"),
            PowerOffIcon = Hex("#6B7385"),
            PowerOnTop = Hex("#1B3D28"),
            PowerOnBottom = Hex("#0F2418"),
            Ok = Hex("#22C55E"),
            Bad = Hex("#EF4444"),
            DangerText = Hex("#FCA5A5"),
            WarnBg = Hex("#3A2A08"),
            WarnBorder = Hex("#7A5A12"),
            WarnText = Hex("#FCD34D"),
            OverlayBg = Hex("#F2171A21")
        }
    };

    private static Color Hex(string value) => (Color)ColorConverter.ConvertFromString(value);
}
