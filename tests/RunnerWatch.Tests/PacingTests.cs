using System.Net;
using System.Text;
using RunnerWatch.Core;
using RunnerWatch.Core.ViewModels;

namespace RunnerWatch.Tests;

// ---------- conditional requests: 304 replies are free against GitHub's hourly quota ----------
public class ConditionalRequestTests
{
    sealed class Recorder(Func<HttpRequestMessage, int, HttpResponseMessage> respond) : HttpMessageHandler
    {
        public List<(string Url, string? IfNoneMatch)> Seen { get; } = [];
        protected override Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken ct)
        {
            Seen.Add((request.RequestUri!.ToString(), request.Headers.IfNoneMatch.FirstOrDefault()?.ToString()));
            return Task.FromResult(respond(request, Seen.Count));
        }
    }

    static HttpResponseMessage Ok(string json, string? etag = null)
    {
        var r = new HttpResponseMessage(HttpStatusCode.OK) { Content = new StringContent(json, Encoding.UTF8, "application/json") };
        if (etag is not null) r.Headers.TryAddWithoutValidation("ETag", etag);
        return r;
    }
    static HttpResponseMessage NotModified() => new(HttpStatusCode.NotModified);
    static HttpGitHubApi Api(Recorder h) => new(new HttpClient(h), new StaticTokenProvider("tok"));

    [Fact]
    public async Task A_repeat_request_sends_the_saved_etag_and_reuses_the_saved_body_on_304()
    {
        var h = new Recorder((_, n) => n == 1 ? Ok("""{"id":1,"login":"octocat"}""", "\"v1\"") : NotModified());
        var api = Api(h);
        var first = await api.GetAsync("user");
        var second = await api.GetAsync("user");
        Assert.Null(h.Seen[0].IfNoneMatch);
        Assert.Equal("\"v1\"", h.Seen[1].IfNoneMatch);
        Assert.Equal(first.ToJsonString(), second.ToJsonString());
    }

    [Fact]
    public async Task A_changed_response_replaces_the_saved_copy_and_etag()
    {
        var h = new Recorder((_, n) => n switch { 1 => Ok("""{"login":"a"}""", "\"v1\""), 2 => Ok("""{"login":"b"}""", "\"v2\""), _ => NotModified() });
        var api = Api(h);
        await api.GetAsync("user");
        Assert.Equal("b", (string?)(await api.GetAsync("user"))["login"]);
        Assert.Equal("b", (string?)(await api.GetAsync("user"))["login"]);
        Assert.Equal("\"v2\"", h.Seen[2].IfNoneMatch);
    }

    [Fact]
    public async Task Different_urls_never_share_an_etag()
    {
        var h = new Recorder((r, _) => Ok("""{"runners":[]}""", r.RequestUri!.AbsolutePath.Contains("alpha") ? "\"A\"" : "\"B\""));
        var api = Api(h);
        await api.GetAsync("repos/o/alpha/actions/runners?per_page=100");
        await api.GetAsync("repos/o/beta/actions/runners?per_page=100");
        await api.GetAsync("repos/o/alpha/actions/runners?per_page=100");
        Assert.Null(h.Seen[1].IfNoneMatch);
        Assert.Equal("\"A\"", h.Seen[2].IfNoneMatch);
    }

    [Fact]
    public async Task Responses_without_an_etag_are_never_sent_conditionally()
    {
        var h = new Recorder((_, _) => Ok("""{"login":"a"}"""));
        var api = Api(h);
        await api.GetAsync("user"); await api.GetAsync("user");
        Assert.Null(h.Seen[1].IfNoneMatch);
    }

    [Fact]
    public async Task Every_page_of_a_listing_is_conditional()
    {
        string Page(int n) => n == 1 ? """{"runners":[{"id":1,"name":"a","status":"online","busy":false,"os":"Linux","labels":[]}]}""" : """{"runners":[{"id":2,"name":"b","status":"online","busy":false,"os":"Linux","labels":[]}]}""";
        var h = new Recorder((r, _) =>
        {
            if (r.Headers.IfNoneMatch.Count > 0) return NotModified();
            var page2 = r.RequestUri!.Query.Contains("page=2");
            var res = Ok(Page(page2 ? 2 : 1), page2 ? "\"p2\"" : "\"p1\"");
            if (!page2) res.Headers.TryAddWithoutValidation("Link", "<https://api.github.com/repos/o/r/actions/runners?per_page=100&page=2>; rel=\"next\"");
            return res;
        });
        var api = Api(h);
        var first = await api.GetAsync("repos/o/r/actions/runners?per_page=100");
        var again = await api.GetAsync("repos/o/r/actions/runners?per_page=100");
        Assert.Equal(first.ToJsonString(), again.ToJsonString());
        Assert.Equal(2, ((System.Text.Json.Nodes.JsonArray)again).Count);
        Assert.Equal(4, h.Seen.Count);
        Assert.Equal(["\"p1\"", "\"p2\""], h.Seen.Skip(2).Select(s => s.IfNoneMatch));
    }

    [Fact]
    public async Task A_reply_that_fails_to_parse_is_never_saved_for_reuse()
    {
        // If a broken body were remembered, every later 304 would resurrect it.
        var h = new Recorder((_, n) => n == 1 ? Ok("this is not json", "\"bad\"") : Ok("""{"login":"a"}""", "\"good\""));
        var api = Api(h);
        await Assert.ThrowsAsync<GitHubException>(() => api.GetAsync("user"));
        await api.GetAsync("user");
        Assert.Null(h.Seen[1].IfNoneMatch);
    }

    [Fact]
    public async Task A_304_we_cannot_explain_is_a_safe_error_not_a_crash()
    {
        var h = new Recorder((_, _) => NotModified());
        var e = await Assert.ThrowsAsync<GitHubException>(() => Api(h).GetAsync("user"));
        Assert.DoesNotContain("tok", e.Message);
    }

    [Fact]
    public async Task Usage_counts_every_request_but_bills_only_the_ones_that_were_not_304()
    {
        var h = new Recorder((_, n) => n == 1 ? Ok("""{"login":"a"}""", "\"v1\"") : NotModified());
        var api = Api(h);
        await api.GetAsync("user"); await api.GetAsync("user"); await api.GetAsync("user");
        Assert.Equal(new RequestUsage(3, 1), api.TakeUsage());
        Assert.Equal(new RequestUsage(0, 0), api.TakeUsage()); // taking resets the counters
    }

    [Fact]
    public async Task Failed_requests_are_still_billed()
    {
        var h = new Recorder((_, _) => new HttpResponseMessage(HttpStatusCode.Forbidden) { Content = new StringContent("""{"message":"nope"}""") });
        var api = Api(h);
        await Assert.ThrowsAsync<GitHubException>(() => api.GetAsync("user"));
        Assert.Equal(new RequestUsage(1, 1), api.TakeUsage());
    }

    [Fact]
    public async Task Concurrent_requests_are_counted_exactly()
    {
        var h = new Recorder((_, _) => Ok("""{"login":"a"}"""));
        var api = Api(h);
        await Task.WhenAll(Enumerable.Range(0, 200).Select(_ => api.GetAsync("user")));
        Assert.Equal(new RequestUsage(200, 200), api.TakeUsage());
    }
}

