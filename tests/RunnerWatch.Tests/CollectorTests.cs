using RunnerWatch.Core;
using static RunnerWatch.Tests.Fixtures;

namespace RunnerWatch.Tests;

public class CollectorTests
{
    [Fact]
    public async Task Rejects_account_mismatch()
    {
        var e = await Assert.ThrowsAsync<SnapshotException>(() => Collect(Personal(), "someone"));
        Assert.Contains("account", e.Message);
    }

    [Fact]
    public async Task Missing_account_login_is_an_error()
    {
        var api = Personal().Set("user", "{}");
        var e = await Assert.ThrowsAsync<SnapshotException>(() => Collect(api));
        Assert.Equal("GitHub did not return an account.", e.Message);
    }

    [Fact]
    public async Task Reports_idle_busy_offline_and_only_personal_repos()
    {
        var s = await Collect(Personal(), "OCTOCAT");
        Assert.Equal(2, s.Repositories);
        Assert.Equal(new Summary(Available: 1, Busy: 1, Offline: 1, Queued: 3, Running: 1), s.Summary);
        Assert.Equal(RunnerState.Available, s.Runners[0].State);
    }

    [Fact]
    public async Task Matches_all_labels_case_insensitively_and_does_not_claim_assignment()
    {
        var s = await Collect(Personal());
        var job = s.Jobs.Single(j => j.Id == 11);
        Assert.Equal(new[] { "repository:octocat/alpha:1", "repository:octocat/alpha:2" }, job.MatchingRunnerKeys);
        Assert.Null(job.RunnerId);
        Assert.Equal("https://github.com/octocat/alpha/actions", job.ActionsUrl);
    }

    [Fact]
    public async Task Includes_unmatched_self_hosted_and_custom_labels_but_excludes_hosted_and_completed()
    {
        var s = await Collect(Personal());
        Assert.Equal(4, s.Jobs.Count); // the run listed as queued and in progress is fetched once
        Assert.Empty(s.Jobs.Single(j => j.Id == 15).MatchingRunnerKeys);
        Assert.Contains(s.Jobs, j => j.Id == 16);
        Assert.DoesNotContain(s.Jobs, j => j.Id is 13 or 14);
    }

    [Fact]
    public async Task Explicit_filter_is_owned_and_missing_repos_fail_clearly()
    {
        var s = await Collect(Personal(), "octocat", "beta");
        Assert.Equal(1, s.Repositories);
        Assert.Empty(s.Runners);
        await Assert.ThrowsAsync<SnapshotException>(() => Collect(Personal(), "octocat", "missing"));
    }

    [Fact]
    public async Task Partial_failures_are_visible_and_do_not_erase_other_repos()
    {
        var s = await Collect(Personal().Remove("repos/octocat/beta/actions/runners?per_page=100"));
        Assert.Equal(3, s.Runners.Count);
        Assert.Single(s.Warnings);
    }

    [Fact]
    public async Task Labels_never_match_runners_in_another_repository()
    {
        var api = Personal()
            .Set("repos/octocat/beta/actions/runs?status=queued&per_page=100", "[{'id':20}]")
            .Set("repos/octocat/beta/actions/runs/20/jobs?filter=latest&per_page=100",
                 "[{'id':21,'status':'queued','labels':['self-hosted','Linux']}]");
        var s = await Collect(api);
        Assert.Empty(s.Jobs.Single(j => j.Id == 21).MatchingRunnerKeys);
    }

    [Fact]
    public async Task Shared_organization_runner_is_counted_once_and_matches_jobs_across_its_repos()
    {
        var s = await Collect(WithOrganization());
        Assert.Equal(4, s.Repositories);
        Assert.Equal(1, s.Organizations);
        Assert.Equal(2, s.Summary.Available);
        var runner = Assert.Single(s.Runners, r => r.Name == "shared-arm");
        Assert.Equal("octo-team", runner.Organization);
        Assert.Equal(RunnerScope.Organization, runner.Scope);
        foreach (var id in new[] { 31, 41 })
            Assert.Equal(new[] { "organization:octo-team:50" }, s.Jobs.Single(j => j.Id == id).MatchingRunnerKeys);
    }

    [Fact]
    public async Task Organization_inventory_is_visible_even_without_repositories_or_jobs()
    {
        var s = await Collect(WithOrganization().Set("user/repos?per_page=100", "[]"));
        Assert.Equal(0, s.Repositories);
        Assert.Single(s.Runners);
        Assert.Equal(1, s.Summary.Available);
    }

