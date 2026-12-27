using System.Net;
using System.Text;
using RunnerWatch.Core;
using RunnerWatch.Core.ViewModels;

namespace RunnerWatch.Tests;

// ---------- reading GitHub's own quota figures from the response headers ----------
public class QuotaHeaderTests
{
    sealed class Stub(Func<int, HttpResponseMessage> respond) : HttpMessageHandler
    {
        int _n;
        protected override Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken ct) =>
            Task.FromResult(respond(Interlocked.Increment(ref _n)));
    }

    static HttpResponseMessage Reply(string? remaining, string? limit = "5000", string? reset = "1800000000", HttpStatusCode code = HttpStatusCode.OK, string body = """{"login":"a"}""")
    {
        var r = new HttpResponseMessage(code) { Content = new StringContent(body, Encoding.UTF8, "application/json") };
        if (remaining is not null) r.Headers.TryAddWithoutValidation("X-RateLimit-Remaining", remaining);
        if (limit is not null) r.Headers.TryAddWithoutValidation("X-RateLimit-Limit", limit);
        if (reset is not null) r.Headers.TryAddWithoutValidation("X-RateLimit-Reset", reset);
        return r;
    }
    static HttpGitHubApi Api(Func<int, HttpResponseMessage> f) => new(new HttpClient(new Stub(f)), new StaticTokenProvider("tok"));

    [Fact]
    public void There_is_no_quota_figure_before_any_response() =>
        Assert.Null(Api(_ => Reply("1")).Quota);

    [Fact]
    public async Task Quota_comes_from_the_rate_limit_headers()
    {
        var api = Api(_ => Reply("4870"));
        await api.GetAsync("user");
        Assert.Equal(new QuotaInfo(4870, 5000, DateTimeOffset.FromUnixTimeSeconds(1800000000)), api.Quota);
    }

    [Fact]
    public async Task The_lowest_remaining_figure_in_a_window_wins_even_when_replies_arrive_out_of_order()
    {
        var api = Api(n => Reply(n == 1 ? "4000" : "4500"));
        await api.GetAsync("user"); await api.GetAsync("user");
        Assert.Equal(4000, api.Quota!.Remaining);
    }

    [Fact]
    public async Task A_newer_window_replaces_the_old_one()
    {
        var api = Api(n => n == 1 ? Reply("10", reset: "1800000000") : Reply("4999", reset: "1800003600"));
        await api.GetAsync("user"); await api.GetAsync("user");
        Assert.Equal(new QuotaInfo(4999, 5000, DateTimeOffset.FromUnixTimeSeconds(1800003600)), api.Quota);
    }

    [Fact]
    public async Task An_older_window_never_overwrites_a_newer_one()
    {
        var api = Api(n => n == 1 ? Reply("4999", reset: "1800003600") : Reply("10", reset: "1800000000"));
        await api.GetAsync("user"); await api.GetAsync("user");
        Assert.Equal(4999, api.Quota!.Remaining);
    }

    [Fact]
    public async Task Error_replies_report_the_quota_too()
    {
        var api = Api(_ => Reply("0", code: HttpStatusCode.Forbidden, body: """{"message":"API rate limit exceeded"}"""));
        await Assert.ThrowsAsync<GitHubException>(() => api.GetAsync("user"));
        Assert.Equal(0, api.Quota!.Remaining);
    }

    [Theory]
    [InlineData("abc", "5000", "1800000000")]   // not a number
    [InlineData("-5", "5000", "1800000000")]    // negative
    [InlineData("10", "0", "1800000000")]       // a limit of zero is meaningless
    [InlineData("6000", "5000", "1800000000")]  // more left than the limit
    [InlineData("10", "5000", "soon")]          // not a time
    [InlineData("10", "5000", "99999999999999")] // out of range
    [InlineData(null, "5000", "1800000000")]    // missing
    public async Task Nonsense_headers_are_ignored(string? remaining, string limit, string reset)
    {
        var api = Api(_ => Reply(remaining, limit, reset));
        await api.GetAsync("user");
        Assert.Null(api.Quota);
    }
}

// ---------- showing it, and acting on it ----------
public class QuotaViewModelTests
{
    sealed class Rig
    {
        public ManualTime Time = new();                 // 2026-01-01 12:00 UTC
        public FakeDelayer Delayer = new();
        public ScriptedSource Source = new(_ => Task.FromResult(Nav.Snap([Nav.Repo()], [])));
        public MonitorViewModel Vm;
        public Rig() { Vm = new MonitorViewModel(_ => Source, Time, Delayer); Vm.Username = "octocat"; }
        public static DateTimeOffset At(int minutes) => new DateTimeOffset(2026, 1, 1, 12, 0, 0, TimeSpan.Zero).AddMinutes(minutes);
    }

