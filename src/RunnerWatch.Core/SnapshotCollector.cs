using System.Text.Json.Nodes;
using Fetched = (System.Text.Json.Nodes.JsonNode? Value, RunnerWatch.Core.GitHubException? Error);

namespace RunnerWatch.Core;

/// <summary>
/// Collects runners and active jobs across personal and organization repositories.
/// All GitHub calls overlap (bounded by <see cref="MaxConcurrentCalls"/>), results are assembled
/// in a stable order, and a rate limit stops further requests.
/// </summary>
public static class SnapshotCollector
{
    /// <summary>Simultaneous in-flight calls: enough to hide latency, few enough for GitHub's secondary limits.</summary>
    public const int MaxConcurrentCalls = 64;

    const string RateLimitSkipped = "GitHub rate limit reached. Remaining requests were skipped.";
    const string RateLimitWarning = "GitHub rate limit reached. Remaining requests were skipped and this view is incomplete. Wait for your quota to reset and select fewer repositories.";
    static readonly string[] ActiveStatuses = ["queued", "in_progress", "waiting", "pending", "requested"];

    /// <summary>What to run to give the GitHub CLI token org-runner access.</summary>
    public const string ScopeFixCommand = "gh auth refresh -h github.com -s admin:org";

    sealed class Context(IGitHubApi api, CancellationToken ct)
    {
        /// <summary>The underlying client (to ask which scopes the token has).</summary>
        public IGitHubApi Api => api;
        readonly SemaphoreSlim _slots = new(MaxConcurrentCalls);
        /// <summary>Set once any call hits the rate limit; later calls are skipped.</summary>
        public volatile bool Limited;
        /// <summary>Cancelled as soon as the collection fails.</summary>
        public CancellationToken Ct => ct;

        /// <summary>One bounded, rate-limit-aware call.</summary>
        public async Task<JsonNode> GetAsync(string endpoint)
        {
            if (Limited) throw new GitHubException(RateLimitSkipped);
            await _slots.WaitAsync(ct).ConfigureAwait(false);
            try
            {
                // A call that queued for a slot must not go out if another hit the limit meanwhile.
                if (Limited) throw new GitHubException(RateLimitSkipped);
                return await api.GetAsync(endpoint, ct).ConfigureAwait(false);
            }
            catch (GitHubException e) when (e.Message.Contains("rate limit", StringComparison.OrdinalIgnoreCase))
            {
                Limited = true;
                throw;
            }
            finally { _slots.Release(); }
        }
    }

    // ----- the shapes passed between pipeline stages -----
    sealed record Repo(string Name, string Owner, bool SkipRuns);
    sealed record RunData(JsonNode Run, JsonArray Jobs);
    sealed record RepoData(Repo Repo, JsonArray? Runners, string? RunnersWarning, List<RunData> Runs, List<string> Warnings);
    /// <summary>Who the token is, which organizations they belong to, every repository they can see, and warnings so far.</summary>
    sealed record Account(string Login, SortedDictionary<string, string> Organizations, List<JsonNode> Accessible, List<string> Warnings);
    /// <summary>The repositories to poll, and the (unfiltered) list the picker may offer.</summary>
    sealed record Plan(List<Repo> Repos, List<string> Available);
    /// <summary>Raw results of the network wave: organization runner listings (with any error) and per-repository data.</summary>
    sealed record Inventory(List<string> OrgNames, Fetched[] OrgResults, RepoData[] Repos);

    /// <summary>Collects runners and active jobs for the account. Throws <see cref="SnapshotException"/> for problems that make the whole result meaningless; partial problems become warnings.</summary>
    public static async Task<Snapshot> CollectAsync(IGitHubApi api, string username, IReadOnlyList<string> filter, CancellationToken ct = default)
    {
        using var cancelOnFailure = CancellationTokenSource.CreateLinkedTokenSource(ct);
        var ctx = new Context(api, cancelOnFailure.Token);
        try { return await RunAsync(ctx, username, filter).ConfigureAwait(false); }
        catch { cancelOnFailure.Cancel(); throw; }
    }

    // The run is a pipeline: who am I and what can I see -> which repositories to watch ->
    // fetch everything in one concurrent wave -> build runners -> build jobs -> assemble.
    static async Task<Snapshot> RunAsync(Context ctx, string username, IReadOnlyList<string> filter)
    {
        var account = await LoadAccountAsync(ctx, username, filter).ConfigureAwait(false);
        var plan = PlanRepositories(account, filter);
        var inventory = await FetchInventoryAsync(ctx, account, plan).ConfigureAwait(false);

        var warnings = account.Warnings;
        var runners = BuildRunners(ctx, account.Login, inventory, warnings);
        var jobs = BuildJobs(inventory.Repos, runners, warnings);
        return Assemble(ctx, account, plan, runners, jobs, CollapseRateLimits(ctx, warnings));
    }

