using System.Collections.Concurrent;
using System.Text.Json.Nodes;
using RunnerWatch.Core;

namespace RunnerWatch.Tests;

public static class J
{
    /// <summary>Parses JSON written with single quotes to keep fixtures readable.</summary>
    public static JsonNode P(string json) => JsonNode.Parse(json.Replace('\'', '"'))!;
}

/// <summary>In-memory GitHub: unknown endpoints behave like a 403, as in the Rust fixtures.</summary>
public class FakeApi : IGitHubApi
{
    public ConcurrentDictionary<string, JsonNode> Data { get; } = new();
    public ConcurrentQueue<string> Calls { get; } = new();
    public TimeSpan Latency { get; set; }
    public Func<string, string?>? Fail { get; set; }
    int _inFlight, _peak;
    public int Peak => _peak;

    public FakeApi Set(string endpoint, string json) { Data[endpoint] = J.P(json); return this; }
    public FakeApi Remove(string endpoint) { Data.TryRemove(endpoint, out _); return this; }

    public async Task<JsonNode> GetAsync(string endpoint, CancellationToken ct = default)
    {
        Calls.Enqueue(endpoint);
        var now = Interlocked.Increment(ref _inFlight);
        int seen;
        do { seen = _peak; } while (now > seen && Interlocked.CompareExchange(ref _peak, now, seen) != seen);
        try
        {
            if (Latency > TimeSpan.Zero) await Task.Delay(Latency, ct);
            if (Fail?.Invoke(endpoint) is { } message) throw new GitHubException(message);
            return Data.TryGetValue(endpoint, out var node)
                ? node.DeepClone()
                : throw new GitHubException("GitHub denied access (HTTP 403).");
        }
        finally { Interlocked.Decrement(ref _inFlight); }
    }
}

public static class Fixtures
{
    public const string AlphaRunners = "repos/octocat/alpha/actions/runners?per_page=100";
    public const string AlphaQueued = "repos/octocat/alpha/actions/runs?status=queued&per_page=100";
    public const string AlphaRunning = "repos/octocat/alpha/actions/runs?status=in_progress&per_page=100";
    public const string AlphaJobs10 = "repos/octocat/alpha/actions/runs/10/jobs?filter=latest&per_page=100";

    public static FakeApi Personal() => new FakeApi()
        .Set("user", "{'login':'octocat'}")
        .Set("user/orgs?per_page=100", "[]")
        .Set("user/repos?per_page=100", """
            [{'full_name':'octocat/alpha','owner':{'login':'octocat'}},
             {'full_name':'octocat/beta','owner':{'login':'octocat'}},
             {'full_name':'other/shared','owner':{'login':'other'}}]
            """)
        .Set(AlphaRunners, """
            [{'id':1,'name':'idle','status':'online','busy':false,'labels':[{'name':'self-hosted'},{'name':'Linux'}]},
             {'id':2,'name':'working','status':'online','busy':true,'labels':[{'name':'self-hosted'},{'name':'Linux'}]},
             {'id':3,'name':'offline','status':'offline','busy':false,'labels':[{'name':'self-hosted'},{'name':'Windows'}]}]
            """)
        .Set(AlphaQueued, "[{'id':10,'name':'CI','head_branch':'main','run_number':5,'created_at':'2026-11-13T10:00:00Z'}]")
        .Set(AlphaRunning, "[{'id':10,'name':'CI','head_branch':'main','run_number':5}]")
        .Set(AlphaJobs10, """
            [{'id':11,'name':'test','status':'queued','labels':['self-hosted','linux'],'runner_id':null},
             {'id':12,'name':'build','status':'in_progress','labels':['self-hosted','Linux'],'runner_id':2},
             {'id':13,'name':'hosted','status':'queued','labels':['ubuntu-latest']},
             {'id':14,'name':'done','status':'completed','labels':['self-hosted']},
             {'id':15,'name':'gpu','status':'queued','labels':['self-hosted','gpu']},
             {'id':16,'name':'custom','status':'queued','labels':['Linux']}]
            """)
        .Set("repos/octocat/beta/actions/runners?per_page=100", "[]")
        .Set("repos/octocat/beta/actions/runs?status=queued&per_page=100", "[]")
        .Set("repos/octocat/beta/actions/runs?status=in_progress&per_page=100", "[]");

    public static FakeApi WithOrganization()
    {
        var api = Personal().Set("user/orgs?per_page=100", "[{'login':'octo-team'}]");
        var repos = (JsonArray)api.Data["user/repos?per_page=100"];
        repos.Add(J.P("{'full_name':'octo-team/one','owner':{'login':'octo-team','type':'Organization'}}"));
        repos.Add(J.P("{'full_name':'octo-team/two','owner':{'login':'octo-team','type':'Organization'}}"));
        api.Set("orgs/octo-team/actions/runners?per_page=100",
            "[{'id':50,'name':'shared-arm','status':'online','busy':false,'labels':[{'name':'self-hosted'},{'name':'ARM64'}]}]");
        foreach (var (name, run, job) in new[] { ("one", 30, 31), ("two", 40, 41) })
        {
            api.Set($"repos/octo-team/{name}/actions/runners?per_page=100", "[]")
               .Set($"repos/octo-team/{name}/actions/runs?status=queued&per_page=100", $"[{{'id':{run}}}]")
               .Set($"repos/octo-team/{name}/actions/runs?status=in_progress&per_page=100", "[]")
               .Set($"repos/octo-team/{name}/actions/runs/{run}/jobs?filter=latest&per_page=100",
                    $"[{{'id':{job},'name':'test-arm','status':'queued','labels':['self-hosted','arm64']}}]");
        }
        return api;
    }

    public static Task<Snapshot> Collect(FakeApi api, string user = "octocat", params string[] filter) =>
        SnapshotCollector.CollectAsync(api, user, filter);
}
