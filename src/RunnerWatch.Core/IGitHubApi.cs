using System.Text.Json.Nodes;

namespace RunnerWatch.Core;

/// <summary>
/// Read-only GitHub REST access. Paginated list endpoints return one flat array of items;
/// <c>user</c> returns the object. Failures throw <see cref="GitHubException"/> with a safe message.
/// </summary>
public interface IGitHubApi
{
    Task<JsonNode> GetAsync(string endpoint, CancellationToken ct = default);
}

/// <summary>An API client that can say which OAuth scopes its token has (null when GitHub does not say, as with fine-grained tokens).</summary>
public interface IScopeReporter
{
    IReadOnlyCollection<string>? TokenScopes { get; }
}

/// <summary>GitHub's own figures for the hourly quota, as last reported in a response.</summary>
public sealed record QuotaInfo(int Remaining, int Limit, DateTimeOffset ResetsAt);

/// <summary>How many requests were sent, and how many of those GitHub counted against the hourly quota (304 replies are free).</summary>
public readonly record struct RequestUsage(int Requests, int Billed);