    /// <summary>Verifies the account and reads its organizations and repositories (three independent calls, one round trip).</summary>
    static async Task<Account> LoadAccountAsync(Context ctx, string username, IReadOnlyList<string> filter)
    {
        var userTask = Try(ctx.GetAsync("user"));
        var orgsTask = filter.Count == 0 ? Try(ctx.GetAsync("user/orgs?per_page=100")) : null; // a filter names its own repositories
        var reposTask = Try(ctx.GetAsync("user/repos?per_page=100"));
        var (user, userError) = await userTask.ConfigureAwait(false);
        var (orgs, orgsError) = orgsTask is null ? (null, null) : await orgsTask.ConfigureAwait(false);
        var (repoList, repoError) = await reposTask.ConfigureAwait(false);
        if (userError is not null) throw userError;

        var login = Str(user, "login") ?? throw new SnapshotException("GitHub did not return an account.");
        if (!login.Equals(username, StringComparison.OrdinalIgnoreCase))
            throw new SnapshotException("The authenticated account does not match your username. Switch gh accounts or supply that account's token.");

        var warnings = new List<string>();
        var organizations = new SortedDictionary<string, string>(StringComparer.Ordinal);
        if (orgsError is not null)
            warnings.Add($"Organization discovery: {orgsError.Message} CLI/OAuth membership discovery needs read:org. Organizations will still be discovered from accessible repository owners.");
        else if (orgs is not null)
            foreach (var org in orgs as JsonArray ?? throw new SnapshotException("Invalid organizations response."))
            {
                var name = Str(org, "login") ?? throw new SnapshotException("Invalid organization name.");
                organizations[name.ToLowerInvariant()] = name;
            }

        if (repoError is not null) throw repoError;
        var accessible = (repoList as JsonArray ?? throw new SnapshotException("Invalid repositories response.")).OfType<JsonNode>().ToList();
        return new Account(login, organizations, accessible, warnings);
    }

    /// <summary>Chooses the repositories to poll (honouring the filter) and the list the picker may offer.</summary>
    static Plan PlanRepositories(Account account, IReadOnlyList<string> filter)
    {
        var login = account.Login;
        string Qualified(string name) => name.Contains('/') ? name : $"{login}/{name}";
        bool Named(JsonNode r, string wanted) => string.Equals(Str(r, "full_name"), Qualified(wanted), StringComparison.OrdinalIgnoreCase);

        // Mine, or owned by an organization I belong to.
        var eligible = account.Accessible.Where(r => Str(r, "type", "owner") == "Organization" || IsMineOrMemberOrg(r, login, account.Organizations)).ToList();
        // What the user may choose from, whatever the current filter: repositories that can actually run workflows.
        var available = eligible.Where(r => !IsInactive(r)).Select(r => Str(r, "full_name")).OfType<string>().Order(StringComparer.OrdinalIgnoreCase).ToList();
        var selected = eligible.Where(r => filter.Count == 0 || filter.Any(f => Named(r, f))).ToList();

        foreach (var name in filter.Where(f => !selected.Any(r => Named(r, f))))
            throw new SnapshotException($"Repository {name} was not found among your accessible personal or organization repositories. Check the name and token access.");

        var repos = selected.Select(r => ToRepo(r, login, account.Organizations)).ToList();
        repos.Sort((a, b) => string.CompareOrdinal(a.Name, b.Name));
        return new Plan(repos, available);
    }

    static bool IsMineOrMemberOrg(JsonNode repo, string login, SortedDictionary<string, string> organizations) =>
        Str(repo, "login", "owner") is { } owner && (owner.Equals(login, StringComparison.OrdinalIgnoreCase) || organizations.ContainsKey(owner.ToLowerInvariant()));

    /// <summary>Archived or disabled repositories cannot run workflows, so their run and job calls are skipped.</summary>
    static bool IsInactive(JsonNode repo) => Flag(repo, "archived") || Flag(repo, "disabled");

