using Avalonia;
using Avalonia.Controls;
using Avalonia.Headless;
using Avalonia.Headless.XUnit;
using Avalonia.Threading;
using Avalonia.VisualTree;
using RunnerWatch.App;
using RunnerWatch.Core;
using RunnerWatch.Core.ViewModels;

[assembly: AvaloniaTestApplication(typeof(RunnerWatch.Tests.TestAppBuilder))]

namespace RunnerWatch.Tests;

public static class TestAppBuilder
{
    public static AppBuilder BuildAvaloniaApp() => AppBuilder.Configure<RunnerWatch.App.App>().UseHeadless(new AvaloniaHeadlessPlatformOptions());
}

/// <summary>Renders the real window against the real ViewModel: proves the bindings resolve and show data.</summary>
public class UiTests
{
    static IEnumerable<string> Texts(Visual root) =>
        root.GetVisualDescendants().OfType<TextBlock>().Select(t => t.Text ?? string.Join("", t.Inlines?.OfType<Avalonia.Controls.Documents.Run>().Select(r => r.Text) ?? []));

    sealed class Source(Snapshot data) : ISnapshotSource
    {
        public Task<Snapshot> CollectAsync(CancellationToken ct) => Task.FromResult(data);
        public void Dispose() { }
    }

    static Snapshot Data() => new("octocat", 1, 0, new Summary(1, 0, 0, 1, 0),
        [new Runner("repository:octocat/alpha:1", 1, "local-runner", null, RunnerState.Available, ["self-hosted", "Linux"], RunnerScope.Repository, null, "octocat/alpha")],
        [new Job(2, "<b>build</b>", "octocat/alpha", "CI", "main", 5, null, "queued", null, null, ["self-hosted"], ["repository:octocat/alpha:1"], null, "https://github.com/octocat/alpha/actions")],
        []);

    [AvaloniaFact]
    public async Task Disconnected_window_shows_the_empty_dashboard_and_the_connect_form()
    {
        var vm = new MonitorViewModel(_ => new Source(Data()), delayer: new FakeDelayer());
        var window = new MainWindow { DataContext = vm };
        window.Show();
        Dispatcher.UIThread.RunJobs();
        var texts = Texts(window).ToList();
        Assert.Contains("A home for your runners", texts);
        Assert.Contains("Not connected", texts);
        Assert.Contains("Connect your account", texts);
        await Task.CompletedTask;
    }

    [AvaloniaFact]
    public async Task Connected_window_renders_runner_and_job_cards_as_plain_text()
    {
        var vm = new MonitorViewModel(_ => new Source(Data()), delayer: new FakeDelayer(), launcher: new RecordingLauncher());
        var window = new MainWindow { DataContext = vm };
        window.Show();
        vm.Username = "octocat";
        await vm.ConnectAsync();
        Dispatcher.UIThread.RunJobs();
        var texts = Texts(window).ToList();
        Assert.Contains("local-runner", texts);
        Assert.Contains("octocat/alpha", texts);
        Assert.Contains("<b>build</b>", texts); // untrusted names are text, never markup
        Assert.Contains("Label matches: local-runner (available)", texts);
        Assert.Contains("Live · updating every 5s", texts);
        Assert.DoesNotContain("A home for your runners", texts);
        Assert.False(window.FindControl<TextBox>("UsernameBox")!.IsEffectivelyEnabled);
    }

    [AvaloniaFact]
    public void The_token_box_masks_input()
    {
        var window = new MainWindow { DataContext = new MonitorViewModel(_ => new Source(Data())) };
        window.Show();
        Assert.Equal('●', window.FindControl<TextBox>("TokenBox")!.PasswordChar);
    }
}
