using RunnerWatch.Core;

namespace RunnerWatch.Tests;

public class ConnectionRequestTests
{
    [Fact]
    public void Validates_inputs_before_calling_anything()
    {
        Assert.Throws<ValidationException>(() => ConnectionRequest.Parse("../bad", null, null));
        Assert.Throws<ValidationException>(() => ConnectionRequest.Parse("octocat", null, "../secrets"));
        Assert.Throws<ValidationException>(() => ConnectionRequest.Parse("octocat", "bad\nvalue", null));
        var ok = ConnectionRequest.Parse("octocat", null, "alpha, beta,alpha");
        Assert.Equal("octocat", ok.Username);
        Assert.Equal("", ok.Token);
        Assert.Equal(new[] { "alpha", "beta" }, ok.Repos);
    }

    [Theory]
    [InlineData("-octocat")] [InlineData("octocat-")] [InlineData("-")] [InlineData("")] [InlineData("  ")] [InlineData(null)]
    [InlineData("octo cat")] [InlineData("octo_cat")] [InlineData("octo/cat")]
    public void Rejects_invalid_usernames(string? name) =>
        Assert.Throws<ValidationException>(() => ConnectionRequest.Parse(name, null, null));

    [Fact]
    public void Username_and_token_limits_and_trimming()
    {
        Assert.Throws<ValidationException>(() => ConnectionRequest.Parse(new string('a', 40), null, null));
        ConnectionRequest.Parse(new string('a', 39), null, null);
        Assert.Equal("octocat", ConnectionRequest.Parse("  octocat  ", null, null).Username);
        Assert.Equal("octo-cat", ConnectionRequest.Parse("octo-cat", null, null).Username);
        Assert.Throws<ValidationException>(() => ConnectionRequest.Parse("octocat", "has space", null));
        Assert.Throws<ValidationException>(() => ConnectionRequest.Parse("octocat", new string('x', 4097), null));
        Assert.Equal("tok", ConnectionRequest.Parse("octocat", "  tok  ", null).Token);
    }

    [Fact]
    public void Repository_filter_accepts_names_and_owner_slash_name_only()
    {
        Assert.Equal(new[] { "octo-team/one", "beta" }, ConnectionRequest.Parse("octocat", null, "octo-team/one, beta").Repos);
        Assert.Equal(new[] { "a", "B" }, ConnectionRequest.Parse("octocat", null, " a , ,B,b ").Repos);
        foreach (var bad in new[] { "octo-team/../one", "/one", "octo-team/", "https://github.com/octo-team/one", "a/b/c", "..", ".", "a b", new string('a', 101) })
            Assert.Throws<ValidationException>(() => ConnectionRequest.Parse("octocat", null, bad));
        Assert.Throws<ValidationException>(() => ConnectionRequest.Parse("octocat", null, "oct_o/one")); // owners have no underscores
    }

    [Fact]
    public void Token_is_never_shown_in_to_string()
    {
        var text = ConnectionRequest.Parse("octocat", "secret-token", null).ToString();
        Assert.DoesNotContain("secret-token", text);
    }
}
