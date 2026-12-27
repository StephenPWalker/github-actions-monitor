using RunnerWatch.Core;
using RunnerWatch.Core.ViewModels;

namespace RunnerWatch.Tests;

sealed class ManualTime : TimeProvider
{
    long _ticks;
    public override long GetTimestamp() => _ticks;
    public override long TimestampFrequency => TimeSpan.TicksPerSecond;
    public override TimeZoneInfo LocalTimeZone => TimeZoneInfo.Utc;
    public override DateTimeOffset GetUtcNow() => new DateTimeOffset(2026, 1, 1, 12, 0, 0, TimeSpan.Zero) + TimeSpan.FromTicks(_ticks);
    public void Advance(TimeSpan t) => _ticks += t.Ticks;
}

sealed class FakeDelayer : IDelayer
{
    public List<TimeSpan> Requested { get; } = [];
    readonly List<(TimeSpan, TaskCompletionSource, CancellationToken)> _pending = [];
    public Task Delay(TimeSpan delay, CancellationToken ct)
    {
        Requested.Add(delay);
        var tcs = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        ct.Register(() => tcs.TrySetCanceled(ct));
        _pending.Add((delay, tcs, ct));
        return tcs.Task;
    }
    public int Pending => _pending.Count(p => !p.Item2.Task.IsCompleted);
    public TimeSpan? LastRequested => Requested.Count == 0 ? null : Requested[^1];
    /// <summary>Fires the most recent live timer.</summary>
    public async Task FireAsync()
    {
        var live = _pending.Last(p => !p.Item2.Task.IsCompleted);
        live.Item2.SetResult();
        await Task.Yield(); await Task.Delay(20);
    }
}

sealed class RecordingLauncher : IUrlLauncher { public List<string> Opened { get; } = []; public void Open(string url) => Opened.Add(url); }

sealed class ScriptedSource(Func<CancellationToken, Task<Snapshot>> next) : ISnapshotSource
{
    public int Calls;
    public bool Disposed;
    /// <summary>What the next TakeUsage reports, as if that many calls had just been made.</summary>
    public RequestUsage NextUsage;
    public RequestUsage TakeUsage() { var u = NextUsage; return u; }
    /// <summary>What GitHub last said about the hourly quota.</summary>
    public QuotaInfo? QuotaNow;
    public QuotaInfo? Quota => QuotaNow;
    /// <summary>Every repository filter the view-model pushed into the live session.</summary>
    public List<string[]> Filters { get; } = [];
    public void SetRepositoryFilter(IReadOnlyList<string> repos) => Filters.Add([.. repos]);
    public Task<Snapshot> CollectAsync(CancellationToken ct) { Interlocked.Increment(ref Calls); return next(ct); }
    public void Dispose() => Disposed = true;
}

public class MonitorViewModelTests
{
    static Snapshot Data(Action<SnapshotBuilder>? edit = null)
    {
        var b = new SnapshotBuilder();
        edit?.Invoke(b);
        return b.Build();
    }

    sealed class Harness
    {
        public ManualTime Time = new();
        public FakeDelayer Delayer = new();
        public RecordingLauncher Launcher = new();
        public List<ConnectionRequest> Requests = [];
        public ScriptedSource Source = null!;
        public MonitorViewModel Vm = null!;

        public Harness(Func<CancellationToken, Task<Snapshot>>? next = null, Snapshot? data = null)
        {
            var snap = data ?? Data();
            Source = new ScriptedSource(next ?? (_ => Task.FromResult(snap)));
            Vm = new MonitorViewModel(r => { Requests.Add(r); return Source; }, Time, Delayer, Launcher);
        }

        public Task Connect(string repos = "")
        {
            Vm.Username = "octocat"; Vm.Token = "test-only-placeholder"; Vm.Repos = repos;
            return Vm.ConnectAsync();
        }
    }

    // ---------- ports of the web UI tests ----------
    [Fact]
    public async Task Connect_polls_every_five_seconds_and_renders_safe_clickable_job_cards()
    {
        var h = new Harness(data: Data(b => b.Jobs[0] = b.Jobs[0] with { Name = "<script>untrusted</script>" }));
        await h.Connect();
        Assert.Equal("test-only-placeholder", Assert.Single(h.Requests).Token);
        Assert.Equal("", h.Vm.Token);
        Assert.Equal(TimeSpan.FromSeconds(5), h.Delayer.LastRequested);
        await h.Delayer.FireAsync();
        Assert.Equal(2, h.Source.Calls);
        var card = h.Vm.Jobs[0];
        Assert.Equal("https://github.com/octocat/alpha/actions", card.Url);
        Assert.Equal("<script>untrusted</script>", card.Name); // text, never markup
        h.Vm.OpenCommand.Execute(card.Url);
        Assert.Equal(["https://github.com/octocat/alpha/actions"], h.Launcher.Opened);
    }