    /// <summary>Reads a repository, remembering its owner as an organization when it is not the user (so org runners get fetched).</summary>
    static Repo ToRepo(JsonNode r, string login, SortedDictionary<string, string> organizations)
    {
        var owner = Str(r, "login", "owner") ?? throw new SnapshotException("Invalid repository owner.");
        if (!owner.Equals(login, StringComparison.OrdinalIgnoreCase)) organizations[owner.ToLowerInvariant()] = owner;
        var name = Str(r, "full_name") ?? throw new SnapshotException("Invalid repository name.");
        return new Repo(name, owner, IsInactive(r));
    }

    /// <summary>One concurrent wave for everything that needs the network: every organization's runners and every repository.</summary>
    static async Task<Inventory> FetchInventoryAsync(Context ctx, Account account, Plan plan)
    {
        var orgNames = account.Organizations.Values.ToList();
        var orgTasks = orgNames.Select(o => Try(ctx.GetAsync($"orgs/{o}/actions/runners?per_page=100"))).ToList();
        var repoTasks = plan.Repos.Select(r => FetchRepoAsync(ctx, r)).ToList();
        var repos = await Task.WhenAll(repoTasks).ConfigureAwait(false);
        var orgs = await Task.WhenAll(orgTasks).ConfigureAwait(false);
        return new Inventory(orgNames, orgs, repos);
    }

    /// <summary>
    /// Organization runners first, then repository runners (a runner both an organization and a repository list
    /// is counted once). All inventory is loaded before any job is matched so shared pools match every repository.
    /// </summary>
    static List<Runner> BuildRunners(Context ctx, string login, Inventory inventory, List<string> warnings)
    {
        var runners = new List<Runner>();
        AddOrganizationRunners(ctx, inventory, runners, warnings);
        foreach (var data in inventory.Repos)
        {
            if (data.RunnersWarning is not null) { warnings.Add(data.RunnersWarning); continue; }
            foreach (var node in data.Runners!) AddRepositoryRunner(node!, data.Repo, login, runners);
        }
        return runners;
    }

    static void AddOrganizationRunners(Context ctx, Inventory inventory, List<Runner> runners, List<string> warnings)
    {
        // A token known to lack every scope that grants org-runner access is the cause of a 403, so say so exactly.
        var scopes = (ctx.Api as IScopeReporter)?.TokenScopes;
        var lacksScope = scopes is not null && !scopes.Contains("admin:org") && !scopes.Contains("manage_runners:org");
        var hiddenByScope = new List<string>();

        for (var i = 0; i < inventory.OrgNames.Count; i++)
        {
            var org = inventory.OrgNames[i];
            var (value, error) = inventory.OrgResults[i];
            if (error is null)
                foreach (var runner in value as JsonArray ?? throw new SnapshotException("Invalid organization runners response."))
                    runners.Add(NormalizeRunner(runner!, RunnerScope.Organization, org));
            else if (lacksScope && error.Message.Contains("HTTP 403")) hiddenByScope.Add(org);
            else warnings.Add($"{org} organization runners: {error.Message} Organization inventory needs the appropriate administrator/runner role, plus admin:org for CLI/OAuth/classic tokens or Self-hosted runners: read on an organization-owned fine-grained token. Authorize organization SSO if required.");
        }

        if (hiddenByScope.Count > 0)
            warnings.Add($"Organization runners for {string.Join(", ", hiddenByScope.Order(StringComparer.OrdinalIgnoreCase))} are hidden: your token lacks the admin:org scope. Run: {ScopeFixCommand} — then Disconnect and Connect again.");
    }

    static void AddRepositoryRunner(JsonNode node, Repo repo, string login, List<Runner> runners)
    {
        var runner = NormalizeRunner(node, RunnerScope.Repository, repo.Name);
        bool Same(Runner known) => known.Id == runner.Id && known.Name == runner.Name;
        if (runners.Any(k => k.Organization is { } o && o.Equals(repo.Owner, StringComparison.OrdinalIgnoreCase) && Same(k))) return;

        // The same runner listed by two repositories of one organization is an organization pool whose
        // own listing was denied: count it once, as an organization runner.
        var twin = repo.Owner.Equals(login, StringComparison.OrdinalIgnoreCase) ? -1
            : runners.FindIndex(k => k.Repo is { } r && r != repo.Name && r.Split('/')[0].Equals(repo.Owner, StringComparison.OrdinalIgnoreCase) && Same(k));
        if (twin >= 0) runners[twin] = NormalizeRunner(node, RunnerScope.Organization, repo.Owner);
        else runners.Add(runner);
    }