// ---------- cadence that respects what a refresh costs ----------
public class PacingTests
{
    sealed class Rig
    {
        public ManualTime Time = new();
        public FakeDelayer Delayer = new();
        public ScriptedSource Source;
        public MonitorViewModel Vm;
        public Rig()
        {
            Source = new ScriptedSource(_ => Task.FromResult(Nav.Snap([Nav.Repo()], [])));
            Vm = new MonitorViewModel(_ => Source, Time, Delayer);
            Vm.Username = "octocat";
        }
        public Task Connect() => Vm.ConnectAsync();
        public async Task Next(TimeSpan? after = null) { if (after is { } a) Time.Advance(a); await Delayer.FireAsync(); }
    }

    [Fact]
    public async Task A_cheap_refresh_keeps_the_five_second_cadence()
    {
        var r = new Rig { }; r.Source.NextUsage = new(8, 8);
        await r.Connect();
        Assert.Equal(TimeSpan.FromSeconds(5), r.Delayer.LastRequested);
        Assert.Equal("Live · updating every 5s", r.Vm.RefreshLabel);
        Assert.Equal("5s refresh", r.Vm.CadenceLabel);
    }

    [Fact]
    public async Task A_big_refresh_waits_long_enough_to_stay_under_the_burst_limit()
    {
        var r = new Rig(); r.Source.NextUsage = new(129, 0);   // 129 calls, all answered 304
        await r.Connect();
        var wait = r.Delayer.LastRequested!.Value;
        Assert.InRange(wait.TotalSeconds, 15, 16);             // 129 calls / 500 per minute
        Assert.Equal("Live · updating every 16s", r.Vm.RefreshLabel);
        Assert.Equal("16s refresh", r.Vm.CadenceLabel);
    }

    [Fact]
    public async Task The_wait_scales_with_the_number_of_calls()
    {
        var r = new Rig(); r.Source.NextUsage = new(1000, 0);
        await r.Connect();
        Assert.Equal(120, r.Delayer.LastRequested!.Value.TotalSeconds, 0.5);
    }

