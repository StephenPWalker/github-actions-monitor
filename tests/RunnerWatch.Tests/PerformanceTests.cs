using System.Diagnostics;
using RunnerWatch.Core;

namespace RunnerWatch.Tests;

/// <summary>
/// Performance contract: a large account must be collected in under three seconds.
/// Every GitHub call costs real latency, so calls must overlap, but never unboundedly.
/// </summary>
public class PerformanceTests
{
    static FakeApi Account(int repos, int latencyMs)
    {
        var api = new FakeApi { Latency = TimeSpan.FromMilliseconds(latencyMs) };
        api.Set("user", "{'login':'octocat'}").Set("user/orgs?per_page=100", "[]");
        var list = string.Join(',', Enumerable.Range(0, repos).Select(i => $"{{'full_name':'octocat/r{i:000}','owner':{{'login':'octocat'}}}}"));
        api.Set("user/repos?per_page=100", $"[{list}]");
        for (var i = 0; i < repos; i++)
        {
            var r = $"repos/octocat/r{i:000}/actions";
            api.Set($"{r}/runners?per_page=100", $"[{{'id':{i},'name':'n{i}','status':'online','busy':false,'labels':[{{'name':'self-hosted'}}]}}]")
               .Set($"{r}/runs?status=queued&per_page=100", $"[{{'id':{1000 + i},'name':'CI','created_at':'2026-01-01T00:00:00Z'}}]")
               .Set($"{r}/runs?status=in_progress&per_page=100", "[]")
               .Set($"{r}/runs/{1000 + i}/jobs?filter=latest&per_page=100", $"[{{'id':{5000 + i},'name':'build','status':'queued','labels':['self-hosted']}}]");
        }
        return api;
    }

    [Fact]
    public async Task Thirty_repositories_at_200ms_latency_collect_under_three_seconds()
    {
        var api = Account(30, 200); // ~123 sequential calls would take ~25 s
        var sw = Stopwatch.StartNew();
        var s = await Fixtures.Collect(api);
        Assert.True(sw.Elapsed < TimeSpan.FromSeconds(3), $"took {sw.Elapsed}");
        Assert.Equal(30, s.Runners.Count);
        Assert.Equal(30, s.Jobs.Count);
    }

    [Fact]
    public async Task A_hundred_repositories_at_100ms_latency_collect_under_three_seconds()
    {
        var sw = Stopwatch.StartNew();
        var s = await Fixtures.Collect(Account(100, 100));
        Assert.True(sw.Elapsed < TimeSpan.FromSeconds(3), $"took {sw.Elapsed}");
        Assert.Equal(100, s.Jobs.Count);
    }

    [Fact]
    public async Task Concurrency_is_bounded_so_github_and_the_machine_are_not_flooded()
    {
        var api = Account(120, 20);
        await Fixtures.Collect(api);
        Assert.InRange(api.Peak, 2, SnapshotCollector.MaxConcurrentCalls);
    }

    [Fact]
    public async Task Parallel_collection_is_deterministic_and_ordered()
    {
        var a = await Fixtures.Collect(Account(25, 5));
        var b = await Fixtures.Collect(Account(25, 5));
        Assert.Equal(a.Runners.Select(r => r.Key), b.Runners.Select(r => r.Key));
        Assert.Equal(a.Jobs.Select(j => j.Id), b.Jobs.Select(j => j.Id));
        var repos = a.Runners.Select(r => r.Repo!).ToList();
        Assert.Equal(repos.OrderBy(x => x, StringComparer.Ordinal), repos);
    }

    [Fact]
    public async Task No_endpoint_is_requested_twice()
    {
        var api = Account(10, 1);
        await Fixtures.Collect(api);
        var calls = api.Calls.ToList();
        Assert.Equal(calls.Count, calls.Distinct().Count());
    }

    [Fact]
    public async Task Archived_repositories_are_not_polled_for_workflow_runs()
    {
        var api = Account(3, 1);
        api.Data["user/repos?per_page=100"][1]!["archived"] = true;
        var s = await Fixtures.Collect(api);
        Assert.Equal(3, s.Repositories);
        Assert.DoesNotContain(api.Calls, c => c.StartsWith("repos/octocat/r001/actions/runs"));
    }

    [Fact]
    public async Task Account_check_overlaps_the_repository_listing()
    {
        var sw = Stopwatch.StartNew();
        await Fixtures.Collect(Account(0, 100));
        Assert.True(sw.Elapsed < TimeSpan.FromMilliseconds(250), $"took {sw.Elapsed}");
    }

    [Fact]
    public async Task A_rate_limit_stops_further_requests_and_is_reported_once()
    {
        var api = Account(150, 5);
        api.Fail = e => e.StartsWith("repos/") ? "GitHub rate limit reached. Pause monitoring." : null;
        var s = await Fixtures.Collect(api);
        Assert.Single(s.Warnings, w => w.Contains("rate limit", StringComparison.OrdinalIgnoreCase));
        Assert.True(api.Calls.Count(c => c.StartsWith("repos/")) <= SnapshotCollector.MaxConcurrentCalls + 8,
            $"kept calling GitHub after a rate limit: {api.Calls.Count}");
    }
}
