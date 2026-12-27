using System.ComponentModel;
using System.Diagnostics;

namespace RunnerWatch.Core;

/// <summary>What the GitHub CLI check found, without ever exposing the token itself.</summary>
public enum GhStatus { Ready, NotInstalled, NotSignedIn, Unknown }

/// <summary>Raised when the GitHub CLI cannot supply a token; <see cref="Status"/> says why.</summary>
public sealed class GhUnavailableException(GhStatus status, string message) : GitHubException(message)
{
    /// <summary>Why the CLI could not supply a token.</summary>
    public GhStatus Status { get; } = status;
}

/// <summary>Checks whether the GitHub CLI is usable, without exposing its token.</summary>
public interface IGhProbe
{
    Task<GhStatus> CheckAsync(CancellationToken ct);
}

/// <summary>Asks the local GitHub CLI whether it is installed and signed in. No network; the token is discarded.</summary>
public sealed class GhCliProbe(string program = "gh", TimeSpan? timeout = null) : IGhProbe
{
    /// <inheritdoc />
    public async Task<GhStatus> CheckAsync(CancellationToken ct)
    {
        try { await new GhCliTokenProvider(program, timeout).GetTokenAsync(ct).ConfigureAwait(false); return GhStatus.Ready; }
        catch (GhUnavailableException e) { return e.Status; }
        catch (GitHubException) { return GhStatus.Unknown; }
    }
}

/// <summary>Supplies the GitHub token for a session.</summary>
public interface ITokenProvider
{
    ValueTask<string> GetTokenAsync(CancellationToken ct = default);
}

/// <summary>Uses a token the user typed.</summary>
public sealed class StaticTokenProvider(string token) : ITokenProvider
{
    /// <inheritdoc />
    public ValueTask<string> GetTokenAsync(CancellationToken ct = default) => ValueTask.FromResult(token);
}

/// <summary>
/// Reads the user's own GitHub CLI session once (<c>gh auth token</c>) and keeps it in memory only.
/// Diagnostics from the CLI are never surfaced: they may contain account details.
/// </summary>
public sealed class GhCliTokenProvider(string program = "gh", TimeSpan? timeout = null) : ITokenProvider
{
    readonly TimeSpan _timeout = timeout ?? TimeSpan.FromSeconds(10);
    readonly SemaphoreSlim _gate = new(1, 1);
    string? _token;

    const string AuthMessage = "GitHub CLI is not signed in. Run gh auth login --hostname github.com, then click Connect again — or paste a personal access token instead.";

    /// <inheritdoc />
    public async ValueTask<string> GetTokenAsync(CancellationToken ct = default)
    {
        if (_token is not null) return _token;
        await _gate.WaitAsync(ct).ConfigureAwait(false);
        try { return _token ??= await ReadAsync(ct).ConfigureAwait(false); }
        finally { _gate.Release(); }
    }

    /// <summary>Runs <c>gh auth token</c> and returns its output; the token is held in memory only, and the CLI's own diagnostics are never shown.</summary>
    async Task<string> ReadAsync(CancellationToken ct)
    {
        using var process = StartCli();
        process.StandardInput.Close();
        var stdout = process.StandardOutput.ReadToEndAsync(ct);
        var stderr = process.StandardError.ReadToEndAsync(ct);
        await WaitForExitAsync(process, stdout, stderr, ct).ConfigureAwait(false);

        var token = (await stdout.ConfigureAwait(false)).Trim();
        await stderr.ConfigureAwait(false);
        if (process.ExitCode != 0 || token.Length == 0) throw new GhUnavailableException(GhStatus.NotSignedIn, AuthMessage);
        return token;
    }

    Process StartCli()
    {
        var info = new ProcessStartInfo(program)
        {
            RedirectStandardOutput = true, RedirectStandardError = true, RedirectStandardInput = true,
            UseShellExecute = false, CreateNoWindow = true,
        };
        foreach (var a in new[] { "auth", "token", "--hostname", "github.com" }) info.ArgumentList.Add(a);
        info.Environment["GH_PROMPT_DISABLED"] = "1"; // never wait for a question we cannot answer
        info.Environment["GH_HOST"] = "github.com";

        try { return Process.Start(info)!; }
        catch (Exception e) when (e is Win32Exception or FileNotFoundException or InvalidOperationException)
        { throw new GhUnavailableException(GhStatus.NotInstalled, "GitHub CLI (gh) was not found. Install it from https://cli.github.com, or paste a personal access token instead."); }
    }

    /// <summary>Waits for the CLI to finish, killing it (and its children) if it hangs past the timeout.</summary>
    async Task WaitForExitAsync(Process process, Task stdout, Task stderr, CancellationToken ct)
    {
        using var limit = CancellationTokenSource.CreateLinkedTokenSource(ct);
        limit.CancelAfter(_timeout);
        try { await process.WaitForExitAsync(limit.Token).ConfigureAwait(false); }
        catch (OperationCanceledException) when (!ct.IsCancellationRequested)
        {
            try { process.Kill(entireProcessTree: true); } catch { /* already gone */ }
            // Do not await the readers: a grandchild may still hold the pipes open.
            _ = stdout.ContinueWith(static t => _ = t.Exception, TaskScheduler.Default);
            _ = stderr.ContinueWith(static t => _ = t.Exception, TaskScheduler.Default);
            throw new GitHubException("GitHub CLI timed out. Check your connection.");
        }
    }
}

/// <summary>Chooses where the session's token comes from.</summary>
public static class TokenProviders
{
    /// <summary>An explicit token wins; otherwise the user's existing GitHub CLI login is used.</summary>
    public static ITokenProvider ForSession(string token, string program = "gh", TimeSpan? timeout = null) =>
        token.Length > 0 ? new StaticTokenProvider(token) : new GhCliTokenProvider(program, timeout);
}
