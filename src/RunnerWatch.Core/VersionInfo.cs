using System.Reflection;

namespace RunnerWatch.Core;

/// <summary>The app version, read from the assembly (stamped by the release workflow).</summary>
public static class VersionInfo
{
    /// <summary>Drops build metadata (the "+commit" suffix) and never returns an empty string.</summary>
    public static string Clean(string? raw)
    {
        if (string.IsNullOrWhiteSpace(raw)) return "0.0.0";
        var plus = raw.IndexOf('+');
        return (plus >= 0 ? raw[..plus] : raw).Trim();
    }

    public static string Current() =>
        Clean(typeof(VersionInfo).Assembly.GetCustomAttribute<AssemblyInformationalVersionAttribute>()?.InformationalVersion);

    public static string Banner() => $"RunnerWatch {Current()}";
}
