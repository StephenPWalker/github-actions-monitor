using System.Text.Json.Nodes;
using RunnerWatch.Core;

namespace RunnerWatch.Tests;

public class CachingApiTests
{
    sealed class Counting : IGitHubApi
    {
        public int Count;
        public Task<JsonNode> GetAsync(string endpoint, CancellationToken ct = default)
        {
            var n = Interlocked.Increment(ref Count);
            return endpoint == "boom" ? Task.FromException<JsonNode>(new GitHubException("fail")) : Task.FromResult<JsonNode>(new JsonObject { ["n"] = n });
        }
    }

    sealed class ManualTime : TimeProvider
    {
        long _ticks;
        public override long GetTimestamp() => _ticks;
        public override long TimestampFrequency => TimeSpan.TicksPerSecond;
        public void Advance(TimeSpan t) => _ticks += t.Ticks;
    }

    [Fact]
    public async Task Slow_changing_listings_are_cached_within_the_ttl()
    {
        var inner = new Counting();
        var cache = new CachingApi(inner, TimeSpan.FromSeconds(60), ["user/repos?"]);
        var a = await cache.GetAsync("user/repos?per_page=100");
        var b = await cache.GetAsync("user/repos?per_page=100");
        Assert.Equal(a.ToJsonString(), b.ToJsonString());
        Assert.Equal(1, inner.Count);
    }

    [Fact]
    public async Task Cached_values_are_copies_so_callers_cannot_corrupt_the_cache()
    {
        var cache = new CachingApi(new Counting(), TimeSpan.FromSeconds(60), ["user/"]);
        var a = await cache.GetAsync("user/repos?x");
        a["n"] = 999;
        Assert.NotEqual(999, (int)(await cache.GetAsync("user/repos?x"))["n"]!);
    }

    [Fact]
    public async Task Live_endpoints_are_never_cached()
    {
        var inner = new Counting();
        var cache = new CachingApi(inner, TimeSpan.FromSeconds(60), ["user/repos?"]);
        foreach (var e in new[] { "repos/a/b/actions/runs?status=queued", "repos/a/b/actions/runs?status=queued", "user", "user" })
            await cache.GetAsync(e);
        Assert.Equal(4, inner.Count);
    }

    [Fact]
    public async Task Entries_expire_and_failures_are_not_cached()
    {
        var inner = new Counting();
        var time = new ManualTime();
        var cache = new CachingApi(inner, TimeSpan.FromSeconds(60), ["user/", "boom"], time);
        await cache.GetAsync("user/orgs?per_page=100");
        time.Advance(TimeSpan.FromSeconds(61));
        await cache.GetAsync("user/orgs?per_page=100");
        await Assert.ThrowsAsync<GitHubException>(() => cache.GetAsync("boom"));
        await Assert.ThrowsAsync<GitHubException>(() => cache.GetAsync("boom"));
        Assert.Equal(4, inner.Count);
    }

    [Fact]
    public async Task Separate_instances_never_share_data()
    {
        var a = new Counting(); var b = new Counting();
        await new CachingApi(a, TimeSpan.FromSeconds(60), ["user/"]).GetAsync("user/repos?x");
        await new CachingApi(b, TimeSpan.FromSeconds(60), ["user/"]).GetAsync("user/repos?x");
        Assert.Equal(1, b.Count);
    }
}
