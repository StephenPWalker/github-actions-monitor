using Avalonia.Data.Converters;
using RunnerWatch.Core;

namespace RunnerWatch.App;

/// <summary>Value converters for XAML: readable names for the display-option choices.</summary>
public static class Converters
{
    /// <summary>Shows a theme as its human-readable name.</summary>
    public static readonly FuncValueConverter<AppTheme, string> ThemeLabel = new(t => t.Label());
    /// <summary>Shows a density as its human-readable name.</summary>
    public static readonly FuncValueConverter<Density, string> DensityLabel = new(d => d.Label());
}