    [Fact]
    public async Task The_quota_is_shown_with_thousands_separators_and_the_reset_time()
    {
        var r = new Rig(); r.Source.QuotaNow = new(4870, 5000, Rig.At(41));
        await r.Vm.ConnectAsync();
        Assert.True(r.Vm.HasQuota);
        Assert.Equal("4,870 of 5,000 API calls left · resets 12:41", r.Vm.QuotaText);
        Assert.False(r.Vm.QuotaLow);
    }

    [Fact]
    public async Task Nothing_is_shown_when_GitHub_has_not_told_us()
    {
        var r = new Rig();
        await r.Vm.ConnectAsync();
        Assert.False(r.Vm.HasQuota);
        Assert.Equal("", r.Vm.QuotaText);
    }

    [Fact]
    public async Task The_figure_follows_each_refresh()
    {
        var r = new Rig(); r.Source.QuotaNow = new(4870, 5000, Rig.At(41));
        await r.Vm.ConnectAsync();
        r.Source.QuotaNow = new(4741, 5000, Rig.At(41));
        await r.Delayer.FireAsync();
        Assert.StartsWith("4,741 of 5,000", r.Vm.QuotaText);
    }

    [Fact]
    public async Task Below_ten_percent_the_quota_is_flagged_in_words_and_polling_slows()
    {
        var r = new Rig(); r.Source.QuotaNow = new(300, 5000, Rig.At(41));
        await r.Vm.ConnectAsync();
        Assert.True(r.Vm.QuotaLow);
        Assert.StartsWith("⚠ ", r.Vm.QuotaText);                      // not colour alone
        Assert.Equal(TimeSpan.FromMinutes(5), r.Delayer.LastRequested);
        Assert.Contains("quota", r.Vm.RefreshLabel, StringComparison.OrdinalIgnoreCase);
    }

    [Fact]
    public async Task Exactly_ten_percent_left_is_still_normal()
    {
        var r = new Rig(); r.Source.QuotaNow = new(500, 5000, Rig.At(41));
        await r.Vm.ConnectAsync();
        Assert.False(r.Vm.QuotaLow);
        Assert.True(r.Delayer.LastRequested!.Value.TotalSeconds < 20);
    }

    [Fact]
    public async Task With_nothing_left_the_app_waits_for_the_reset_instead_of_hammering_GitHub()
    {
        var r = new Rig(); r.Source.QuotaNow = new(0, 5000, Rig.At(30));
        await r.Vm.ConnectAsync();
        Assert.InRange(r.Delayer.LastRequested!.Value.TotalMinutes, 30, 30.2);   // 12:30 plus a few seconds' grace
        Assert.Equal("Quota used up · resuming at 12:30", r.Vm.RefreshLabel);
        Assert.StartsWith("⚠ 0 of 5,000", r.Vm.QuotaText);
    }

    [Fact]
    public async Task A_far_away_reset_time_is_capped_at_just_over_an_hour()
    {
        var r = new Rig(); r.Source.QuotaNow = new(0, 5000, Rig.At(60 * 24));
        await r.Vm.ConnectAsync();
        Assert.Equal(TimeSpan.FromMinutes(65), r.Delayer.LastRequested);
    }

    [Fact]
    public async Task A_reset_time_in_the_past_does_not_stall_polling()
    {
        var r = new Rig(); r.Source.QuotaNow = new(0, 5000, Rig.At(-10));
        await r.Vm.ConnectAsync();
        Assert.True(r.Delayer.LastRequested!.Value.TotalMinutes <= 5.1);
    }

    [Fact]
    public async Task Disconnecting_clears_the_figure()
    {
        var r = new Rig(); r.Source.QuotaNow = new(4870, 5000, Rig.At(41));
        await r.Vm.ConnectAsync();
        r.Vm.DisconnectCommand.Execute(null);
        Assert.False(r.Vm.HasQuota);
        Assert.Equal("", r.Vm.QuotaText);
    }

    [Fact]
    public async Task Changes_are_announced_to_the_ui()
    {
        var r = new Rig(); r.Source.QuotaNow = new(4870, 5000, Rig.At(41));
        var changed = new List<string?>();
        r.Vm.PropertyChanged += (_, e) => changed.Add(e.PropertyName);
        await r.Vm.ConnectAsync();
        Assert.Contains("QuotaText", changed); Assert.Contains("HasQuota", changed);
    }
}
