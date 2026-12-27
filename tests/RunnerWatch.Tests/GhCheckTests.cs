using RunnerWatch.Core;
using RunnerWatch.Core.ViewModels;

namespace RunnerWatch.Tests;

public class GhProbeTests
{
    static string Script(string body)
    {
        var dir = Directory.CreateTempSubdirectory("ghprobe").FullName;
        var path = Path.Combine(dir, "gh");
        File.WriteAllText(path, "#!/bin/sh\n" + body + "\n");
        File.SetUnixFileMode(path, UnixFileMode.UserRead | UnixFileMode.UserWrite | UnixFileMode.UserExecute);
        return path;
    }

    [Fact]
    public async Task A_missing_gh_is_NotInstalled()
        => Assert.Equal(GhStatus.NotInstalled, await new GhCliProbe("/nonexistent/gh").CheckAsync(default));

    [SkippableOnWindows]
    public async Task A_signed_in_gh_is_Ready()
        => Assert.Equal(GhStatus.Ready, await new GhCliProbe(Script("echo gho_secret")).CheckAsync(default));

    [SkippableOnWindows]
    public async Task A_signed_out_gh_is_NotSignedIn()
        => Assert.Equal(GhStatus.NotSignedIn, await new GhCliProbe(Script("echo 'not logged in' >&2; exit 1")).CheckAsync(default));

    [SkippableOnWindows]
    public async Task A_hung_gh_is_Unknown_and_returns_promptly()
    {
        var sw = System.Diagnostics.Stopwatch.StartNew();
        Assert.Equal(GhStatus.Unknown, await new GhCliProbe(Script("sleep 5"), TimeSpan.FromMilliseconds(300)).CheckAsync(default));
        Assert.True(sw.Elapsed < TimeSpan.FromSeconds(3));
    }

    [Fact]
    public async Task The_failure_messages_say_what_to_do_next()
    {
        var missing = await Assert.ThrowsAnyAsync<GitHubException>(async () => await TokenProviders.ForSession("", program: "/nonexistent/gh").GetTokenAsync());
        Assert.Contains("was not found", missing.Message);
        Assert.Contains("cli.github.com", missing.Message);
        Assert.Contains("personal access token", missing.Message);
    }

    [SkippableOnWindows]
    public async Task The_signed_out_message_gives_the_exact_login_command_and_leaks_nothing()
    {
        var p = TokenProviders.ForSession("", program: Script("echo 'private-value' >&2; exit 1"));
        var e = await Assert.ThrowsAnyAsync<GitHubException>(async () => await p.GetTokenAsync());
        Assert.Contains("gh auth login --hostname github.com", e.Message);
        Assert.DoesNotContain("private-value", e.Message);
    }
}

public class GhHintViewModelTests
{
    sealed class FakeProbe(Func<GhStatus> result) : IGhProbe
    {
        public int Calls;
        public Task<GhStatus> CheckAsync(CancellationToken ct) { Calls++; return Task.FromResult(result()); }
    }

    static (MonitorViewModel Vm, RecordingClipboard Clip) Make(IGhProbe? probe)
    {
        var clip = new RecordingClipboard();
        var vm = new MonitorViewModel(_ => new ScriptedSource(_ => Task.FromResult(Nav.Snap([Nav.Repo()], []))), new ManualTime(), new FakeDelayer(), clipboard: clip, gh: probe);
        return (vm, clip);
    }

    [Fact]
    public async Task Nothing_is_said_until_the_check_has_run_or_when_there_is_no_probe()
    {
        var (vm, _) = Make(new FakeProbe(() => GhStatus.Ready));
        Assert.False(vm.ShowGhHint); Assert.Equal("", vm.GhHint);
        var (none, _) = Make(null);
        await none.CheckCliAsync();
        Assert.False(none.ShowGhHint);
    }

    [Theory]
    [InlineData(GhStatus.Ready, "✓ GitHub CLI is signed in. Leave the token blank to use it.", "ok")]
    [InlineData(GhStatus.NotInstalled, "⚠ GitHub CLI (gh) was not found. Install it from cli.github.com, or paste a personal access token.", "warn")]
    [InlineData(GhStatus.NotSignedIn, "⚠ GitHub CLI is not signed in. Run: gh auth login --hostname github.com — or paste a personal access token.", "warn")]
    [InlineData(GhStatus.Unknown, "⚠ Could not check GitHub CLI. You can still paste a personal access token.", "warn")]
    public async Task Each_state_has_a_clear_message_that_never_relies_on_colour(GhStatus status, string text, string kind)
    {
        var (vm, _) = Make(new FakeProbe(() => status));
        await vm.CheckCliAsync();
        Assert.True(vm.ShowGhHint);
        Assert.Equal(text, vm.GhHint);
        Assert.Equal(kind, vm.GhHintKind);
    }

    [Fact]
    public async Task Typing_a_token_changes_the_message_and_clearing_it_restores_it()
    {
        var (vm, _) = Make(new FakeProbe(() => GhStatus.NotInstalled));
        await vm.CheckCliAsync();
        vm.Token = "ghp_x";
        Assert.Equal("✓ Using the token you entered.", vm.GhHint);
        Assert.Equal("ok", vm.GhHintKind);
        vm.Token = "";
        Assert.StartsWith("⚠ GitHub CLI (gh) was not found", vm.GhHint);
    }

    [Fact]
    public async Task The_message_goes_away_once_connected()
    {
        var (vm, _) = Make(new FakeProbe(() => GhStatus.Ready));
        await vm.CheckCliAsync();
        vm.Username = "octocat";
        await vm.ConnectAsync();
        Assert.False(vm.ShowGhHint);
    }

    [Fact]
    public async Task The_login_command_can_be_copied_only_when_it_would_help()
    {
        var status = GhStatus.Ready;
        var (vm, clip) = Make(new FakeProbe(() => status));
        await vm.CheckCliAsync();
        Assert.False(vm.CopyLoginCommand.CanExecute(null));
        status = GhStatus.NotSignedIn;
        await vm.CheckCliAsync();
        Assert.True(vm.CopyLoginCommand.CanExecute(null));
        vm.CopyLoginCommand.Execute(null);
        Assert.Equal(["gh auth login --hostname github.com --web --scopes repo,read:org,admin:org"], clip.Copied);
    }

    [Fact]
    public async Task Checking_again_picks_up_a_fix_made_in_a_terminal()
    {
        var status = GhStatus.NotSignedIn;
        var probe = new FakeProbe(() => status);
        var (vm, _) = Make(probe);
        await vm.CheckCliAsync();
        status = GhStatus.Ready;
        await vm.CheckCliAsync();
        Assert.Equal("ok", vm.GhHintKind);
        Assert.Equal(2, probe.Calls);
    }

    [Fact]
    public async Task A_probe_that_throws_never_crashes_the_app()
    {
        var (vm, _) = Make(new FakeProbe(() => throw new InvalidOperationException("boom")));
        await vm.CheckCliAsync();
        Assert.Equal(GhStatus.Unknown, vm.GhState);
        Assert.StartsWith("⚠ Could not check", vm.GhHint);
        Assert.DoesNotContain("boom", vm.GhHint);
    }
}
