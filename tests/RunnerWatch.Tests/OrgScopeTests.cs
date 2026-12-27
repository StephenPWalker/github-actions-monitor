using System.Net;
using System.Text;
using Avalonia.Controls;
using Avalonia.Headless.XUnit;
using Avalonia.Threading;
using RunnerWatch.App;
using RunnerWatch.Core;
using RunnerWatch.Core.ViewModels;
using static RunnerWatch.Tests.Fixtures;

namespace RunnerWatch.Tests;

// ---------- the client learns which scopes the token has ----------
public class TokenScopeHeaderTests
{
    sealed class Stub(string? scopesHeader) : HttpMessageHandler
    {
        protected override Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken ct)
        {
            var r = new HttpResponseMessage(HttpStatusCode.OK) { Content = new StringContent("""{"login":"a"}""", Encoding.UTF8, "application/json") };
            if (scopesHeader is not null) r.Headers.TryAddWithoutValidation("X-OAuth-Scopes", scopesHeader);
            return Task.FromResult(r);
        }
    }

    static async Task<IReadOnlyCollection<string>?> ScopesFor(string? header)
    {
        var api = new HttpGitHubApi(new HttpClient(new Stub(header)), new StaticTokenProvider("tok"));
        await api.GetAsync("user");
        return api.TokenScopes;
    }

    [Fact] public async Task Scopes_are_read_from_the_header() => Assert.Equal(["gist", "read:org", "repo", "workflow"], (await ScopesFor("gist, read:org, repo, workflow"))!.Order());
    [Fact] public async Task A_token_with_no_scopes_reports_an_empty_set() => Assert.Empty((await ScopesFor(""))!);
    [Fact] public async Task Fine_grained_tokens_send_no_header_so_the_scopes_are_unknown() => Assert.Null(await ScopesFor(null));
    [Fact] public void Scopes_are_unknown_before_any_response() => Assert.Null(new HttpGitHubApi(new HttpClient(new Stub("repo")), new StaticTokenProvider("t")).TokenScopes);
    [Fact] public async Task Spacing_and_stray_commas_are_tolerated() => Assert.Equal(["admin:org", "repo"], (await ScopesFor("  repo ,, admin:org ,"))!.Order());

    [Fact]
    public async Task The_caching_layer_passes_the_scopes_through()
    {
        var http = new HttpGitHubApi(new HttpClient(new Stub("repo")), new StaticTokenProvider("t"));
        await http.GetAsync("user");
        Assert.Equal(["repo"], ((IScopeReporter)new CachingApi(http, TimeSpan.FromSeconds(1), [])).TokenScopes);
    }
}

// ---------- the collector explains a hidden organization precisely ----------
public class OrgScopeCollectorTests
{
    sealed class ScopedApi(FakeApi inner, IReadOnlyCollection<string>? scopes) : IGitHubApi, IScopeReporter
    {
        public IReadOnlyCollection<string>? TokenScopes => scopes;
        public Task<System.Text.Json.Nodes.JsonNode> GetAsync(string endpoint, CancellationToken ct = default) => inner.GetAsync(endpoint, ct);
    }

    const string OrgRunners = "orgs/octo-team/actions/runners?per_page=100";
    static Task<Snapshot> Collect(FakeApi api, IReadOnlyCollection<string>? scopes) =>
        SnapshotCollector.CollectAsync(new ScopedApi(api, scopes), "octocat", []);

    [Fact]
    public async Task A_missing_admin_org_scope_gets_one_precise_instruction()
    {
        var s = await Collect(WithOrganization().Remove(OrgRunners), ["gist", "read:org", "repo", "workflow"]);
        var warning = Assert.Single(s.Warnings, w => w.Contains("octo-team"));
        Assert.Equal("Organization runners for octo-team are hidden: your token lacks the admin:org scope. Run: gh auth refresh -h github.com -s admin:org — then Disconnect and Connect again.", warning);
        Assert.DoesNotContain(s.Warnings, w => w.Contains("Organization inventory needs"));
    }

    [Fact]
    public async Task Personal_data_is_still_shown_when_the_organization_is_hidden()
    {
        var s = await Collect(WithOrganization().Remove(OrgRunners), ["repo"]);
        Assert.Equal(3, s.Runners.Count);
    }

    [Theory]
    [InlineData("admin:org")]
    [InlineData("manage_runners:org")]
    public async Task With_a_scope_that_grants_runner_access_the_denial_is_a_real_permission_problem_so_the_generic_message_stays(string scope)
    {
        var s = await Collect(WithOrganization().Remove(OrgRunners), ["repo", scope]);
        Assert.Contains(s.Warnings, w => w.Contains("Organization inventory needs"));
        Assert.DoesNotContain(s.Warnings, w => w.Contains("gh auth refresh"));
    }

