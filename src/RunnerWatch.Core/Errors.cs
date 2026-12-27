namespace RunnerWatch.Core;

/// <summary>A failure whose message is safe to show: it never contains credentials or raw diagnostics.</summary>
public class GitHubException(string message) : Exception(message);

/// <summary>A failure that makes the whole snapshot meaningless (wrong account, bad shape, unknown repository).</summary>
public sealed class SnapshotException(string message) : GitHubException(message);

/// <summary>The form input was not acceptable; the message is safe to show.</summary>
public sealed class ValidationException(string message) : Exception(message);

/// <summary>Turns raw failure diagnostics into safe, actionable messages. Tokens and response bodies are never echoed.</summary>
public static class GitHubErrors
{
    /// <summary>
    /// Maps raw diagnostics to a fixed, actionable message. The diagnostic is only inspected,
    /// never echoed: it may contain authentication or account details.
    /// </summary>
    public static string Describe(string diagnostic)
    {
        var lower = diagnostic.ToLowerInvariant();
        if (diagnostic.Contains("HTTP 401") || diagnostic.Contains("not logged") || diagnostic.Contains("gh auth login"))
            return "Authentication failed. Run gh auth login --hostname github.com or enter your own valid token.";
        if (diagnostic.Contains("HTTP 429") || lower.Contains("rate limit"))
            return "GitHub rate limit reached. Pause monitoring, wait for your quota to reset, and select fewer repositories.";
        if (diagnostic.Contains("org admin") || diagnostic.Contains("runners and runner groups"))
            return "GitHub denied organization runner access (HTTP 403). Your account needs organization administrator access or the required runner-group permission. Token scopes alone cannot grant an organization role. Also check admin:org for CLI/classic tokens, or Self-hosted runners: read on an organization-owned fine-grained token.";
        if (diagnostic.Contains("HTTP 403") || diagnostic.Contains("HTTP 404"))
            return "GitHub denied access (HTTP 403/404). Repository runners need Administration: read; organization runners need Self-hosted runners: read (admin:org for CLI/classic tokens); jobs need Actions: read. Check organization approval and SSO.";
        return "GitHub request failed. Check your network connection and try again.";
    }
}
