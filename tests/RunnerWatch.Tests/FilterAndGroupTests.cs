using Avalonia.Controls;
using Avalonia.Headless.XUnit;
using RunnerWatch.App;
using RunnerWatch.Core;
using RunnerWatch.Core.ViewModels;

namespace RunnerWatch.Tests;

public class FilterAndGroupTests
{
    static Runner R(long id, string name, string repo) =>
        new($"repository:{repo}:{id}", id, name, null, RunnerState.Busy, ["self-hosted"], RunnerScope.Repository, null, repo);

    static Job Mk(long id, string name, string repo, string status, string? workflow = "CI", string? branch = "main",
        string? assigned = null, string[]? match = null, string? runnerName = null) =>
        new(id, name, repo, workflow, branch, 5, null, status, null, runnerName, ["self-hosted"], match ?? [], assigned, $"https://github.com/{repo}/actions", RunId: 10);

    static readonly Runner Alpha = R(1, "alpha-runner", "octocat/alpha");
    static readonly Runner Beta = R(2, "beta-runner", "octocat/beta");

    /// <summary>1 running, 2 matched-queued, 1 unmatched-queued across two repositories.</summary>
    static Snapshot Data() => new("octocat", 2, 0, new Summary(0, 2, 0, 3, 1), [Alpha, Beta], [
        Mk(1, "build", "octocat/alpha", "in_progress", assigned: Alpha.Key, runnerName: "alpha-runner"),
        Mk(2, "test", "octocat/alpha", "queued", match: [Alpha.Key]),
        Mk(3, "deploy", "octocat/beta", "queued", workflow: "Release", branch: "release/1", match: [Beta.Key]),
        Mk(4, "gpu-train", "octocat/beta", "queued")], []);

    static async Task<Nav> Connected(Snapshot? data = null, ISettingsStore? store = null)
    {
        var n = new Nav(data ?? Data(), store);
        await n.Connect();
        return n;
    }

    static string[] Names(Nav n) => n.Vm.Jobs.Select(j => j.Name).ToArray();

    // ---------- search ----------
    [Fact]
    public async Task Without_a_filter_every_job_is_shown_in_snapshot_order()
    {
        var n = await Connected();
        Assert.Equal(["build", "test", "deploy", "gpu-train"], Names(n));
        Assert.False(n.Vm.HasFilter);
        Assert.Equal("", n.Vm.FilterSummary);
    }

    [Theory]
    [InlineData("build", new[] { "build" })]
    [InlineData("BUILD", new[] { "build" })]
    [InlineData("  build  ", new[] { "build" })]
    [InlineData("octocat/beta", new[] { "deploy", "gpu-train" })]   // repository
    [InlineData("release", new[] { "deploy" })]                      // workflow and branch
    [InlineData("alpha-runner", new[] { "build" })]                  // assigned runner
    [InlineData("octocat build", new[] { "build" })]                 // every word must match
    [InlineData("zzz", new string[0])]
    public async Task Search_matches_name_repository_workflow_branch_and_runner(string text, string[] expected)
    {
        var n = await Connected();
        n.Vm.SearchText = text;
        Assert.Equal(expected, Names(n));
    }

    [Fact]
    public async Task Search_keeps_the_same_card_instances_and_clearing_restores_everything()
    {
        var n = await Connected();
        var all = n.Vm.Jobs.ToList();
        n.Vm.SearchText = "test";
        Assert.Same(all[1], n.Vm.Jobs[0]);
        n.Vm.SearchText = "";
        Assert.Equal(all, n.Vm.Jobs);
    }

    [Fact]
    public async Task The_summary_says_how_many_jobs_are_hidden_but_the_total_is_unchanged()
    {
        var n = await Connected();
        n.Vm.SearchText = "octocat/beta";
        Assert.True(n.Vm.HasFilter);
        Assert.Equal("Showing 2 of 4 jobs", n.Vm.FilterSummary);
        Assert.Equal("4", n.Vm.JobCount);
        n.Vm.SearchText = "build";
        Assert.Equal("Showing 1 of 4 jobs", n.Vm.FilterSummary);
    }

