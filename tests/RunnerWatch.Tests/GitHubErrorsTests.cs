using RunnerWatch.Core;

namespace RunnerWatch.Tests;

public class GitHubErrorsTests
{
    [Fact]
    public void Diagnostic_errors_never_echo_secrets()
    {
        foreach (var d in new[] { "HTTP 401 token=private-value", "HTTP 403 private-value", "network private-value", "rate limit private-value" })
            Assert.DoesNotContain("private-value", GitHubErrors.Describe(d));
    }

    [Fact]
    public void Organization_role_errors_distinguish_account_permission_from_token_scopes()
    {
        var e = GitHubErrors.Describe("You must be an org admin or have the runners and runner groups fine-grained permission. HTTP 403 private-value");
        Assert.Contains("organization administrator", e);
        Assert.Contains("runner-group permission", e);
        Assert.DoesNotContain("private-value", e);
    }

    [Fact]
    public void Every_class_maps_to_a_safe_message()
    {
        Assert.Contains("Authentication failed", GitHubErrors.Describe("HTTP 401 Bad credentials"));
        Assert.Contains("Authentication failed", GitHubErrors.Describe("please run: gh auth login"));
        Assert.Contains("Authentication failed", GitHubErrors.Describe("You are not logged into any GitHub hosts"));
        Assert.Contains("rate limit", GitHubErrors.Describe("HTTP 429"));
        Assert.Contains("rate limit", GitHubErrors.Describe("API Rate Limit exceeded for user (HTTP 403)"));
        Assert.Contains("HTTP 403/404", GitHubErrors.Describe("HTTP 404 Not Found"));
        Assert.Contains("HTTP 403/404", GitHubErrors.Describe("HTTP 403 Resource not accessible"));
        Assert.Contains("network", GitHubErrors.Describe("dial tcp: lookup api.github.com"));
        Assert.Contains("network", GitHubErrors.Describe(""));
    }

    [Fact]
    public void Rate_limits_win_over_plain_forbidden()
    {
        Assert.Contains("rate limit", GitHubErrors.Describe("HTTP 403 secondary rate limit"));
    }
}
