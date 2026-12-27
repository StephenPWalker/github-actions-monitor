using Avalonia.Controls;
using Avalonia.Headless.XUnit;
using Avalonia.Input;
using RunnerWatch.App;
using RunnerWatch.Core;
using RunnerWatch.Core.ViewModels;
using static RunnerWatch.Tests.Fixtures;

namespace RunnerWatch.Tests;

sealed class RecordingClipboard : IClipboardService
{
    public List<string> Copied { get; } = [];
    public void SetText(string text) => Copied.Add(text);
}

// ---------- 1. deep links ----------
public class DeepLinkTests
{
    [Fact]
    public void Run_and_job_links_are_built_from_validated_parts()
    {
        Assert.Equal("https://github.com/octocat/alpha/actions/runs/123", ActionsLinks.ForRun("octocat/alpha", 123));
        Assert.Equal("https://github.com/octocat/alpha/actions/runs/123/job/456", ActionsLinks.ForJob("octocat/alpha", 123, 456));
    }

    [Theory]
    [InlineData("a/b/c", 1L)] [InlineData("a b/c", 1L)] [InlineData("", 1L)] [InlineData("octocat/alpha", 0L)] [InlineData("octocat/alpha", -5L)]
    public void Invalid_parts_produce_no_link(string repo, long id)
    {
        Assert.Null(ActionsLinks.ForRun(repo, id));
        Assert.Null(ActionsLinks.ForJob(repo, id, 1));
        // A bad job id alone also yields no link (a valid repository and run are not enough).
        if (id <= 0) Assert.Null(ActionsLinks.ForJob("octocat/alpha", 1, id));
        else Assert.NotNull(ActionsLinks.ForJob("octocat/alpha", 1, id));
    }

    [Fact]
    public void Runner_settings_links_follow_scope()
    {
        var repo = new Runner("k", 7, "r", null, RunnerState.Available, [], RunnerScope.Repository, null, "octocat/alpha");
        var org = new Runner("k", 50, "o", null, RunnerState.Available, [], RunnerScope.Organization, "octo-team", null);
        Assert.Equal("https://github.com/octocat/alpha/settings/actions/runners/7", ActionsLinks.ForRunner(repo));
        Assert.Equal("https://github.com/organizations/octo-team/settings/actions/runners/50", ActionsLinks.ForRunner(org));
        Assert.Null(ActionsLinks.ForRunner(repo with { Id = 0 }));
        Assert.Null(ActionsLinks.ForRunner(org with { Organization = "bad org" }));
    }

    [Theory]
    [InlineData("https://github.com/octocat/alpha/actions", true)]
    [InlineData("https://github.com/octocat/alpha/actions/runs/123", true)]
    [InlineData("https://github.com/octocat/alpha/actions/runs/123/job/456", true)]
    [InlineData("https://github.com/octocat/alpha/settings/actions/runners/7", true)]
    [InlineData("https://github.com/organizations/octo-team/settings/actions/runners/50", true)]
    [InlineData("http://github.com/octocat/alpha/actions", false)]
    [InlineData("https://github.com.evil.example/octocat/alpha/actions", false)]
    [InlineData("https://github.com/octocat/alpha/actions/runs/abc", false)]
    [InlineData("https://github.com/octocat/alpha/actions/runs/1/job/2/../../x", false)]
    [InlineData("https://github.com/octocat/alpha/actions?x=1", false)]
    [InlineData("https://github.com/octocat/alpha/actions\n", false)]
    [InlineData("https://github.com/octocat/alpha/actions/runs/1\nhttps://evil.example", false)]
    [InlineData("file:///etc/passwd", false)]
    [InlineData("javascript:alert(1)", false)]
    [InlineData(null, false)]
    public void Only_known_github_pages_may_launch(string? url, bool expected) =>
        Assert.Equal(expected, ActionsLinks.IsLaunchable(url));

    [Fact]
    public async Task Collector_records_the_run_id_and_job_timestamps()
    {
        var api = Personal()
            .Set(AlphaQueued, "[{'id':10,'name':'CI','created_at':'2026-11-13T10:00:00Z'}]")
            .Set(AlphaJobs10, "[{'id':11,'status':'queued','labels':['self-hosted'],'created_at':'2026-11-13T10:01:00Z'},{'id':12,'status':'in_progress','labels':['self-hosted'],'runner_id':2,'started_at':'2026-11-13T10:02:00Z'}]");
        var s = await Collect(api);
        var queued = s.Jobs.Single(j => j.Id == 11);
        Assert.Equal(10, queued.RunId);
        Assert.Equal("2026-11-13T10:01:00Z", queued.JobCreatedAt);
        Assert.Equal("2026-11-13T10:02:00Z", s.Jobs.Single(j => j.Id == 12).StartedAt);
    }
}

