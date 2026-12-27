using System.Net;
using System.Text;
using RunnerWatch.Core;

namespace RunnerWatch.Tests;

public class HttpGitHubApiTests
{
    sealed class Stub(Func<HttpRequestMessage, HttpResponseMessage> respond) : HttpMessageHandler
    {
        public List<HttpRequestMessage> Requests { get; } = [];
        protected override Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken ct)
        {
            Requests.Add(request);
            return Task.FromResult(respond(request));
        }
    }

    static HttpResponseMessage Json(string body, HttpStatusCode code = HttpStatusCode.OK, string? link = null, int? remaining = null)
    {
        var r = new HttpResponseMessage(code) { Content = new StringContent(body.Replace('\'', '"'), Encoding.UTF8, "application/json") };
        if (link != null) r.Headers.TryAddWithoutValidation("Link", link);
        if (remaining != null) r.Headers.TryAddWithoutValidation("X-RateLimit-Remaining", remaining.ToString());
        return r;
    }

    static HttpGitHubApi Api(Stub stub, string token = "tok") =>
        new(new HttpClient(stub), new StaticTokenProvider(token), TimeSpan.FromSeconds(5));

    [Fact]
    public async Task Sends_read_only_authenticated_github_requests()
    {
        var stub = new Stub(_ => Json("{'login':'octocat'}"));
        var user = await Api(stub).GetAsync("user");
        Assert.Equal("octocat", (string?)user["login"]);
        var r = Assert.Single(stub.Requests);
        Assert.Equal(HttpMethod.Get, r.Method);
        Assert.Equal("https://api.github.com/user", r.RequestUri!.ToString());
        Assert.Equal("Bearer tok", r.Headers.Authorization!.ToString());
        Assert.Equal("2022-11-28", r.Headers.GetValues("X-GitHub-Api-Version").Single());
        Assert.Contains("application/vnd.github+json", r.Headers.GetValues("Accept").Single());
        Assert.NotEmpty(r.Headers.UserAgent);
    }

    [Fact]
    public async Task Follows_pagination_and_flattens_by_endpoint_kind()
    {
        var stub = new Stub(r => r.RequestUri!.Query.Contains("page=2")
            ? Json("{'runners':[{'id':2}]}")
            : Json("{'runners':[{'id':1}]}", link: "<https://api.github.com/orgs/o/actions/runners?per_page=100&page=2>; rel=\"next\", <https://api.github.com/x>; rel=\"last\""));
        var items = await Api(stub).GetAsync("orgs/o/actions/runners?per_page=100");
        Assert.Equal(new[] { 1, 2 }, items.AsArray().Select(i => (int)i!["id"]!));
        Assert.Equal(2, stub.Requests.Count); // two pages, two requests
    }

    [Fact]
    public async Task Never_follows_a_next_link_to_another_host_with_the_token()
    {
        var stub = new Stub(_ => Json("[{'id':1}]", link: "<https://evil.example/steal>; rel=\"next\""));
        await Assert.ThrowsAsync<GitHubException>(() => Api(stub).GetAsync("user/repos?per_page=100"));
        Assert.All(stub.Requests, r => Assert.Equal("api.github.com", r.RequestUri!.Host));
    }

    [Fact]
    public async Task Runs_and_jobs_decode_their_collection_keys()
    {
        var stub = new Stub(r => r.RequestUri!.AbsolutePath.EndsWith("/jobs") ? Json("{'jobs':[{'id':2}]}") : Json("{'workflow_runs':[{'id':1}]}"));
        var api = Api(stub);
        Assert.Single((await api.GetAsync("repos/o/runners/actions/runs?status=queued&per_page=100")).AsArray());
        Assert.Equal(2, (int)(await api.GetAsync("repos/o/jobs/actions/runs/1/jobs?filter=latest&per_page=100"))[0]!["id"]!);
    }

    [Theory]
    [InlineData(401, "{'message':'Bad credentials'}", "Authentication failed")]
    [InlineData(403, "{'message':'API rate limit exceeded'}", "rate limit")]
    [InlineData(429, "{'message':'slow down'}", "rate limit")]
    [InlineData(404, "{'message':'Not Found'}", "HTTP 403/404")]
    [InlineData(403, "{'message':'Must have admin rights to Repository.'}", "HTTP 403/404")]
    [InlineData(500, "{'message':'boom'}", "network")]
    public async Task Maps_http_failures_to_safe_messages(int status, string body, string expected)
    {
        var stub = new Stub(_ => Json(body, (HttpStatusCode)status));
        var e = await Assert.ThrowsAsync<GitHubException>(() => Api(stub, "private-token").GetAsync("user"));
        Assert.Contains(expected, e.Message);
        Assert.DoesNotContain("private-token", e.Message);
    }

    [Fact]
    public async Task Exhausted_quota_on_a_403_is_a_rate_limit()
    {
        var stub = new Stub(_ => Json("{'message':'Forbidden'}", HttpStatusCode.Forbidden, remaining: 0));
        var e = await Assert.ThrowsAsync<GitHubException>(() => Api(stub).GetAsync("user"));
        Assert.Contains("rate limit", e.Message);
    }

    [Fact]
    public async Task Org_admin_denials_explain_roles_versus_scopes()
    {
        var stub = new Stub(_ => Json("{'message':'You must be an org admin or have the runners and runner groups fine-grained permission.'}", HttpStatusCode.Forbidden));
        var e = await Assert.ThrowsAsync<GitHubException>(() => Api(stub).GetAsync("orgs/o/actions/runners?per_page=100"));
        Assert.Contains("organization administrator", e.Message);
    }

    [Fact]
    public async Task Invalid_json_and_unexpected_shapes_are_reported()
    {
        var e = await Assert.ThrowsAsync<GitHubException>(() => Api(new Stub(_ => Json("not json"))).GetAsync("user"));
        Assert.Equal("GitHub returned invalid JSON.", e.Message);
        await Assert.ThrowsAsync<GitHubException>(() => Api(new Stub(_ => Json("{'runners':[]}"))).GetAsync("user/repos?per_page=100"));
    }

    [Fact]
    public async Task Oversized_responses_are_rejected()
    {
        var big = new string('a', 17 * 1024 * 1024);
        var stub = new Stub(_ => new HttpResponseMessage(HttpStatusCode.OK) { Content = new StringContent("[\"" + big + "\"]") });
        var e = await Assert.ThrowsAsync<GitHubException>(() => Api(stub).GetAsync("user/repos?per_page=100"));
        Assert.Contains("16 MiB", e.Message);
    }

    [Fact]
    public async Task Hung_requests_time_out_with_a_clear_message()
    {
        var handler = new HangingHandler();
        var api = new HttpGitHubApi(new HttpClient(handler), new StaticTokenProvider("t"), TimeSpan.FromMilliseconds(100));
        var e = await Assert.ThrowsAsync<GitHubException>(() => api.GetAsync("user"));
        Assert.Contains("timed out", e.Message);
    }

    [Fact]
    public async Task Caller_cancellation_is_not_reported_as_a_timeout()
    {
        using var cts = new CancellationTokenSource(50);
        var api = new HttpGitHubApi(new HttpClient(new HangingHandler()), new StaticTokenProvider("t"), TimeSpan.FromSeconds(30));
        await Assert.ThrowsAnyAsync<OperationCanceledException>(() => api.GetAsync("user", cts.Token));
    }

    [Fact]
    public async Task Connection_failures_are_reported_without_internal_detail()
    {
        var handler = new ThrowingHandler();
        var e = await Assert.ThrowsAsync<GitHubException>(() => new HttpGitHubApi(new HttpClient(handler), new StaticTokenProvider("tok-private")).GetAsync("user"));
        Assert.Contains("network", e.Message);
        Assert.DoesNotContain("tok-private", e.Message);
        Assert.DoesNotContain("socket", e.Message, StringComparison.OrdinalIgnoreCase);
    }

    sealed class HangingHandler : HttpMessageHandler
    {
        protected override async Task<HttpResponseMessage> SendAsync(HttpRequestMessage r, CancellationToken ct)
        { await Task.Delay(Timeout.Infinite, ct); return null!; }
    }
    sealed class ThrowingHandler : HttpMessageHandler
    {
        protected override Task<HttpResponseMessage> SendAsync(HttpRequestMessage r, CancellationToken ct) =>
            throw new HttpRequestException("socket reset by peer");
    }
}