    /// <summary>Active jobs of every repository, each matched against the runners that could take it.</summary>
    static List<Job> BuildJobs(RepoData[] repos, List<Runner> runners, List<string> warnings)
    {
        var jobs = new List<Job>();
        foreach (var data in repos)
        {
            warnings.AddRange(data.Warnings);
            var pool = runners.Where(r => string.Equals(r.Repo, data.Repo.Name, StringComparison.OrdinalIgnoreCase)
                || (r.Organization is { } o && o.Equals(data.Repo.Owner, StringComparison.OrdinalIgnoreCase))).ToList();
            var seen = new HashSet<long>();
            foreach (var run in data.Runs)
                foreach (var job in run.Jobs)
                    if (ToJob(job!, run.Run, data.Repo.Name, pool) is { } converted && seen.Add(converted.Id)) jobs.Add(converted);
        }
        return jobs.OrderBy(j => j.CreatedAt, StringComparer.Ordinal).ThenBy(j => j.Id).ToList();
    }

    /// <summary>
    /// Turns an API job into a <see cref="Job"/>, or null if it is finished or could never run on self-hosted
    /// infrastructure. Queued jobs list the runners whose labels would match; they are matches, not assignments.
    /// </summary>
    static Job? ToJob(JsonNode job, JsonNode run, string repoName, List<Runner> pool)
    {
        var status = Str(job, "status") ?? "";
        if (!ActiveStatuses.Contains(status)) return null;

        var labels = (job["labels"] as JsonArray)?.Select(l => l is JsonValue v && v.TryGetValue(out string? s) ? s : null).OfType<string>().ToList() ?? [];
        var assigned = Num(job, "runner_id") is { } rid && rid != 0 ? rid : (long?)null;
        var runnerName = Str(job, "runner_name");
        var matching = pool.Where(r => labels.Count > 0 && labels.All(l => r.Labels.Any(x => x.Equals(l, StringComparison.OrdinalIgnoreCase)))).Select(r => r.Key).ToList();
        var assignedRunners = pool.Where(r => assigned is { } a && r.Id == a && (runnerName is null || r.Name == runnerName)).ToList();
        var assignedKey = assignedRunners.Count == 1 ? assignedRunners[0].Key : null; // never guess when IDs clash between scopes

        var selfHosted = labels.Any(l => l.Equals("self-hosted", StringComparison.OrdinalIgnoreCase));
        if (assignedRunners.Count == 0 && matching.Count == 0 && !selfHosted) return null; // a GitHub-hosted job
        var id = Num(job, "id") ?? throw new SnapshotException("Invalid job ID.");
        return new Job(id, Str(job, "name"), repoName, Str(run, "name"), Str(run, "head_branch"), Num(run, "run_number"),
            Str(run, "created_at"), status, assigned, runnerName, labels, matching, assignedKey, $"https://github.com/{repoName}/actions",
            Str(job, "created_at"), Str(job, "started_at"), Num(run, "id"));
    }

    /// <summary>After a rate limit, many calls fail with the same complaint: show one explanation instead.</summary>
    static List<string> CollapseRateLimits(Context ctx, List<string> warnings)
    {
        if (!ctx.Limited) return warnings;
        var collapsed = new List<string>();
        foreach (var w in warnings)
        {
            if (!w.Contains("rate limit", StringComparison.OrdinalIgnoreCase)) collapsed.Add(w);
            else if (!collapsed.Contains(RateLimitWarning)) collapsed.Add(RateLimitWarning); // first one marks the spot
        }
        return collapsed;
    }

    static Snapshot Assemble(Context ctx, Account account, Plan plan, List<Runner> runners, List<Job> jobs, List<string> warnings)
    {
        var running = jobs.Count(j => j.IsRunning);
        int Count(RunnerState s) => runners.Count(r => r.State == s);
        return new Snapshot(account.Login, plan.Repos.Count, account.Organizations.Count,
            new Summary(Count(RunnerState.Available), Count(RunnerState.Busy), Count(RunnerState.Offline), jobs.Count - running, running),
            runners, jobs, warnings, plan.Available);
    }

