using System.Buffers.Binary;
using System.Text.RegularExpressions;
using Avalonia.Headless.XUnit;
using RunnerWatch.App;
using RunnerWatch.Core;

namespace RunnerWatch.Tests;

static class Repo
{
    public static string Root { get; } = Find();
    static string Find()
    {
        var dir = new DirectoryInfo(AppContext.BaseDirectory);
        while (dir is not null && !File.Exists(Path.Combine(dir.FullName, "RunnerWatch.sln"))) dir = dir.Parent;
        return dir?.FullName ?? throw new InvalidOperationException("Could not find the repository root.");
    }
    public static string Read(string relative) => File.ReadAllText(Path.Combine(Root, relative));
}

public class IconTests
{
    [Fact]
    public void The_png_icon_is_a_real_square_png()
    {
        var bytes = File.ReadAllBytes(Path.Combine(Repo.Root, "src/RunnerWatch.App/Assets/icon.png"));
        Assert.Equal([0x89, (byte)'P', (byte)'N', (byte)'G', 0x0D, 0x0A, 0x1A, 0x0A], bytes[..8]);
        Assert.Equal(256, BinaryPrimitives.ReadInt32BigEndian(bytes.AsSpan(16)));
        Assert.Equal(256, BinaryPrimitives.ReadInt32BigEndian(bytes.AsSpan(20)));
        Assert.InRange(bytes.Length, 1_000, 200_000);
    }

    [Fact]
    public void The_ico_has_every_size_windows_asks_for_and_each_entry_is_inside_the_file()
    {
        var bytes = File.ReadAllBytes(Path.Combine(Repo.Root, "src/RunnerWatch.App/Assets/icon.ico"));
        Assert.Equal(0, BinaryPrimitives.ReadUInt16LittleEndian(bytes));
        Assert.Equal(1, BinaryPrimitives.ReadUInt16LittleEndian(bytes.AsSpan(2)));
        var count = BinaryPrimitives.ReadUInt16LittleEndian(bytes.AsSpan(4));
        var sizes = new List<int>();
        for (var i = 0; i < count; i++)
        {
            var e = 6 + i * 16;
            sizes.Add(bytes[e] == 0 ? 256 : bytes[e]);
            var length = BinaryPrimitives.ReadInt32LittleEndian(bytes.AsSpan(e + 8));
            var offset = BinaryPrimitives.ReadInt32LittleEndian(bytes.AsSpan(e + 12));
            Assert.True(offset > 0 && length > 0 && offset + length <= bytes.Length, $"entry {i} escapes the file");
            Assert.Equal(0x89, bytes[offset]);                       // each image is PNG data
        }
        foreach (var wanted in new[] { 16, 32, 48, 256 }) Assert.Contains(wanted, sizes);
    }

    [Fact]
    public void The_project_embeds_the_assets_and_stamps_the_exe_with_the_icon()
    {
        var csproj = Repo.Read("src/RunnerWatch.App/RunnerWatch.App.csproj");
        Assert.Contains("<ApplicationIcon>Assets\\icon.ico</ApplicationIcon>", csproj);
        Assert.Matches(@"<AvaloniaResource Include=""Assets\\\*\*""", csproj);
    }

    [AvaloniaFact]
    public void The_window_shows_the_icon()
    {
        var window = new MainWindow();
        window.Show();
        Assert.NotNull(window.Icon);
    }
}

public class VersionInfoTests
{
    [Theory]
    [InlineData("1.2.3", "1.2.3")] [InlineData("1.2.3+abcdef0", "1.2.3")] [InlineData("2.0.0-beta.1+sha", "2.0.0-beta.1")]
    [InlineData("", "0.0.0")] [InlineData(null, "0.0.0")] [InlineData("  ", "0.0.0")]
    public void The_version_text_drops_build_metadata_and_never_comes_back_empty(string? raw, string expected)
        => Assert.Equal(expected, VersionInfo.Clean(raw));

    [Fact]
    public void The_banner_names_the_app_and_version() => Assert.Matches(@"^RunnerWatch \d+\.\d+\.\d+", VersionInfo.Banner());
}