    // ---------- status ----------
    [Theory]
    [InlineData(JobStatusFilter.All, new[] { "build", "test", "deploy", "gpu-train" })]
    [InlineData(JobStatusFilter.Running, new[] { "build" })]
    [InlineData(JobStatusFilter.Queued, new[] { "test", "deploy" })]
    [InlineData(JobStatusFilter.Unmatched, new[] { "gpu-train" })]
    public async Task Status_filter_selects_running_queued_or_unmatched_jobs(JobStatusFilter filter, string[] expected)
    {
        var n = await Connected();
        n.Vm.StatusFilter = filter;
        Assert.Equal(expected, Names(n));
    }

    [Fact]
    public async Task Unmatched_jobs_are_flagged_so_they_can_stand_out()
    {
        var n = await Connected();
        Assert.Equal([false, false, false, true], n.Vm.Jobs.Select(j => j.IsUnmatched));
    }

    [Fact]
    public async Task A_running_job_with_no_known_runner_is_not_called_unmatched()
    {
        var n = await Connected(new Snapshot("octocat", 1, 0, new Summary(0, 0, 0, 0, 1), [], [Mk(1, "run", "octocat/alpha", "in_progress")], []));
        Assert.False(n.Vm.Jobs[0].IsUnmatched);
    }

    [Fact]
    public async Task Search_and_status_combine()
    {
        var n = await Connected();
        n.Vm.StatusFilter = JobStatusFilter.Queued;
        n.Vm.SearchText = "beta";
        Assert.Equal(["deploy"], Names(n));
        Assert.Equal("Showing 1 of 4 jobs", n.Vm.FilterSummary);
    }

    [Fact]
    public async Task Clear_filters_resets_search_and_status_but_keeps_the_grouping()
    {
        var n = await Connected();
        n.Vm.SearchText = "x"; n.Vm.StatusFilter = JobStatusFilter.Running; n.Vm.GroupBy = JobGrouping.Repository;
        n.Vm.ClearFiltersCommand.Execute(null);
        Assert.Equal("", n.Vm.SearchText);
        Assert.Equal(JobStatusFilter.All, n.Vm.StatusFilter);
        Assert.Equal(JobGrouping.Repository, n.Vm.GroupBy);
        Assert.Equal(4, n.Vm.Jobs.Count);
    }

    // ---------- empty states ----------
    [Fact]
    public async Task When_the_filter_hides_every_job_the_empty_state_explains_it_instead_of_all_clear()
    {
        var n = await Connected();
        n.Vm.SearchText = "zzz";
        Assert.Equal("No jobs match your filter", n.Vm.JobsEmpty!.Title);
        Assert.Contains("4", n.Vm.JobsEmpty.Detail);
        n.Vm.SearchText = "";
        Assert.Null(n.Vm.JobsEmpty);
    }

    [Fact]
    public async Task A_snapshot_with_no_jobs_is_still_all_clear_whatever_the_filter()
    {
        var n = await Connected(new Snapshot("octocat", 1, 0, new Summary(1, 0, 0, 0, 0), [Alpha], [], []));
        n.Vm.StatusFilter = JobStatusFilter.Running;
        Assert.Equal("All clear", n.Vm.JobsEmpty!.Title);
        Assert.Equal("", n.Vm.FilterSummary);
    }

    // ---------- grouping ----------
    [Fact]
    public async Task Without_grouping_there_is_one_headerless_group()
    {
        var n = await Connected();
        var group = Assert.Single(n.Vm.JobGroups);
        Assert.Equal("", group.Header);
        Assert.False(n.Vm.ShowGroupHeaders);
        Assert.Equal(4, group.Jobs.Count);
    }

    [Fact]
    public async Task Grouping_by_repository_orders_groups_by_name_and_keeps_queue_order_inside()
    {
        var n = await Connected();
        n.Vm.GroupBy = JobGrouping.Repository;
        Assert.True(n.Vm.ShowGroupHeaders);
        Assert.Equal(["octocat/alpha · 2", "octocat/beta · 2"], n.Vm.JobGroups.Select(g => g.Header));
        Assert.Equal(["build", "test"], n.Vm.JobGroups[0].Jobs.Select(j => j.Name));
        Assert.Equal(["deploy", "gpu-train"], n.Vm.JobGroups[1].Jobs.Select(j => j.Name));
        Assert.Equal(["build", "test", "deploy", "gpu-train"], Names(n)); // the flat list follows the display order
    }

