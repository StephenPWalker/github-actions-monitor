using Avalonia.Styling;
using RunnerWatch.Core;

namespace RunnerWatch.App;

/// <summary>Maps the user's theme choice onto Avalonia theme variants.</summary>
public static class Themes
{
    /// <summary>High contrast builds on Fluent's dark controls, then overrides every colour from its own palette.</summary>
    public static readonly ThemeVariant HighContrast = new("HighContrast", ThemeVariant.Dark);

    /// <summary>The variant to request for a choice; "System" follows the operating system.</summary>
    public static ThemeVariant For(AppTheme theme) => theme switch
    {
        AppTheme.Light => ThemeVariant.Light,
        AppTheme.Dark => ThemeVariant.Dark,
        AppTheme.HighContrast => HighContrast,
        _ => ThemeVariant.Default, // follow the operating system
    };

    /// <summary>The variant a palette's colours are registered under.</summary>
    public static ThemeVariant VariantOf(ThemePalette palette) => palette.Name switch
    {
        "Light" => ThemeVariant.Light,
        "Dark" => ThemeVariant.Dark,
        _ => HighContrast,
    };
}