    [Fact]
    public async Task Time_already_spent_on_the_request_counts_towards_the_wait()
    {
        var r = new Rig(); r.Source.NextUsage = new(129, 0);
        r.Source = new ScriptedSource(_ => { r.Time.Advance(TimeSpan.FromSeconds(3)); return Task.FromResult(Nav.Snap([Nav.Repo()], [])); }) { NextUsage = new(129, 0) };
        r.Vm = new MonitorViewModel(_ => r.Source, r.Time, r.Delayer); r.Vm.Username = "octocat";
        await r.Connect();
        Assert.InRange(r.Delayer.LastRequested!.Value.TotalSeconds, 12, 12.6);   // 15.5s paced minus the 3s the call took
    }

    [Fact]
    public async Task Failed_refreshes_are_paced_by_their_cost_too()
    {
        var r = new Rig();
        r.Source = new ScriptedSource(_ => throw new GitHubException("GitHub denied access (HTTP 403/404).")) { NextUsage = new(129, 129) };
        r.Vm = new MonitorViewModel(_ => r.Source, r.Time, r.Delayer); r.Vm.Username = "octocat";
        await r.Connect();
        Assert.InRange(r.Delayer.LastRequested!.Value.TotalSeconds, 15, 16);
    }

    // ----- quota guard -----
    [Fact]
    public async Task Heavy_billed_use_in_an_hour_slows_polling_to_five_minutes_and_says_so()
    {
        var r = new Rig(); r.Source.NextUsage = new(129, 1600);
        await r.Connect();
        Assert.True(r.Delayer.LastRequested!.Value.TotalSeconds < 20);       // 1600 billed so far: still fine
        await r.Next(TimeSpan.FromSeconds(20));                              // 3200 billed inside the hour
        Assert.Equal(TimeSpan.FromMinutes(5), r.Delayer.LastRequested);
        Assert.Contains("quota", r.Vm.RefreshLabel, StringComparison.OrdinalIgnoreCase);
        Assert.Equal("5m refresh", r.Vm.CadenceLabel);
    }

    [Fact]
    public async Task Staying_just_under_the_guard_does_not_slow_polling()
    {
        var r = new Rig(); r.Source.NextUsage = new(129, 1500);
        await r.Connect(); await r.Next(TimeSpan.FromSeconds(20));           // exactly 3000 billed
        Assert.True(r.Delayer.LastRequested!.Value.TotalSeconds < 20);
    }

    [Fact]
    public async Task The_guard_relaxes_once_old_usage_leaves_the_hour()
    {
        var r = new Rig(); r.Source.NextUsage = new(129, 1600);
        await r.Connect(); await r.Next(TimeSpan.FromSeconds(20));
        Assert.Equal(TimeSpan.FromMinutes(5), r.Delayer.LastRequested);
        r.Source.NextUsage = new(129, 0);
        await r.Next(TimeSpan.FromMinutes(61));                              // both heavy refreshes are now over an hour old
        Assert.True(r.Delayer.LastRequested!.Value.TotalSeconds < 20);
    }

    [Fact]
    public async Task Disconnecting_does_not_forget_what_was_already_spent_because_the_quota_belongs_to_the_token()
    {
        var r = new Rig(); r.Source.NextUsage = new(129, 3500);
        await r.Connect();
        Assert.Equal(TimeSpan.FromMinutes(5), r.Delayer.LastRequested);
        r.Vm.DisconnectCommand.Execute(null);
        r.Source.NextUsage = new(129, 0);
        await r.Connect();
        Assert.Equal(TimeSpan.FromMinutes(5), r.Delayer.LastRequested);
    }

    // ----- rate limited: back off further each time -----
    [Fact]
    public async Task Repeated_rate_limits_back_off_one_two_four_minutes_up_to_ten_and_reset_on_success()
    {
        var limited = true;
        var r = new Rig();
        r.Source = new ScriptedSource(_ => limited ? throw new GitHubException("GitHub rate limit reached. Pause monitoring.") : Task.FromResult(Nav.Snap([Nav.Repo()], [])));
        r.Vm = new MonitorViewModel(_ => r.Source, r.Time, r.Delayer); r.Vm.Username = "octocat";
        await r.Connect();
        var waits = new List<double> { r.Delayer.LastRequested!.Value.TotalSeconds };
        for (var i = 0; i < 5; i++) { await r.Next(); waits.Add(r.Delayer.LastRequested!.Value.TotalSeconds); }
        Assert.Equal([60.0, 120, 240, 480, 600, 600], waits);
        limited = false;
        await r.Next();
        Assert.Equal(5, r.Delayer.LastRequested!.Value.TotalSeconds);
        limited = true;
        await r.Next();
        Assert.Equal(60, r.Delayer.LastRequested!.Value.TotalSeconds);       // streak was reset
    }
}