sealed class Nav
{
    public ManualTime Time = new();
    public FakeDelayer Delayer = new();
    public RecordingLauncher Launcher = new();
    public RecordingClipboard Clipboard = new();
    public ScriptedSource Source;
    public MonitorViewModel Vm;

    public Nav(Snapshot data, ISettingsStore? settings = null)
    {
        Source = new ScriptedSource(_ => Task.FromResult(data));
        Vm = new MonitorViewModel(_ => Source, Time, Delayer, Launcher, Clipboard, settings);
    }
    public Task Connect() { Vm.Username = "octocat"; return Vm.ConnectAsync(); }

    public static Runner Repo(long id = 1) => new($"repository:octocat/alpha:{id}", id, "local-runner", null, RunnerState.Busy, ["self-hosted"], RunnerScope.Repository, null, "octocat/alpha");
    public static Job J(long id, string status, long? run = 10, string? created = null, string? started = null, string? assigned = null, string[]? match = null) =>
        new(id, $"job{id}", "octocat/alpha", "CI", "main", 5, null, status, null, null, ["self-hosted"], match ?? [], assigned, "https://github.com/octocat/alpha/actions",
            JobCreatedAt: created, StartedAt: started, RunId: run);
    public static Snapshot Snap(Runner[] runners, Job[] jobs) =>
        new("octocat", 1, 0, new Summary(0, 1, 0, 1, 1), runners, jobs, []);
}

// ---------- 1 + 3. cards link to the exact job, with per-card actions ----------
public class JobNavigationTests
{
    [Fact]
    public async Task Job_cards_open_the_exact_job_and_fall_back_to_the_repository_actions_page()
    {
        var n = new Nav(Nav.Snap([Nav.Repo()], [Nav.J(11, "queued", run: 10), Nav.J(12, "queued", run: null)]));
        await n.Connect();
        Assert.Equal("https://github.com/octocat/alpha/actions/runs/10/job/11", n.Vm.Jobs[0].Url);
        Assert.Equal("https://github.com/octocat/alpha/actions/runs/10", n.Vm.Jobs[0].RunUrl);
        Assert.Equal("https://github.com/octocat/alpha/actions", n.Vm.Jobs[1].Url);
        Assert.Null(n.Vm.Jobs[1].RunUrl);
    }

    [Fact]
    public async Task Each_job_card_offers_open_job_open_run_open_repo_and_copy_actions()
    {
        var n = new Nav(Nav.Snap([Nav.Repo()], [Nav.J(11, "queued"), Nav.J(12, "queued", run: null)]));
        await n.Connect();
        Assert.Equal(["Open job", "Open run", "Open repository Actions"], n.Vm.Jobs[0].Actions.Select(a => a.Label));
        Assert.Equal(["https://github.com/octocat/alpha/actions/runs/10/job/11", "https://github.com/octocat/alpha/actions/runs/10", "https://github.com/octocat/alpha/actions"],
            n.Vm.Jobs[0].Actions.Select(a => a.Url));
        Assert.Equal(["Open repository Actions"], n.Vm.Jobs[1].Actions.Select(a => a.Label)); // no run id: no job or run entry
    }

    [Fact]
    public async Task Copy_link_copies_only_launchable_github_urls()
    {
        var n = new Nav(Nav.Snap([Nav.Repo()], [Nav.J(11, "queued")]));
        await n.Connect();
        n.Vm.CopyCommand.Execute(n.Vm.Jobs[0].Url);
        n.Vm.CopyCommand.Execute("https://evil.example/x");
        n.Vm.CopyCommand.Execute(null);
        Assert.Equal(["https://github.com/octocat/alpha/actions/runs/10/job/11"], n.Clipboard.Copied);
    }