    [Fact]
    public async Task Unknown_scopes_such_as_fine_grained_tokens_keep_the_generic_message()
    {
        var s = await Collect(WithOrganization().Remove(OrgRunners), null);
        Assert.Contains(s.Warnings, w => w.Contains("Organization inventory needs"));
        Assert.DoesNotContain(s.Warnings, w => w.Contains("gh auth refresh"));
    }

    [Fact]
    public async Task Several_hidden_organizations_share_one_warning_listed_in_order()
    {
        var api = WithOrganization().Remove(OrgRunners).Set("user/orgs?per_page=100", "[{'login':'octo-team'},{'login':'alpha-co'}]");
        var s = await Collect(api, ["repo"]);
        var warning = Assert.Single(s.Warnings, w => w.Contains("gh auth refresh"));
        Assert.StartsWith("Organization runners for alpha-co, octo-team are hidden:", warning);
    }

    [Fact]
    public async Task A_readable_organization_produces_no_warning_and_its_runners_appear()
    {
        var s = await Collect(WithOrganization(), ["repo"]);
        Assert.DoesNotContain(s.Warnings, w => w.Contains("octo-team"));
        Assert.Contains(s.Runners, r => r.Scope == RunnerScope.Organization);
    }

    [Fact]
    public async Task A_non_permission_failure_is_not_blamed_on_scopes()
    {
        var api = WithOrganization();
        api.Fail = e => e == OrgRunners ? "GitHub rate limit reached." : null;
        var s = await Collect(api, ["repo"]);
        Assert.DoesNotContain(s.Warnings, w => w.Contains("gh auth refresh"));
    }
}

// ---------- the app offers the fix ----------
public class ScopeFixViewModelTests
{
    const string Fix = "gh auth refresh -h github.com -s admin:org";
    const string Hidden = "Organization runners for octo-team are hidden: your token lacks the admin:org scope. Run: " + Fix + " — then Disconnect and Connect again.";

    static (MonitorViewModel Vm, RecordingClipboard Clip, ScriptedSource Source) Make(params string[] warnings)
    {
        var clip = new RecordingClipboard();
        var source = new ScriptedSource(_ => Task.FromResult(Nav.Snap([Nav.Repo()], []) with { Warnings = warnings }));
        return (new MonitorViewModel(_ => source, new ManualTime(), new FakeDelayer(), clipboard: clip) { Username = "octocat" }, clip, source);
    }

    [Fact]
    public async Task The_fix_is_offered_and_copies_the_exact_command()
    {
        var (vm, clip, _) = Make(Hidden);
        await vm.ConnectAsync();
        Assert.True(vm.HasScopeFix);
        Assert.True(vm.CopyScopeFixCommand.CanExecute(null));
        vm.CopyScopeFixCommand.Execute(null);
        Assert.Equal([Fix], clip.Copied);
        Assert.Contains("admin:org", vm.WarningNotice);
    }

    [Fact]
    public async Task Other_warnings_do_not_offer_it()
    {
        var (vm, clip, _) = Make("Incomplete snapshot", "GitHub rate limit reached.");
        await vm.ConnectAsync();
        Assert.False(vm.HasScopeFix);
        Assert.False(vm.CopyScopeFixCommand.CanExecute(null));
        vm.CopyScopeFixCommand.Execute(null);
        Assert.Empty(clip.Copied);
    }

    [Fact]
    public async Task The_offer_disappears_once_the_problem_is_fixed()
    {
        var (vm, _, source) = Make(Hidden);
        await vm.ConnectAsync();
        Assert.True(vm.HasScopeFix);
        vm.DisconnectCommand.Execute(null);
        Assert.False(vm.HasScopeFix);
    }

    [Fact]
    public async Task The_ui_is_told_when_it_changes()
    {
        var (vm, _, _) = Make(Hidden);
        var changed = new List<string?>();
        vm.PropertyChanged += (_, e) => changed.Add(e.PropertyName);
        await vm.ConnectAsync();
        Assert.Contains("HasScopeFix", changed);
    }
}

public class ScopeFixUiTests
{
    [AvaloniaFact]
    public async Task The_warning_shows_a_copy_fix_button_only_when_it_applies()
    {
        var snap = Nav.Snap([Nav.Repo(7)], []) with { Warnings = ["Organization runners for octo-team are hidden: your token lacks the admin:org scope. Run: gh auth refresh -h github.com -s admin:org — then Disconnect and Connect again."] };
        var vm = new MonitorViewModel(_ => new ScriptedSource(_ => Task.FromResult(snap)), new ManualTime(), new FakeDelayer(), settings: new MemoryStore());
        var window = new MainWindow { DataContext = vm };
        window.Show();
        var button = window.FindControl<Button>("CopyScopeFixButton")!;
        Assert.False(button.IsVisible);
        vm.Username = "octocat";
        await vm.ConnectAsync();
        Dispatcher.UIThread.RunJobs();
        Assert.True(button.IsVisible);
        Assert.Equal("Copy fix command", button.Content);
    }
}