    [Fact]
    public async Task Slow_requests_never_overlap_and_disconnect_discards_late_responses()
    {
        var gate = new TaskCompletionSource<Snapshot>();
        var h = new Harness(_ => gate.Task);
        var connecting = h.Connect();
        await h.Vm.RefreshAsync(); // already refreshing: must be a no-op
        Assert.Equal(1, h.Source.Calls);
        h.Vm.Disconnect();
        gate.SetResult(Data());
        await connecting;
        Assert.Equal(0, h.Delayer.Pending);
        Assert.Equal("", h.Vm.Username);
        Assert.Equal("", h.Vm.Token);
        Assert.Equal("—", h.Vm.Available);
        Assert.Equal("Not connected", h.Vm.RefreshLabel);
        Assert.Empty(h.Vm.Runners);
        Assert.True(h.Source.Disposed);
    }

    [Fact]
    public async Task Refresh_errors_preserve_previous_data_and_mark_it_stale()
    {
        var fail = false;
        var h = new Harness(_ => fail ? throw new GitHubException("Connection unavailable") : Task.FromResult(Data()));
        await h.Connect();
        fail = true;
        await h.Vm.RefreshAsync();
        Assert.Equal("1", h.Vm.Available);
        Assert.Contains("last successful snapshot", h.Vm.ErrorNotice);
        Assert.True(h.Vm.HasError);
        Assert.Single(h.Vm.Runners);
    }

    [Fact]
    public async Task Rate_limiting_backs_off_and_partial_data_remains_visibly_incomplete()
    {
        var h = new Harness(data: Data(b => b.Warnings.Add("GitHub rate limit reached.")));
        await h.Connect();
        Assert.Contains("Incomplete snapshot", h.Vm.WarningNotice);
        Assert.Contains("retry in 60s", h.Vm.RefreshLabel);
        Assert.Equal(TimeSpan.FromSeconds(60), h.Delayer.LastRequested);
        Assert.Equal("amber", h.Vm.LiveDot);
    }

    [Fact]
    public async Task Five_second_cadence_includes_request_time_instead_of_adding_it()
    {
        var h = new Harness();
        h.Source = new ScriptedSource(_ => { h.Time.Advance(TimeSpan.FromSeconds(2)); return Task.FromResult(Data()); });
        await h.Connect();
        Assert.Equal(TimeSpan.FromSeconds(3), h.Delayer.LastRequested);
    }

    [Fact]
    public async Task Shared_organization_runners_show_jobs_from_multiple_repositories()
    {
        var h = new Harness(data: Data(b =>
        {
            b.Organizations = 1; b.Repositories = 2;
            b.Runners = [new Runner("organization:octo-team:5", 5, "shared-arm", null, RunnerState.Busy, ["self-hosted"], RunnerScope.Organization, "octo-team", null)];
            b.Jobs = [
                Job(10, "build-one", "octo-team/one", "in_progress", assigned: "organization:octo-team:5", match: ["organization:octo-team:5"]),
                Job(11, "build-two", "octo-team/two", "queued", match: ["organization:octo-team:5"])];
        }));
        await h.Connect();
        var text = h.Vm.Runners[0].AllText;
        Assert.Contains("octo-team · Organization", text);
        Assert.Contains("build-one", text);
        Assert.Contains("build-two", text);
        Assert.Contains("1 organization", h.Vm.Scope);
        Assert.Equal("https://github.com/octo-team/one/actions", h.Vm.Jobs[0].Url);
        Assert.Equal("https://github.com/octo-team/two/actions", h.Vm.Jobs[1].Url);
        Assert.Contains("shared-arm", h.Vm.Jobs[1].MatchText);
    }

    // ---------- bugs found in the web UI ----------
    [Fact]
    public async Task A_very_slow_request_never_causes_back_to_back_polling()
    {
        var h = new Harness();
        h.Source = new ScriptedSource(_ => { h.Time.Advance(TimeSpan.FromSeconds(9)); return Task.FromResult(Data()); });
        await h.Connect();
        Assert.True(h.Delayer.LastRequested >= TimeSpan.FromSeconds(1), $"{h.Delayer.LastRequested}");
    }