    /// <summary>One repository: its runners, and the jobs of its queued and in-progress runs.</summary>
    static async Task<RepoData> FetchRepoAsync(Context ctx, Repo repo)
    {
        var name = repo.Name;
        // Runner inventory and both run lists are independent: overlap them.
        var runnersTask = Try(ctx.GetAsync($"repos/{name}/actions/runners?per_page=100"));
        var runLists = repo.SkipRuns ? [] : new[] { "queued", "in_progress" }
            .Select(status => (Status: status, Fetch: Try(ctx.GetAsync($"repos/{name}/actions/runs?status={status}&per_page=100")))).ToList();

        var (runnersValue, runnersError) = await runnersTask.ConfigureAwait(false);
        var runners = runnersError is null ? runnersValue as JsonArray ?? throw new SnapshotException("Invalid runners response.") : null;

        var warnings = new List<string>();
        var runs = await MergeRunsAsync(name, runLists, warnings).ConfigureAwait(false);
        var collected = await FetchJobsAsync(ctx, name, runs, warnings).ConfigureAwait(false);
        return new RepoData(repo, runners, runnersError is null ? null : $"{name} runners: {runnersError.Message}", collected, warnings);
    }

    /// <summary>Combines the queued and in-progress run lists, dropping a run that appears in both; failures become warnings.</summary>
    static async Task<List<JsonNode>> MergeRunsAsync(string repo, List<(string Status, Task<Fetched> Fetch)> lists, List<string> warnings)
    {
        var runs = new List<JsonNode>();
        var seen = new HashSet<long>();
        foreach (var (status, fetch) in lists)
        {
            var (value, error) = await fetch.ConfigureAwait(false);
            if (error is not null) { warnings.Add($"{repo} {status} workflows: {error.Message}"); continue; }
            var list = value as JsonArray ?? throw new SnapshotException("Invalid workflow runs response.");
            // GitHub caps status-filtered run searches at 1,000 results.
            if (list.Count >= 1000) warnings.Add($"{repo}: GitHub's 1,000-run search limit was reached; this view may be incomplete.");
            foreach (var run in list)
                if (seen.Add(Num(run, "id") ?? throw new SnapshotException("Invalid workflow run ID."))) runs.Add(run!);
        }
        return runs;
    }

    /// <summary>The jobs of each run, fetched concurrently; a run whose jobs cannot be read becomes a warning.</summary>
    static async Task<List<RunData>> FetchJobsAsync(Context ctx, string repo, List<JsonNode> runs, List<string> warnings)
    {
        var results = await Task.WhenAll(runs.Select(r => Try(ctx.GetAsync($"repos/{repo}/actions/runs/{Num(r, "id")}/jobs?filter=latest&per_page=100")))).ConfigureAwait(false);
        var collected = new List<RunData>();
        for (var i = 0; i < runs.Count; i++)
        {
            var (value, error) = results[i];
            if (error is not null) warnings.Add($"{repo} run {Num(runs[i], "id")}: {error.Message}");
            else collected.Add(new RunData(runs[i], value as JsonArray ?? throw new SnapshotException("Invalid jobs response.")));
        }
        return collected;
    }

    static Runner NormalizeRunner(JsonNode runner, RunnerScope scope, string owner)
    {
        var state = Str(runner, "status") != "online" ? RunnerState.Offline
            : runner["busy"] is JsonValue b && b.TryGetValue(out bool busy) && busy ? RunnerState.Busy
            : RunnerState.Available;
        var labels = (runner["labels"] as JsonArray)?.Select(l => Str(l, "name")).OfType<string>().ToList() ?? [];
        var id = Num(runner, "id");
        var key = $"{(scope == RunnerScope.Organization ? "organization" : "repository")}:{owner.ToLowerInvariant()}:{(id?.ToString() ?? "null")}";
        return new Runner(key, id ?? 0, Str(runner, "name") ?? "", Str(runner, "os"), state, labels, scope,
            scope == RunnerScope.Organization ? owner : null, scope == RunnerScope.Repository ? owner : null);
    }

    /// <summary>Awaits a call, turning a GitHub failure into a value so one bad repository cannot sink the whole refresh.</summary>
    static async Task<Fetched> Try(Task<JsonNode> task)
    {
        try { return (await task.ConfigureAwait(false), null); }
        catch (GitHubException e) { return (null, e); }
    }

    static string? Str(JsonNode? node, string key, string? parent = null)
    {
        var target = parent is null ? node : node?[parent];
        return target is JsonObject o && o[key] is JsonValue v && v.TryGetValue(out string? s) ? s : null;
    }

    /// <summary>A JSON boolean that is true; anything else (missing, null, not a boolean) counts as false.</summary>
    static bool Flag(JsonNode? node, string key) =>
        node is JsonObject o && o[key] is JsonValue v && v.TryGetValue(out bool b) && b;

    static long? Num(JsonNode? node, string key)
    {
        if (node is not JsonObject o || o[key] is not JsonValue v) return null;
        if (v.TryGetValue(out long n)) return n;
        return v.TryGetValue(out int i) ? i : null;
    }
}
