using System.Text.Json;
using System.Text.Json.Nodes;

namespace RunnerWatch.Core;

/// <summary>Which jobs the queue shows.</summary>
public enum JobStatusFilter { All, Running, Queued, Unmatched }

/// <summary>How the queue is grouped.</summary>
public enum JobGrouping { None, Repository, Runner }

/// <summary>A remembered window size.</summary>
public sealed record WindowSize(double Width, double Height);

/// <summary>
/// Everything the app remembers between launches. There is deliberately no field for a token,
/// password, or any credential: secrets are never written to disk.
/// </summary>
public sealed record AppSettings(
    string Username = "", string Repos = "", double? WindowWidth = null, double? WindowHeight = null,
    JobStatusFilter StatusFilter = JobStatusFilter.All, JobGrouping GroupBy = JobGrouping.None,
    AppTheme Theme = AppTheme.System, double TextScale = 1.0, Density Density = Density.Comfortable, bool BoldText = false);

/// <summary>Where remembered settings live. Implementations must never throw into monitoring and never hold the token.</summary>
public interface ISettingsStore
{
    /// <summary>Never throws: unreadable or corrupt settings simply read as defaults.</summary>
    AppSettings Load();
    /// <summary>Best effort: a failure to save must never affect monitoring.</summary>
    void Save(AppSettings settings);
    void Delete();
}

/// <summary>Remembers nothing (tests, or when no store is wanted).</summary>
public sealed class NullSettingsStore : ISettingsStore
{
    /// <inheritdoc />
    public AppSettings Load() => new();
    /// <inheritdoc />
    public void Save(AppSettings settings) { }
    /// <inheritdoc />
    public void Delete() { }
}

/// <summary>Where settings live, and the limits that keep a hand-edited file from doing harm.</summary>
public static class SettingsPaths
{
    /// <summary>The per-user settings file (never inside the repository).</summary>
    public static string Default() =>
        Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.ApplicationData), "RunnerWatch", "settings.json");

    /// <summary>The smallest and largest text size multiplier.</summary>
    public const double MinTextScale = 0.75, MaxTextScale = 2.0;
    /// <summary>The smallest and largest window size accepted from a settings file.</summary>
    public const double MinWindow = 480, MaxWindow = 10_000;
    /// <summary>False for sizes that are tiny, huge or not numbers (a minimized window reports nonsense).</summary>
    public static bool IsSaneSize(double width, double height) =>
        double.IsFinite(width) && double.IsFinite(height)
        && width is >= MinWindow and <= MaxWindow && height is >= MinWindow and <= MaxWindow;
}

/// <summary>A small private JSON file in the user's application-data folder, written atomically.</summary>
public sealed class FileSettingsStore(string path) : ISettingsStore
{
    const int MaxFileBytes = 64 * 1024;

    /// <summary>Reads the file; anything missing, oversized or corrupt gives defaults, field by field. Never throws.</summary>
    public AppSettings Load()
    {
        try
        {
            if (!File.Exists(path) || new FileInfo(path).Length > MaxFileBytes) return new AppSettings();
            return JsonNode.Parse(File.ReadAllText(path)) is JsonObject o ? FromJson(o) : new AppSettings();
        }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException or JsonException or InvalidOperationException)
        {
            return new AppSettings();
        }
    }

    /// <summary>Each field is validated on its own, so one bad value never costs the others.</summary>
    static AppSettings FromJson(JsonObject o)
    {
        var read = new SettingsReader(o);
        var width = read.Number("WindowWidth");
        var height = read.Number("WindowHeight");
        // A window size is a pair or nothing: half a rectangle is meaningless.
        var sane = width is { } w && height is { } h && SettingsPaths.IsSaneSize(w, h);
        return new AppSettings(
            read.Text("Username"), read.Text("Repos"), sane ? width : null, sane ? height : null,
            read.Choice<JobStatusFilter>("StatusFilter"), read.Choice<JobGrouping>("GroupBy"),
            read.Choice<AppTheme>("Theme"), read.TextScale(), read.Choice<Density>("Density"), read.Flag("BoldText"));
    }

    /// <summary>Writes atomically (temp file, then move) with owner-only permissions. Failure is silent: saving is a convenience.</summary>
    public void Save(AppSettings settings)
    {
        string? temp = null;
        try
        {
            var directory = Path.GetDirectoryName(Path.GetFullPath(path))!;
            Directory.CreateDirectory(directory);
            temp = Path.Combine(directory, $".settings-{Guid.NewGuid():N}.tmp");
            WritePrivately(temp, ToJson(settings));
            File.Move(temp, path, overwrite: true); // atomic replace: a crash never leaves half a file
            temp = null;
        }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException or NotSupportedException or ArgumentException)
        {
            // Saving preferences is a convenience. It must never get in the way of monitoring.
        }
        finally
        {
            if (temp is not null) try { File.Delete(temp); } catch { /* best effort */ }
        }
    }

    /// <summary>The file's contents. There is deliberately no token field: it cannot be saved by accident.</summary>
    static string ToJson(AppSettings s) => new JsonObject
    {
        ["Username"] = s.Username,
        ["Repos"] = s.Repos,
        ["WindowWidth"] = s.WindowWidth,
        ["WindowHeight"] = s.WindowHeight,
        ["StatusFilter"] = s.StatusFilter.ToString(),
        ["GroupBy"] = s.GroupBy.ToString(),
        ["Theme"] = s.Theme.ToString(),
        ["TextScale"] = s.TextScale,
        ["Density"] = s.Density.ToString(),
        ["BoldText"] = s.BoldText,
    }.ToJsonString(new JsonSerializerOptions { WriteIndented = true });

    /// <summary>Creates a new file readable only by its owner (on Unix) and writes the text.</summary>
    static void WritePrivately(string file, string text)
    {
        var options = new FileStreamOptions { Mode = FileMode.CreateNew, Access = FileAccess.Write };
        if (!OperatingSystem.IsWindows()) options.UnixCreateMode = UnixFileMode.UserRead | UnixFileMode.UserWrite;
        using var stream = new FileStream(file, options);
        using var writer = new StreamWriter(stream);
        writer.Write(text);
    }

    /// <summary>Removes the file; a missing file is fine.</summary>
    public void Delete()
    {
        try { File.Delete(path); }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException) { }
    }

    /// <summary>Strict readers: a value of the wrong type or outside its limits reads as the default.</summary>
    sealed class SettingsReader(JsonObject o)
    {
        const int MaxText = 4096;

        public string Text(string key) => o[key] is JsonValue v && v.TryGetValue(out string? s) && s.Length <= MaxText ? s : "";

        public double? Number(string key) => o[key] is JsonValue v && v.TryGetValue(out double d) ? d : null;

        /// <summary>Only a real JSON true is true ("yes", 1 and "true" in quotes are not).</summary>
        public bool Flag(string key) => o[key] is JsonValue v && v.TryGetValue(out bool b) && b;

        /// <summary>A named enum member; numbers, unknown names and wrong types read as the first member.</summary>
        public T Choice<T>(string key) where T : struct, Enum =>
            o[key] is JsonValue v && v.TryGetValue(out string? s) && s.Length > 0 && !char.IsDigit(s[0])
                && Enum.TryParse<T>(s, out var e) && Enum.IsDefined(e) ? e : default;

        public double TextScale() =>
            Number("TextScale") is { } t && double.IsFinite(t) && t is >= SettingsPaths.MinTextScale and <= SettingsPaths.MaxTextScale ? t : 1.0;
    }
}