    [Fact]
    public async Task Unchanged_data_does_not_rebuild_the_view()
    {
        var h = new Harness();
        await h.Connect();
        var before = h.Vm.Jobs[0];
        var runner = h.Vm.Runners[0];
        await h.Delayer.FireAsync();
        Assert.Same(before, h.Vm.Jobs[0]);
        Assert.Same(runner, h.Vm.Runners[0]);
    }

    [Fact]
    public async Task Changed_data_does_update_the_view()
    {
        var n = 0;
        var h = new Harness(_ => Task.FromResult(Data(b => b.Summary = b.Summary with { Available = ++n })));
        await h.Connect();
        Assert.Equal("1", h.Vm.Available);
        await h.Delayer.FireAsync();
        Assert.Equal("2", h.Vm.Available);
    }

    [Fact]
    public async Task Unexpected_exceptions_become_a_readable_message_not_a_crash()
    {
        var h = new Harness(_ => throw new InvalidOperationException("internal detail with secret"));
        await h.Connect();
        Assert.DoesNotContain("secret", h.Vm.ErrorNotice);
        Assert.Contains("Could not refresh", h.Vm.ErrorNotice);
        Assert.Equal(TimeSpan.FromSeconds(5), h.Delayer.LastRequested);
    }

    [Fact]
    public async Task A_refresh_that_exceeds_the_timeout_is_reported()
    {
        var h = new Harness(async ct => { await Task.Delay(Timeout.Infinite, ct); return Data(); });
        h.Vm.RefreshTimeout = TimeSpan.FromMilliseconds(50);
        await h.Connect();
        Assert.Contains("Refresh timed out", h.Vm.ErrorNotice);
        Assert.True(h.Vm.CanRefresh);
    }

    [Fact]
    public async Task Invalid_input_is_reported_without_connecting()
    {
        var h = new Harness();
        h.Vm.Username = "../bad";
        await h.Vm.ConnectAsync();
        Assert.False(h.Vm.IsConnected);
        Assert.Contains("GitHub username", h.Vm.ErrorNotice);
        Assert.Empty(h.Requests);
    }

    // ---------- characterization of the web UI ----------
    [Fact]
    public async Task Summary_tiles_counts_and_pluralization()
    {
        var h = new Harness(data: Data(b => { b.Summary = new Summary(3, 2, 1, 7, 1); b.Repositories = 2; }));
        await h.Connect();
        Assert.Equal(["3", "2", "1", "7"], [h.Vm.Available, h.Vm.Busy, h.Vm.Offline, h.Vm.Queued]);
        Assert.Equal("1", h.Vm.RunnerCount);
        Assert.Equal("1", h.Vm.JobCount);
        Assert.Equal("octocat / 2 repositories · 0 organizations · 1 running job", h.Vm.Scope);
    }

    [Fact]
    public async Task Singular_forms_are_used_for_one()
    {
        var h = new Harness(data: Data(b => { b.Repositories = 1; b.Organizations = 1; b.Summary = b.Summary with { Running = 2 }; }));
        await h.Connect();
        Assert.Equal("octocat / 1 repository · 1 organization · 2 running jobs", h.Vm.Scope);
    }

    [Fact]
    public async Task Runner_cards_describe_state_and_list_active_and_waiting_work()
    {
        var key = "repository:octocat/alpha:1";
        var h = new Harness(data: Data(b =>
        {
            b.Runners[0] = b.Runners[0] with { State = RunnerState.Busy };
            b.Jobs = [Job(1, "build", "octocat/alpha", "in_progress", workflow: "CI", assigned: key, match: [key]), Job(2, "test", "octocat/alpha", "queued", match: [key])];
        }));
        await h.Connect();
        var card = h.Vm.Runners[0];
        Assert.Equal("Busy", card.Badge);
        Assert.Contains("Currently running", card.AllText);
        Assert.Contains("CI / build", card.AllText);
        Assert.Contains("1 queued job matches labels · not assigned", card.AllText);
        Assert.Equal("https://github.com/octocat/alpha/actions", card.ActiveJobs[0].Url);
    }