    [Fact]
    public async Task Runner_cards_link_active_jobs_to_the_exact_job_and_the_runner_to_its_settings()
    {
        var runner = Nav.Repo(7);
        var n = new Nav(Nav.Snap([runner], [Nav.J(11, "in_progress", assigned: runner.Key), Nav.J(12, "queued", match: [runner.Key])]));
        await n.Connect();
        var card = n.Vm.Runners[0];
        Assert.Equal("https://github.com/octocat/alpha/settings/actions/runners/7", card.Url);
        Assert.Equal("https://github.com/octocat/alpha/actions/runs/10/job/11", card.ActiveJobs[0].Url);
        Assert.Equal("https://github.com/octocat/alpha/actions/runs/10/job/12", card.WaitingJobs[0].Url);
    }

    [Fact]
    public async Task Opening_runner_and_job_links_launches_the_browser()
    {
        var n = new Nav(Nav.Snap([Nav.Repo(7)], [Nav.J(11, "queued")]));
        await n.Connect();
        n.Vm.OpenCommand.Execute(n.Vm.Runners[0].Url);
        n.Vm.OpenCommand.Execute(n.Vm.Jobs[0].Url);
        Assert.Equal(2, n.Launcher.Opened.Count);
    }
}

// ---------- 4. job age ----------
public class JobAgeTests
{
    [Theory]
    [InlineData(5, "<1 min")] [InlineData(59, "<1 min")] [InlineData(60, "1 min")] [InlineData(12 * 60, "12 min")]
    [InlineData(59 * 60 + 59, "59 min")] [InlineData(3600, "1h 0m")] [InlineData(3600 + 5 * 60, "1h 5m")]
    [InlineData(23 * 3600 + 59 * 60, "23h 59m")] [InlineData(24 * 3600, "1d 0h")] [InlineData(50 * 3600, "2d 2h")]
    public void Durations_are_formatted_compactly(int seconds, string expected) =>
        Assert.Equal(expected, JobAge.Format(TimeSpan.FromSeconds(seconds)));

    [Fact]
    public void Negative_durations_from_clock_skew_read_as_just_started() =>
        Assert.Equal("<1 min", JobAge.Format(TimeSpan.FromMinutes(-3)));

    [Fact]
    public async Task Queued_jobs_show_how_long_they_have_waited_and_running_jobs_how_long_they_have_run()
    {
        var n = new Nav(Nav.Snap([Nav.Repo()], [
            Nav.J(11, "queued", created: "2026-01-01T11:48:00Z"),
            Nav.J(12, "in_progress", started: "2026-01-01T11:57:00Z")]));
        await n.Connect();
        Assert.Equal("queued 12 min ago", n.Vm.Jobs[0].AgeText);
        Assert.Equal("running for 3 min", n.Vm.Jobs[1].AgeText);
    }

    [Fact]
    public async Task Age_falls_back_to_the_run_time_and_is_blank_when_unknown()
    {
        var fromRun = Nav.J(11, "queued") with { CreatedAt = "2026-01-01T11:30:00Z" };
        var unknown = Nav.J(12, "queued");
        var bogus = Nav.J(13, "queued", created: "not a date");
        var n = new Nav(Nav.Snap([Nav.Repo()], [fromRun, unknown, bogus]));
        await n.Connect();
        Assert.Equal("queued 30 min ago", n.Vm.Jobs[0].AgeText);
        Assert.Equal("", n.Vm.Jobs[1].AgeText);
        Assert.Equal("", n.Vm.Jobs[2].AgeText);
        Assert.True(n.Vm.Jobs[0].IsStale);   // 30 min in the queue, past the 10 min default
        Assert.False(n.Vm.Jobs[1].IsStale);  // unknown age is never flagged
        Assert.False(n.Vm.Jobs[2].IsStale);
    }

    [Fact]
    public async Task Jobs_queued_longer_than_the_threshold_are_flagged_stale_but_running_jobs_never_are()
    {
        var n = new Nav(Nav.Snap([Nav.Repo()], [
            Nav.J(11, "queued", created: "2026-01-01T11:55:00Z"),   // 5 min
            Nav.J(12, "queued", created: "2026-01-01T11:40:00Z"),   // 20 min
            Nav.J(13, "in_progress", started: "2026-01-01T08:00:00Z")]));
        await n.Connect();
        Assert.False(n.Vm.Jobs[0].IsStale);
        Assert.True(n.Vm.Jobs[1].IsStale);
        Assert.False(n.Vm.Jobs[2].IsStale);
    }

    [Fact]
    public async Task The_stale_threshold_is_configurable()
    {
        var n = new Nav(Nav.Snap([Nav.Repo()], [Nav.J(11, "queued", created: "2026-01-01T11:55:00Z")]));
        n.Vm.StaleQueueThreshold = TimeSpan.FromMinutes(3);
        await n.Connect();
        Assert.True(n.Vm.Jobs[0].IsStale);
    }

