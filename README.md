# Runner Watch — GitHub Actions Monitor

A cross-platform desktop app (C# / [Avalonia](https://avaloniaui.net/)) for one job: monitoring
self-hosted GitHub Actions runners and their running/queued jobs across personal and organization
repositories.

- Available, busy, and offline repository runners and shared organization pools.
- Running and queued job cards that open the exact job on GitHub (its live log), with right-click
  entries for the run, the repository's Actions page, and copying the link. Runner names open the
  runner's settings page. `Ctrl+R` / `F5` refresh.
- Search the queue (name, repo, workflow, branch, runner), filter by Running / Queued / Unmatched,
  and group by repository or runner. Jobs with no matching runner are shown in red.
- Remembers your username, repository filter, filter/grouping choices and window size between
  launches (`%APPDATA%\RunnerWatch\settings.json`, or `~/.config/RunnerWatch/settings.json`).
  **The token is never saved.** "Forget saved details" deletes the file.
- **Display & accessibility** (button at the top right): Light, Dark, High contrast, or follow the
  system theme; text size from 85% to 200% (`Ctrl`+`+` / `Ctrl`+`-` / `Ctrl`+`0`); comfortable or
  compact density. Choices are remembered. Every theme's text colours are tested against WCAG
  contrast (4.5:1, and 7:1 for High contrast). Status is never colour alone: runner states are
  words, and jobs needing attention carry a ⚠ marker and a spoken "Needs attention". All inputs
  and cards have accessible names for screen readers.
- **More accessibility:** *Pause updates* (Ctrl+P) stops automatic refreshing so nothing changes under
  you or your screen reader (it is never saved, so the app cannot start frozen); *Bold text*; a thick
  keyboard focus ring in each theme's focus colour; shortcuts Ctrl+F (search), Ctrl+P (pause),
  Ctrl+D (display panel) and Esc (close it).
- **Your GitHub quota, on screen:** a line under the status shows how many API calls are left and when
  they reset (with a ⚠ below 10%). With nothing left, the app waits for the reset instead of retrying.
- **First-run check:** before you connect, the app looks (locally, no network) for the GitHub CLI and
  tells you whether it is missing or signed out, with a button to copy the exact login command.
- **Repository picker:** *Choose repositories* lists everything you can monitor; tick what you want and
  *Apply and refresh*. Fewer repositories means far fewer requests.
- **Quota-friendly polling:** repeat requests are conditional (GitHub does not count "not modified"
  replies against your hourly quota), the refresh interval grows with the number of calls a refresh
  makes (about 129 calls ≈ every 16s), and heavy use of the hourly quota slows polling to every
  5 minutes. Repeated rate limits back off 1, 2, 4, 8, then 10 minutes.
- How long each job has waited ("queued 12 min ago") or run, with jobs queued over 10 minutes
  highlighted.
- Queued jobs beneath each runner matching all requested labels within its scope.
- Five-second auto refresh with no overlapping requests, stale-data notices, partial-access
  warnings, and rate-limit backoff.
- Your own GitHub CLI login, or a token typed into the app. **No credentials are included in the
  source or build.**

## Run

Install the [.NET 8 SDK](https://dotnet.microsoft.com/download) and, for CLI login,
[GitHub CLI 2.49+](https://cli.github.com/).

```sh
dotnet run --project src/RunnerWatch.App
```

Publish a standalone build with `dotnet publish src/RunnerWatch.App -c Release -r <rid> --self-contained`
(for example `win-x64`, `linux-x64`, `osx-arm64`).

Time a real collection without opening the window:

```sh
dotnet run -c Release --project src/RunnerWatch.App -- --probe <username> 5
```

## Connect your account

### Option A: GitHub CLI login

```sh
gh auth login --hostname github.com --web --scopes repo,read:org,admin:org
gh auth status --hostname github.com
```

In the app: enter your **GitHub username**, leave **Personal token** empty, optionally enter
repository names (`my-api, my-org/my-website`; bare names are your personal account, `owner/repo`
for organizations; blank means everything accessible), and click **Connect account**.

The app reads your CLI token once with `gh auth token` and keeps it in memory only. It verifies the
authenticated username before loading repositories; to switch accounts, disconnect, run
`gh auth switch --hostname github.com --user YOUR_USERNAME`, and reconnect. Disconnecting does not
log out `gh` (`gh auth logout --hostname github.com` does).

**An organization has runners but none appear?** Enter your *personal* username, not the
organization's. Organization runners are discovered through your memberships and accessible
repository owners. An existing login may need more scopes:

```sh
gh auth refresh --hostname github.com --scopes repo,read:org,admin:org
```

GitHub's organization runner API needs organization administrator or runner/runner-group access;
scopes cannot grant a role. Missing access produces a named organization warning, never a silent
zero. See [organization runner permissions](https://docs.github.com/en/rest/actions/self-hosted-runners#list-self-hosted-runners-for-an-organization).

### Option B: your own token

Create a [fine-grained personal access token](https://github.com/settings/personal-access-tokens/new)
(resource owner: your account for personal runners, or the organization for its shared runners):

| Repository permission | Access | Purpose |
| --- | --- | --- |
| Actions | Read-only | Read workflow runs and jobs |
| Administration | Read-only | List repository self-hosted runners |
| Metadata | Read-only (automatic) | Discover accessible repositories |

Organization-owned tokens also need **Self-hosted runners: Read-only**; select at least one
organization repository so the organization can be discovered (GitHub returns no memberships for
fine-grained tokens). Classic tokens and OAuth logins need `repo` (and `admin:org` for organization
runners). The app only ever issues GET requests.

## Credential handling

The token is cleared from the form on connect, held in memory for the session, sent only as an
`Authorization` header to `api.github.com` (never in a URL, never to another host, including
pagination links), and never written to disk, logs, or error messages. Disconnect discards the
session. Memory-only handling is not cryptographic zeroization.

## What the queue means

GitHub assigns a runner when a job starts; queued jobs have a pool of **runner candidates**, not a
guaranteed runner. All requested labels must match, case-insensitively. A job matches
repository-level runners only within that repository, plus shared runners of the repository's
organization. Offline/busy runners can match; their state is shown separately. Organization
runner-group and workflow restrictions are not evaluated, so a label match is not a scheduling
guarantee. Running jobs show their actual assigned runner; runner identities include their scope so
unrelated runners with the same numeric ID are never confused.

Queued/in-progress workflow runs and their latest-attempt jobs are read. Completed and
GitHub-hosted jobs are excluded; a job counts as self-hosted when it requests `self-hosted`, matches
a visible runner's labels, or is assigned to one. Archived repositories are not polled for runs.
Enterprise-owned pools and enterprise hosts are out of scope. Cards sort by workflow creation time,
then job ID.

## Refresh and API limits

All requests overlap over one pooled HTTP/2 connection (at most 64 in flight), so a 43-repository
account with an organization collects in about 2.5 s cold and 1.4 s warm. The organization and
repository lists are cached for 60 s. A refresh costs one request each for identity, memberships and
the repository list, one per organization runner pool, three per repository (runners, queued runs,
in-progress runs), and one per active workflow run's jobs; pagination adds more. Five-second polling
can exhaust a 5,000-request hourly quota with many repositories, so select only what you need and
disconnect when finished.

The cadence includes request time, but there is always at least a one-second gap. On a rate limit
the app stops issuing requests, marks the result, and waits 60 seconds. Network/authentication
failures keep the last snapshot visible and marked stale. Repository-specific failures raise an
incomplete-data warning; an access-denied result is never proof of an empty queue. GitHub caps
status-filtered run searches at 1,000 (a warning is shown); each response budget is 16 MiB, each
request 20 s, each refresh 2 minutes.

## Development and tests

```sh
dotnet test
```

Tests use fictional accounts, make no GitHub requests, and need no credentials. They cover
validation, account/ownership checks, runner states, label matching and isolation, organization
discovery and permission failures, shared-pool deduplication, pagination and host pinning,
credential-safe errors, caching, the polling ViewModel (cadence, backoff, stale data, disconnect
races), headless rendering of the real window, and **performance budgets** (30 repositories at
200 ms latency and 100 repositories at 100 ms must each collect in under 3 s, with bounded
concurrency).

```text
src/RunnerWatch.Core/    models, validation, HTTP client, collector, cache, ViewModel (no UI dependency)
src/RunnerWatch.App/     Avalonia views
tests/RunnerWatch.Tests/ xUnit tests
```

## Licensing

Source and tests are [MIT licensed](LICENSE). See [THIRD_PARTY_NOTICES.md](THIRD_PARTY_NOTICES.md).
GitHub CLI is separately installed ([MIT](https://github.com/cli/cli/blob/trunk/LICENSE)) and not
bundled.

## Version and icon

`RunnerWatch.App --version` prints the version.

The app icon is generated by `python3 tools/make-icon.py` (no dependencies).

## Troubleshooting

**Organization runners are missing (for example "2 offline" but your org's idle runners do not appear).**
GitHub only lists organization-level runners to a token with the `admin:org` scope (or an equivalent
fine-grained permission). If your GitHub CLI login lacks it, the app says so in the warning bar and offers
a *Copy fix command* button. Run `gh auth refresh -h github.com -s admin:org`, approve in the browser,
then Disconnect and Connect again. Repository-level runners are unaffected.