    [Fact]
    public async Task Busy_runner_without_a_known_job_and_offline_runner_have_distinct_messages()
    {
        var r = new Runner("a", 1, "busy-one", null, RunnerState.Busy, [], RunnerScope.Repository, null, "octocat/alpha");
        var h = new Harness(data: Data(b => { b.Runners = [r, r with { Key = "b", Name = "off", State = RunnerState.Offline }, r with { Key = "c", Name = "idle", State = RunnerState.Available }]; b.Jobs = []; }));
        await h.Connect();
        Assert.Contains("Busy · job details not available", h.Vm.Runners[0].AllText);
        Assert.Contains("Runner is offline", h.Vm.Runners[1].AllText);
        Assert.Contains("Ready for a job", h.Vm.Runners[2].AllText);
        Assert.Equal(["Busy", "Offline", "Available"], h.Vm.Runners.Select(x => x.Badge));
    }

    [Fact]
    public async Task Empty_snapshot_shows_friendly_empty_states()
    {
        var h = new Harness(data: Data(b => { b.Runners = []; b.Jobs = []; }));
        await h.Connect();
        Assert.Contains("No runners found", h.Vm.RunnersEmpty!.Title);
        Assert.Equal("All clear", h.Vm.JobsEmpty!.Title);
        Assert.Empty(h.Vm.Runners);
    }

    [Fact]
    public async Task Job_cards_state_running_assignment_or_missing_matches()
    {
        var key = "repository:octocat/alpha:1";
        var h = new Harness(data: Data(b => b.Jobs = [
            Job(1, "run", "octocat/alpha", "in_progress", runnerName: "local-runner"),
            Job(2, "stuck", "octocat/alpha", "queued"),
            Job(3, "wait", "octocat/alpha", "queued", match: [key])]));
        await h.Connect();
        var j = h.Vm.Jobs;
        Assert.Contains("RUNNING", j[0].StatusLine); Assert.Equal("Assigned: local-runner", j[0].MatchText); Assert.True(j[0].IsRunning);
        Assert.Contains("No matching runner found", j[1].MatchText);
        Assert.Equal("Label matches: local-runner (available)", j[2].MatchText);
        Assert.Contains("QUEUED", j[2].StatusLine);
        Assert.Equal("octocat/alpha · Workflow", j[1].Meta);
    }

    [Fact]
    public async Task Job_meta_includes_workflow_run_number_and_branch()
    {
        var h = new Harness(data: Data(b => b.Jobs = [Job(1, "x", "octocat/alpha", "queued", workflow: "CI", runNumber: 5, branch: "main")]));
        await h.Connect();
        Assert.Equal("octocat/alpha · CI #5 · main", h.Vm.Jobs[0].Meta);
    }

    [Fact]
    public async Task Job_links_are_built_from_validated_repository_names_only()
    {
        var h = new Harness(data: Data(b => b.Jobs = [
            Job(1, "x", "a/b/c", "queued") with { ActionsUrl = "https://evil.example" },
            Job(2, "y", "own er/repo", "queued") with { ActionsUrl = "https://evil.example" }]));
        await h.Connect();
        Assert.All(h.Vm.Jobs, c => Assert.Null(c.Url));
        h.Vm.OpenCommand.Execute(null);
        h.Vm.OpenCommand.Execute("https://evil.example");
        Assert.Empty(h.Launcher.Opened); // only github.com/.../actions links may launch
    }

    [Fact]
    public async Task Server_errors_are_shown_and_polling_continues()
    {
        var h = new Harness(_ => throw new GitHubException("Enter your GitHub username."));
        await h.Connect();
        Assert.Contains("Enter your GitHub username.", h.Vm.ErrorNotice);
        Assert.Contains("No live data has been loaded", h.Vm.ErrorNotice);
        Assert.Contains("retrying in 5s", h.Vm.RefreshLabel);
        Assert.Equal(TimeSpan.FromSeconds(5), h.Delayer.LastRequested);
    }

    [Fact]
    public async Task Rate_limit_errors_back_off_for_a_minute()
    {
        var h = new Harness(_ => throw new GitHubException("GitHub rate limit reached."));
        await h.Connect();
        Assert.Equal(TimeSpan.FromSeconds(60), h.Delayer.LastRequested);
        Assert.Contains("Rate limited · retry in 60s", h.Vm.RefreshLabel);
    }

    [Fact]
    public async Task The_token_is_cleared_on_connect_and_the_connection_is_locked()
    {
        var h = new Harness();
        await h.Connect();
        Assert.Equal("", h.Vm.Token);
        Assert.True(h.Vm.IsConnected);
        Assert.False(h.Vm.CanEditConnection);
        Assert.True(h.Vm.ShowControls);
        Assert.Equal("Monitoring account", h.Vm.ConnectLabel);
        Assert.Equal("Live · updating every 5s", h.Vm.RefreshLabel);
        Assert.Equal("green", h.Vm.LiveDot);
        Assert.StartsWith("Last updated ", h.Vm.LastUpdated);
    }