    [Fact]
    public async Task Fine_grained_tokens_discover_organizations_from_repository_owners()
    {
        var s = await Collect(WithOrganization().Set("user/orgs?per_page=100", "[]"));
        Assert.Equal(1, s.Organizations);
        Assert.Contains(s.Runners, r => r.Name == "shared-arm");
    }

    [Fact]
    public async Task Qualified_repository_filter_selects_organization_scope()
    {
        var s = await Collect(WithOrganization(), "octocat", "OCTO-TEAM/ONE");
        Assert.Equal(1, s.Repositories);
        Assert.Single(s.Runners);
        Assert.Single(s.Jobs);
        var personal = await Collect(WithOrganization(), "octocat", "beta");
        Assert.Equal(0, personal.Organizations);
        Assert.Empty(personal.Runners);
    }

    [Fact]
    public async Task Organization_permission_failures_warn_without_erasing_personal_runners()
    {
        var s = await Collect(WithOrganization().Remove("orgs/octo-team/actions/runners?per_page=100"));
        Assert.Equal(3, s.Runners.Count);
        Assert.Contains(s.Warnings, w => w.Contains("octo-team organization runners"));
        Assert.Contains(s.Warnings, w => w.Contains("admin:org"));
    }

    [Fact]
    public async Task Failed_membership_discovery_still_uses_organization_repository_metadata()
    {
        var s = await Collect(WithOrganization().Remove("user/orgs?per_page=100"));
        Assert.Equal(1, s.Organizations);
        Assert.Equal(4, s.Runners.Count);
        Assert.NotEmpty(s.Warnings);
    }

    [Fact]
    public async Task Repeated_organization_runner_in_repository_response_is_not_counted_twice()
    {
        var api = WithOrganization();
        api.Set("repos/octo-team/one/actions/runners?per_page=100", api.Data["orgs/octo-team/actions/runners?per_page=100"].ToJsonString());
        var s = await Collect(api);
        Assert.Equal(4, s.Runners.Count);
        Assert.Equal(2, s.Summary.Available);
    }

    [Fact]
    public async Task Running_jobs_are_associated_with_the_organization_runner()
    {
        var api = WithOrganization().Set("repos/octo-team/one/actions/runs/30/jobs?filter=latest&per_page=100",
            "[{'id':31,'name':'running','status':'in_progress','runner_id':50,'runner_name':'shared-arm','labels':['self-hosted','ARM64']}]");
        var s = await Collect(api);
        Assert.Equal("organization:octo-team:50", s.Jobs.Single(j => j.Id == 31).AssignedRunnerKey);
    }

    [Fact]
    public async Task Organization_runner_ids_and_labels_are_isolated_from_personal_repositories()
    {
        var api = WithOrganization();
        api.Data["orgs/octo-team/actions/runners?per_page=100"][0]!["id"] = 2;
        var s = await Collect(api);
        Assert.Equal("repository:octocat/alpha:2", s.Jobs.Single(j => j.Id == 12).AssignedRunnerKey);
        Assert.Equal(new[] { "organization:octo-team:2" }, s.Jobs.Single(j => j.Id == 31).MatchingRunnerKeys);
    }

    // ---- bug: one physical org runner counted per repository when the org listing is denied ----
    [Fact]
    public async Task Org_runner_seen_through_two_repositories_is_counted_once_when_org_listing_is_denied()
    {
        var api = WithOrganization().Remove("orgs/octo-team/actions/runners?per_page=100");
        const string shared = "[{'id':50,'name':'shared-arm','status':'online','busy':false,'labels':[{'name':'self-hosted'},{'name':'ARM64'}]}]";
        api.Set("repos/octo-team/one/actions/runners?per_page=100", shared).Set("repos/octo-team/two/actions/runners?per_page=100", shared);
        var s = await Collect(api);
        Assert.Single(s.Runners, r => r.Name == "shared-arm");
        Assert.Equal(2, s.Summary.Available);
        foreach (var id in new[] { 31, 41 }) Assert.Single(s.Jobs.Single(j => j.Id == id).MatchingRunnerKeys);
    }