    [Fact]
    public async Task Grouping_by_runner_puts_unmatched_first_then_each_runner_then_waiting()
    {
        var n = await Connected();
        n.Vm.GroupBy = JobGrouping.Runner;
        Assert.Equal(["No matching runner · 1", "alpha-runner · 1", "Waiting for a runner · 2"], n.Vm.JobGroups.Select(g => g.Header));
        Assert.Equal(["gpu-train"], n.Vm.JobGroups[0].Jobs.Select(j => j.Name));
        Assert.Equal(["build"], n.Vm.JobGroups[1].Jobs.Select(j => j.Name));
        Assert.Equal(["test", "deploy"], n.Vm.JobGroups[2].Jobs.Select(j => j.Name));
    }

    [Fact]
    public async Task Group_counts_reflect_the_filter_and_empty_groups_disappear()
    {
        var n = await Connected();
        n.Vm.GroupBy = JobGrouping.Repository;
        n.Vm.StatusFilter = JobStatusFilter.Unmatched;
        Assert.Equal(["octocat/beta · 1"], n.Vm.JobGroups.Select(g => g.Header));
    }

    [Fact]
    public async Task A_running_job_is_grouped_under_the_runner_the_snapshot_assigns_even_without_a_runner_name()
    {
        var job = Mk(1, "build", "octocat/alpha", "in_progress", assigned: Alpha.Key); // no runner_name from the API
        var n = await Connected(new Snapshot("octocat", 1, 0, new Summary(0, 1, 0, 0, 1), [Alpha], [job], []));
        n.Vm.GroupBy = JobGrouping.Runner;
        Assert.Equal(["alpha-runner · 1"], n.Vm.JobGroups.Select(g => g.Header));
    }

    // ---------- lifecycle ----------
    [Fact]
    public async Task Filters_survive_refreshes_and_apply_to_new_data()
    {
        var calls = 0;
        var n = new Nav(Data());
        n.Source = new ScriptedSource(_ => Task.FromResult(++calls == 1 ? Data() : Data() with { Jobs = [.. Data().Jobs, Mk(5, "build-docs", "octocat/alpha", "queued", match: [Alpha.Key])] }));
        n.Vm = new MonitorViewModel(_ => n.Source, n.Time, n.Delayer, n.Launcher, n.Clipboard);
        await n.Connect();
        n.Vm.SearchText = "build";
        Assert.Equal(["build"], Names(n));
        await n.Delayer.FireAsync();
        Assert.Equal(["build", "build-docs"], Names(n));
    }

    [Fact]
    public async Task Ages_keep_ticking_on_grouped_filtered_cards()
    {
        var job = Nav.J(11, "queued", created: "2026-01-01T11:55:00Z");
        var n = await Connected(Nav.Snap([Nav.Repo()], [job]));
        n.Vm.GroupBy = JobGrouping.Repository;
        var card = n.Vm.JobGroups[0].Jobs[0];
        n.Time.Advance(TimeSpan.FromMinutes(10));
        await n.Delayer.FireAsync();
        Assert.Same(card, n.Vm.JobGroups[0].Jobs[0]);
        Assert.Equal("queued 15 min ago", card.AgeText);
    }

    [Fact]
    public async Task Disconnect_clears_the_search_and_the_job_list_but_keeps_the_preferences()
    {
        var n = await Connected();
        n.Vm.SearchText = "build"; n.Vm.GroupBy = JobGrouping.Repository; n.Vm.StatusFilter = JobStatusFilter.Queued;
        n.Vm.Disconnect();
        Assert.Equal("", n.Vm.SearchText);
        Assert.Empty(n.Vm.Jobs);
        Assert.Equal("Nothing to show yet", n.Vm.JobsEmpty!.Title);
        Assert.Equal(JobGrouping.Repository, n.Vm.GroupBy);
        Assert.Equal(JobStatusFilter.Queued, n.Vm.StatusFilter);
        Assert.False(n.Vm.HasFilter is true && n.Vm.FilterSummary.Length > 0);
    }
}