    [Fact]
    public async Task Partial_data_shows_an_amber_dot_and_label()
    {
        var h = new Harness(data: Data(b => b.Warnings.Add("repo x runners: denied")));
        await h.Connect();
        Assert.Equal("Partial data · see warnings", h.Vm.RefreshLabel);
        Assert.Equal("amber", h.Vm.LiveDot);
        Assert.Contains("repo x runners: denied", h.Vm.WarningNotice);
    }

    [Fact]
    public async Task Repository_filter_is_passed_to_the_source()
    {
        var h = new Harness();
        await h.Connect("beta, octo-team/one");
        Assert.Equal(["beta", "octo-team/one"], h.Requests[0].Repos);
    }

    [Fact]
    public void The_connection_guide_toggles()
    {
        var h = new Harness();
        Assert.False(h.Vm.HelpVisible);
        h.Vm.ToggleHelp();
        Assert.True(h.Vm.HelpVisible);
        h.Vm.ToggleHelp();
        Assert.False(h.Vm.HelpVisible);
    }

    [Fact]
    public async Task Disconnect_restores_the_empty_dashboard_and_allows_reconnecting()
    {
        var h = new Harness();
        await h.Connect();
        h.Vm.Disconnect();
        Assert.True(h.Vm.CanEditConnection);
        Assert.False(h.Vm.ShowControls);
        Assert.Equal("A home for your runners", h.Vm.RunnersEmpty!.Title);
        Assert.Equal("Nothing to show yet", h.Vm.JobsEmpty!.Title);
        Assert.Equal("Disconnected · credentials cleared", h.Vm.LastUpdated);
        Assert.Equal("muted", h.Vm.LiveDot);
        Assert.False(h.Vm.HasError);
        await h.Connect();
        Assert.Equal(2, h.Requests.Count);
        Assert.Equal("1", h.Vm.Available);
    }

    [Fact]
    public async Task Manual_refresh_cancels_the_pending_timer_and_reschedules()
    {
        var h = new Harness();
        await h.Connect();
        Assert.Equal(1, h.Delayer.Pending);
        await h.Vm.RefreshAsync();
        Assert.Equal(1, h.Delayer.Pending);
        Assert.Equal(2, h.Source.Calls);
    }

    [Fact]
    public async Task A_stale_timer_from_a_previous_connection_never_refreshes()
    {
        var h = new Harness();
        await h.Connect();
        h.Vm.Disconnect();
        await h.Connect();
        Assert.Equal(1, h.Delayer.Pending);
    }

    [Fact]
    public void Initial_state_is_the_disconnected_dashboard()
    {
        var h = new Harness();
        Assert.Equal("—", h.Vm.Queued);
        Assert.Equal("0", h.Vm.JobCount);
        Assert.Equal("Not connected", h.Vm.RefreshLabel);
        Assert.Equal("No data loaded", h.Vm.LastUpdated);
        Assert.Equal("Connect account ↗", h.Vm.ConnectLabel);
        Assert.False(h.Vm.ShowControls);
    }

    static Job Job(long id, string name, string repo, string status, string? workflow = null, string? assigned = null,
        string[]? match = null, string? runnerName = null, long? runNumber = null, string? branch = null) =>
        new(id, name, repo, workflow, branch, runNumber, null, status, null, runnerName, ["self-hosted"], match ?? [], assigned,
            $"https://github.com/{repo}/actions");
}

/// <summary>Mutable test data mirroring the web tests' data() helper.</summary>
sealed class SnapshotBuilder
{
    public string Username = "octocat";
    public int Repositories = 1, Organizations = 0;
    public Summary Summary = new(1, 0, 0, 1, 0);
    public List<Runner> Runners = [new("repository:octocat/alpha:1", 1, "local-runner", null, RunnerState.Available, ["self-hosted"], RunnerScope.Repository, null, "octocat/alpha")];
    public List<Job> Jobs = [new(2, "job", "octocat/alpha", null, null, null, null, "queued", null, null, ["self-hosted"], ["repository:octocat/alpha:1"], null, "https://github.com/octocat/alpha/actions")];
    public List<string> Warnings = [];
    public Snapshot Build() => new(Username, Repositories, Organizations, Summary, Runners, Jobs, Warnings);
}
