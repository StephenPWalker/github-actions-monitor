using Avalonia;
using RunnerWatch.Core;
using RunnerWatch.Core.ViewModels;
using System.Diagnostics;

namespace RunnerWatch.App;

internal static class Program
{
    [STAThread]
    public static async Task<int> Main(string[] args)
    {
        if (args is ["--version"]) { Console.WriteLine(VersionInfo.Banner()); return 0; }

        // Headless timing check: `RunnerWatch.App --probe <username> [runs]` collects the account and prints timings.
        if (args is ["--probe", var user, ..])
            return await Probe(user, args.Length > 2 && int.TryParse(args[2], out var n) ? n : 3);

        BuildAvaloniaApp().StartWithClassicDesktopLifetime(args);
        return 0;
    }

    public static AppBuilder BuildAvaloniaApp() =>
        AppBuilder.Configure<App>().UsePlatformDetect().LogToTrace();

    static async Task<int> Probe(string user, int runs)
    {
        using var source = new GitHubSnapshotSource(ConnectionRequest.Parse(user, null, null));
        try
        {
            for (var i = 1; i <= runs; i++)
            {
                var sw = Stopwatch.StartNew();
                var s = await source.CollectAsync(CancellationToken.None);
                Console.WriteLine($"run {i}: {sw.Elapsed.TotalSeconds:0.00}s  repos={s.Repositories} orgs={s.Organizations} runners={s.Runners.Count} jobs={s.Jobs.Count} warnings={s.Warnings.Count}");
                foreach (var w in s.Warnings) Console.WriteLine($"  warning: {w}");
                Console.WriteLine($"  runners: available={s.Summary.Available} busy={s.Summary.Busy} offline={s.Summary.Offline} (org-scoped: {s.Runners.Count(r => r.Scope == RunnerScope.Organization)})");
            }
            return 0;
        }
        catch (GitHubException e) { Console.Error.WriteLine(e.Message); return 1; }
    }
}