public class TokenProviderTests
{
    [Fact]
    public async Task An_explicit_token_is_used_without_starting_gh()
    {
        var provider = TokenProviders.ForSession("explicit", program: "/nonexistent/gh");
        Assert.Equal("explicit", await provider.GetTokenAsync());
    }

    [Fact]
    public async Task A_missing_gh_is_reported_clearly()
    {
        var provider = TokenProviders.ForSession("", program: "/nonexistent/gh");
        var e = await Assert.ThrowsAnyAsync<GitHubException>(async () => await provider.GetTokenAsync());
        Assert.Contains("was not found", e.Message);
    }

    static string Script(string body)
    {
        var dir = Directory.CreateTempSubdirectory("ghtok").FullName;
        var path = Path.Combine(dir, "gh");
        File.WriteAllText(path, "#!/bin/sh\n" + body + "\n");
        File.SetUnixFileMode(path, UnixFileMode.UserRead | UnixFileMode.UserWrite | UnixFileMode.UserExecute);
        return path;
    }

    [SkippableOnWindows]
    public async Task The_gh_session_token_is_read_once_and_remembered()
    {
        var counter = Path.Combine(Directory.CreateTempSubdirectory("cnt").FullName, "n");
        var p = TokenProviders.ForSession("", program: Script($"echo x >> '{counter}'; case \"$*\" in *'auth token'*'--hostname github.com'*) echo gho_abc;; esac"));
        Assert.Equal("gho_abc", await p.GetTokenAsync());
        Assert.Equal("gho_abc", await p.GetTokenAsync());
        Assert.Single(File.ReadAllLines(counter));
    }

    [SkippableOnWindows]
    public async Task A_logged_out_gh_gives_an_authentication_message_without_leaking_diagnostics()
    {
        var p = TokenProviders.ForSession("", program: Script("echo 'no oauth token found private-value' >&2; exit 1"));
        var e = await Assert.ThrowsAnyAsync<GitHubException>(async () => await p.GetTokenAsync());
        Assert.Contains("not signed in", e.Message);
        Assert.DoesNotContain("private-value", e.Message);
    }

    [SkippableOnWindows]
    public async Task A_hung_gh_times_out_promptly()
    {
        var p = TokenProviders.ForSession("", program: Script("sleep 5"), timeout: TimeSpan.FromMilliseconds(300));
        var sw = System.Diagnostics.Stopwatch.StartNew();
        var e = await Assert.ThrowsAsync<GitHubException>(async () => await p.GetTokenAsync());
        Assert.Contains("timed out", e.Message);
        Assert.True(sw.Elapsed < TimeSpan.FromSeconds(3));
    }
}

/// <summary>Runs a unix-only fact on every OS but Windows.</summary>
public sealed class SkippableOnWindowsAttribute : FactAttribute
{
    public SkippableOnWindowsAttribute() { if (OperatingSystem.IsWindows()) Skip = "requires a POSIX shell"; }
}