    [Fact]
    public async Task Runner_state_name_and_labels_are_normalized()
    {
        var api = Personal().Set(AlphaRunners, """
            [{'id':1,'name':'a','status':'offline','busy':true,'os':'Linux','labels':[{'name':'self-hosted'}]},
             {'id':2,'name':'b','status':'online','busy':true,'labels':[]},
             {'id':3,'name':'c','status':'online'}]
            """);
        var r = (await Collect(api)).Runners;
        Assert.Equal(RunnerState.Offline, r[0].State); // an offline runner is never busy
        Assert.Equal("Linux", r[0].Os);
        Assert.Equal("repository:octocat/alpha:1", r[0].Key);
        Assert.Equal(RunnerState.Busy, r[1].State);
        Assert.Equal(RunnerState.Available, r[2].State);
        Assert.Empty(r[2].Labels);
        Assert.Equal("octocat/alpha", r[0].Repo);
        Assert.Null(r[0].Organization);
    }

    [Fact]
    public async Task Jobs_are_ordered_oldest_first_with_id_tiebreak()
    {
        var api = Personal()
            .Set(AlphaQueued, "[{'id':10,'created_at':'2026-01-02T00:00:00Z'},{'id':20,'created_at':'2026-01-01T00:00:00Z'}]")
            .Set(AlphaRunning, "[]")
            .Set(AlphaJobs10, "[{'id':2,'status':'queued','labels':['self-hosted']},{'id':1,'status':'queued','labels':['self-hosted']}]")
            .Set("repos/octocat/alpha/actions/runs/20/jobs?filter=latest&per_page=100", "[{'id':9,'status':'queued','labels':['self-hosted']}]");
        Assert.Equal(new long[] { 9, 1, 2 }, (await Collect(api)).Jobs.Select(j => j.Id));
    }

    [Fact]
    public async Task Assignment_requires_a_unique_id_and_matching_name()
    {
        var api = Personal().Set(AlphaJobs10, """
            [{'id':31,'status':'in_progress','runner_id':2,'runner_name':'working','labels':['self-hosted']},
             {'id':32,'status':'in_progress','runner_id':2,'runner_name':'someone-else','labels':['self-hosted']},
             {'id':33,'status':'in_progress','runner_id':0,'labels':['self-hosted']},
             {'id':34,'status':'in_progress','runner_id':999,'labels':['self-hosted']}]
            """);
        var s = await Collect(api);
        Assert.Equal("repository:octocat/alpha:2", s.Jobs.Single(j => j.Id == 31).AssignedRunnerKey);
        Assert.Null(s.Jobs.Single(j => j.Id == 32).AssignedRunnerKey);
        Assert.Null(s.Jobs.Single(j => j.Id == 33).AssignedRunnerKey);
        Assert.Null(s.Jobs.Single(j => j.Id == 33).RunnerId); // 0 means unassigned
        Assert.Null(s.Jobs.Single(j => j.Id == 34).AssignedRunnerKey);
    }

    [Fact]
    public async Task Jobs_without_labels_are_not_matched_to_every_runner()
    {
        var api = Personal().Set(AlphaJobs10, "[{'id':41,'status':'queued','labels':[]}]");
        Assert.Empty((await Collect(api)).Jobs);
    }

    [Fact]
    public async Task Run_search_limit_is_reported()
    {
        var api = Personal();
        var runs = string.Join(',', Enumerable.Range(0, 1000).Select(i => $"{{'id':{100 + i}}}"));
        api.Set("repos/octocat/beta/actions/runs?status=queued&per_page=100", $"[{runs}]");
        for (var i = 0; i < 1000; i++) api.Set($"repos/octocat/beta/actions/runs/{100 + i}/jobs?filter=latest&per_page=100", "[]");
        Assert.Contains((await Collect(api)).Warnings, w => w.Contains("1,000-run"));
    }

    [Fact]
    public async Task Malformed_responses_are_hard_errors()
    {
        await Assert.ThrowsAsync<SnapshotException>(() => Collect(Personal().Set("user/repos?per_page=100", "{'not':'a list'}")));
        await Assert.ThrowsAsync<SnapshotException>(() => Collect(Personal().Set(AlphaQueued, "[{'id':'x'}]")));
    }

    [Fact]
    public async Task Failed_run_and_job_lookups_become_warnings()
    {
        var s = await Collect(Personal().Remove(AlphaJobs10));
        Assert.Contains(s.Warnings, w => w.Contains("run 10"));
        Assert.Equal(3, s.Runners.Count);
        s = await Collect(Personal().Remove(AlphaQueued));
        Assert.Contains(s.Warnings, w => w.Contains("queued workflows"));
    }

    [Fact]
    public async Task Cancellation_is_honoured()
    {
        using var cts = new CancellationTokenSource();
        cts.Cancel();
        await Assert.ThrowsAnyAsync<OperationCanceledException>(() => SnapshotCollector.CollectAsync(Personal(), "octocat", [], cts.Token));
    }
}