public class FilterAndGroupUiTests
{
    static readonly Runner Alpha = new("repository:octocat/alpha:1", 1, "alpha-runner", null, RunnerState.Busy, ["self-hosted"], RunnerScope.Repository, null, "octocat/alpha");
    static Snapshot Data() => new("octocat", 1, 0, new Summary(0, 1, 0, 2, 0), [Alpha], [
        new Job(1, "build", "octocat/alpha", "CI", "main", 5, null, "queued", null, null, ["self-hosted"], [Alpha.Key], null, "https://github.com/octocat/alpha/actions", RunId: 10),
        new Job(2, "gpu-train", "octocat/alpha", "CI", "main", 5, null, "queued", null, null, ["gpu"], [], null, "https://github.com/octocat/alpha/actions", RunId: 10)], []);

    static async Task<(MainWindow, MonitorViewModel)> Open(ISettingsStore? store = null)
    {
        var vm = new MonitorViewModel(_ => new ScriptedSource(_ => Task.FromResult(Data())), new ManualTime(), new FakeDelayer(), settings: store);
        var window = new MainWindow { DataContext = vm };
        window.Show();
        vm.Username = "octocat";
        await vm.ConnectAsync();
        Avalonia.Threading.Dispatcher.UIThread.RunJobs();
        return (window, vm);
    }

    static List<string?> Texts(Window w) => w.GetVisualDescendantsOf<TextBlock>().Select(t => t.Text).ToList();

    [AvaloniaFact]
    public async Task The_search_and_filter_controls_drive_the_view_model()
    {
        var (window, vm) = await Open();
        var search = window.FindControl<TextBox>("SearchBox")!;
        var status = window.FindControl<ComboBox>("StatusFilterBox")!;
        var group = window.FindControl<ComboBox>("GroupByBox")!;
        Assert.NotNull(status); Assert.NotNull(group);
        search.Text = "gpu";
        Assert.Equal("gpu", vm.SearchText);
        Avalonia.Threading.Dispatcher.UIThread.RunJobs();
        Assert.DoesNotContain(Texts(window), t => t == "build");
        Assert.Contains(Texts(window), t => t == "gpu-train");
        Assert.Contains(Texts(window), t => t == "Showing 1 of 2 jobs");
    }

    [AvaloniaFact]
    public async Task Group_headers_appear_only_when_grouping_is_on()
    {
        var (window, vm) = await Open();
        Assert.DoesNotContain(Texts(window), t => t == "octocat/alpha · 2");
        vm.GroupBy = JobGrouping.Repository;
        Avalonia.Threading.Dispatcher.UIThread.RunJobs();
        Assert.Contains(Texts(window), t => t == "octocat/alpha · 2");
    }

    [AvaloniaFact]
    public async Task A_hidden_everything_filter_shows_the_no_match_state_and_a_clear_button()
    {
        var (window, vm) = await Open();
        vm.SearchText = "zzz";
        Avalonia.Threading.Dispatcher.UIThread.RunJobs();
        Assert.Contains(Texts(window), t => t == "No jobs match your filter");
        Assert.Contains(window.GetVisualDescendantsOf<Button>(), b => b.Name == "ClearFiltersButton" && b.IsVisible);
    }

    [AvaloniaFact]
    public void The_window_restores_and_saves_its_size()
    {
        var store = new MemoryStore(new AppSettings(WindowWidth: 900, WindowHeight: 700));
        var vm = new MonitorViewModel(_ => new ScriptedSource(_ => Task.FromResult(Data())), settings: store);
        var window = new MainWindow { DataContext = vm };
        window.Show();
        Assert.Equal(900, window.Width);
        Assert.Equal(700, window.Height);
        window.Width = 1010; window.Height = 720;
        window.Close();
        Assert.Equal(1010, store.Current.WindowWidth);
        Assert.Equal(720, store.Current.WindowHeight);
    }

    [AvaloniaFact]
    public void Forget_saved_details_is_offered_only_when_something_is_saved()
    {
        var withSaved = new MainWindow { DataContext = new MonitorViewModel(_ => new ScriptedSource(_ => Task.FromResult(Data())), settings: new MemoryStore(new AppSettings("octocat"))) };
        withSaved.Show();
        Assert.True(withSaved.FindControl<Button>("ForgetButton")!.IsVisible);
        var without = new MainWindow { DataContext = new MonitorViewModel(_ => new ScriptedSource(_ => Task.FromResult(Data()))) };
        without.Show();
        Assert.False(without.FindControl<Button>("ForgetButton")!.IsVisible);
    }
}