    [Fact]
    public async Task Ages_keep_ticking_when_the_data_is_unchanged_without_rebuilding_the_cards()
    {
        var n = new Nav(Nav.Snap([Nav.Repo()], [Nav.J(11, "queued", created: "2026-01-01T11:55:00Z")]));
        await n.Connect();
        var card = n.Vm.Jobs[0];
        var changes = new List<string?>();
        card.PropertyChanged += (_, e) => changes.Add(e.PropertyName);
        Assert.Equal("queued 5 min ago", card.AgeText);
        n.Time.Advance(TimeSpan.FromMinutes(7));
        await n.Delayer.FireAsync();
        Assert.Same(card, n.Vm.Jobs[0]);
        Assert.Equal("queued 12 min ago", card.AgeText);
        Assert.True(card.IsStale);
        Assert.Contains("AgeText", changes);
        Assert.Contains("IsStale", changes);
    }

    [Fact]
    public async Task Unchanged_age_text_raises_no_change_notification()
    {
        var n = new Nav(Nav.Snap([Nav.Repo()], [Nav.J(11, "queued", created: "2026-01-01T11:55:00Z")]));
        await n.Connect();
        var changes = new List<string?>();
        n.Vm.Jobs[0].PropertyChanged += (_, e) => changes.Add(e.PropertyName);
        n.Time.Advance(TimeSpan.FromSeconds(5));
        await n.Delayer.FireAsync();
        Assert.Empty(changes);
    }
}

// ---------- 3. keyboard + context menus in the real window ----------
public class NavigationUiTests
{
    static Snapshot Data() => Nav.Snap([Nav.Repo(7)], [Nav.J(11, "queued", created: "2026-01-01T11:40:00Z")]);

    [AvaloniaFact]
    public void Ctrl_R_and_F5_refresh()
    {
        var vm = new MonitorViewModel(_ => new ScriptedSource(_ => Task.FromResult(Data())));
        var window = new MainWindow { DataContext = vm };
        window.Show();
        var gestures = window.KeyBindings.Select(k => k.Gesture).ToList();
        Assert.Contains(new KeyGesture(Key.R, KeyModifiers.Control), gestures);
        Assert.Contains(new KeyGesture(Key.F5), gestures);
    }

    [AvaloniaFact]
    public async Task Job_and_runner_cards_have_context_menus_with_open_and_copy_entries()
    {
        var vm = new MonitorViewModel(_ => new ScriptedSource(_ => Task.FromResult(Data())), new ManualTime(), new FakeDelayer());
        var window = new MainWindow { DataContext = vm };
        window.Show();
        vm.Username = "octocat";
        await vm.ConnectAsync();
        Avalonia.Threading.Dispatcher.UIThread.RunJobs();
        var job = window.GetVisualDescendantsOf<Button>().First(b => b.Name == "JobCard");
        var labels = job.ContextMenu!.Items.OfType<MenuItem>().Select(m => m.Header?.ToString()).ToList();
        Assert.Equal(["Open job", "Open run", "Open repository Actions", "Copy job link"], labels);
        var runner = window.GetVisualDescendantsOf<Border>().First(b => b.Name == "RunnerCard");
        Assert.NotNull(runner.ContextMenu);
        Assert.Contains("Open runner settings", runner.ContextMenu!.Items.OfType<MenuItem>().Select(m => m.Header?.ToString()));
    }

    [AvaloniaFact]
    public async Task Stale_jobs_show_their_age_text_in_the_window()
    {
        var vm = new MonitorViewModel(_ => new ScriptedSource(_ => Task.FromResult(Data())), new ManualTime(), new FakeDelayer());
        var window = new MainWindow { DataContext = vm };
        window.Show();
        vm.Username = "octocat";
        await vm.ConnectAsync();
        Avalonia.Threading.Dispatcher.UIThread.RunJobs();
        var texts = window.GetVisualDescendantsOf<TextBlock>().Select(t => t.Text).ToList();
        Assert.Contains("queued 20 min ago", texts);
    }
}

static class VisualExtensions
{
    public static IEnumerable<T> GetVisualDescendantsOf<T>(this Avalonia.Visual root) where T : class =>
        Avalonia.VisualTree.VisualExtensions.GetVisualDescendants(root).OfType<T>();
}
