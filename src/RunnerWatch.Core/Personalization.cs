using System.Globalization;
using System.Text.RegularExpressions;

namespace RunnerWatch.Core;

/// <summary>The colour theme: follow the system, or force light, dark or high contrast.</summary>
public enum AppTheme { System, Light, Dark, HighContrast }

/// <summary>How much space cards take.</summary>
public enum Density { Comfortable, Compact }

/// <summary>Readable names for the display choices.</summary>
public static class PersonalizationLabels
{
    /// <summary>The theme's name as shown in the picker.</summary>
    public static string Label(this AppTheme theme) => theme switch
    {
        AppTheme.System => "Use system setting",
        AppTheme.Light => "Light",
        AppTheme.Dark => "Dark",
        _ => "High contrast",
    };

    /// <summary>The density's name as shown in the picker.</summary>
    public static string Label(this Density density) => density == Density.Compact ? "Compact" : "Comfortable";
}

/// <summary>WCAG 2.x contrast maths, used to keep every theme readable.</summary>
public static partial class Contrast
{
    [GeneratedRegex("^#[0-9A-Fa-f]{6}$")]
    private static partial Regex Hex();

    /// <summary>The WCAG contrast ratio (1 to 21) between two #RRGGBB colours; order does not matter.</summary>
    public static double Ratio(string a, string b)
    {
        var (hi, lo) = (Luminance(a), Luminance(b));
        if (hi < lo) (hi, lo) = (lo, hi);
        return (hi + 0.05) / (lo + 0.05);
    }

    static double Luminance(string hex)
    {
        if (!Hex().IsMatch(hex)) throw new FormatException($"'{hex}' is not a #RRGGBB colour.");
        double Channel(int i)
        {
            var c = int.Parse(hex.AsSpan(1 + i * 2, 2), NumberStyles.HexNumber, CultureInfo.InvariantCulture) / 255.0;
            return c <= 0.03928 ? c / 12.92 : Math.Pow((c + 0.055) / 1.055, 2.4);
        }
        return 0.2126 * Channel(0) + 0.7152 * Channel(1) + 0.0722 * Channel(2);
    }
}

/// <summary>One set of named colours. <see cref="TextTarget"/> is the minimum contrast for text in this theme.</summary>
public sealed record ThemePalette(string Name, IReadOnlyDictionary<string, string> Colors, double TextTarget);

/// <summary>
/// The single source of truth for colour. The UI builds its theme resources from these tables,
/// and the tests check every text/background pair the UI uses against <see cref="ThemePalette.TextTarget"/>.
/// </summary>
public static class Palettes
{
    /// <summary>Every colour name a palette must define (the XAML refers to these as resources).</summary>
    public static readonly string[] Keys =
    [
        "PageBackground", "PanelBackground", "PanelBorder", "TextPrimary", "TextMuted", "Accent", "OnAccent", "Link",
        "Danger", "DangerSurface", "OnDangerSurface", "WarnSurface", "OnWarnSurface", "TagSurface",
        "BadgeAvailable", "BadgeBusy", "BadgeOffline", "DotGreen", "DotAmber", "DotMuted", "Focus",
    ];

    /// <summary>Foreground / background pairs that really appear together on screen.</summary>
    public static readonly (string Foreground, string Background)[] TextPairs =
    [
        ("TextPrimary", "PageBackground"), ("TextPrimary", "PanelBackground"), ("TextMuted", "PageBackground"), ("TextMuted", "PanelBackground"),
        ("Accent", "PanelBackground"), ("Accent", "PageBackground"), ("Link", "PanelBackground"), ("Link", "PageBackground"), ("Link", "WarnSurface"), ("Link", "DangerSurface"),
        ("Danger", "PanelBackground"), ("OnAccent", "Accent"), ("OnDangerSurface", "DangerSurface"), ("OnWarnSurface", "WarnSurface"),
        ("TextPrimary", "TagSurface"), ("TextPrimary", "BadgeAvailable"), ("TextPrimary", "BadgeBusy"), ("TextPrimary", "BadgeOffline"),
    ];

    static ThemePalette Make(string name, double target, params string[] values) =>
        new(name, Keys.Zip(values).ToDictionary(p => p.First, p => p.Second), target);

    //                                       Page       Panel      Border     Text       Muted      Accent     OnAccent   Link       Danger     DangerBg   OnDanger   WarnBg     OnWarn     Tag        Avail      Busy       Offline    DotG       DotA       DotM       Focus
    /// <summary>The light theme (contrast target 4.5:1).</summary>
    public static readonly ThemePalette Light = Make("Light", 4.5,
        "#F5F7F2", "#FFFFFF", "#C9D1C6", "#202B2B", "#566059", "#2E6B4A", "#FFFFFF", "#2F6291",
        "#B3261E", "#FBE9E7", "#8A2E22", "#FBF3E0", "#6E4F14", "#E8F0E5", "#DCEBDD", "#DDE9F4", "#E4E7E3", "#2E7D4F", "#8F6516", "#6F7974", "#1F5FBF");

    /// <summary>The dark theme (contrast target 4.5:1).</summary>
    public static readonly ThemePalette Dark = Make("Dark", 4.5,
        "#121715", "#1C2321", "#3A4541", "#E8EEEA", "#A9B4AE", "#6CCB9A", "#0B1F15", "#8DB8E8",
        "#FF8A80", "#3B1F1C", "#FFC9C3", "#3A2F14", "#F2D48A", "#26332E", "#24402F", "#22364D", "#2E3532", "#5FCB8F", "#E0B24A", "#8E9893", "#7FB2FF");

    /// <summary>The high-contrast theme (enhanced 7:1 target).</summary>
    public static readonly ThemePalette HighContrast = Make("HighContrast", 7.0,
        "#000000", "#000000", "#FFFFFF", "#FFFFFF", "#E0E0E0", "#7CFFB2", "#000000", "#FFFF66",
        "#FF8F8F", "#330000", "#FFFFFF", "#332600", "#FFE680", "#1A1A1A", "#003D1A", "#002A5C", "#333333", "#00FF7F", "#FFD700", "#BFBFBF", "#00FFFF");

    /// <summary>All palettes, for registration and for the contrast tests.</summary>
    public static readonly IReadOnlyList<ThemePalette> All = [Light, Dark, HighContrast];
}
