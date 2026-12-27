namespace RunnerWatch.Core;

/// <summary>A validated connection: username, optional token, optional repository filter. Its text form never shows the token.</summary>
public sealed record ConnectionRequest(string Username, string Token, IReadOnlyList<string> Repos)
{
    // The token must never reach logs or diagnostics through ToString().
    public override string ToString() => $"ConnectionRequest {{ Username = {Username}, Repos = [{string.Join(", ", Repos)}] }}";

    /// <summary>Validates raw form input (username rules, token shape, repository names) and throws <see cref="ValidationException"/> with a plain message when it is wrong.</summary>
    public static ConnectionRequest Parse(string? username, string? token, string? repos)
    {
        var name = (username ?? "").Trim();
        if (name.Length == 0 || name.Length > 39 || name[0] == '-' || name[^1] == '-' || !name.All(c => IsAscii(c) || c == '-'))
            throw new ValidationException("Enter your GitHub username (letters, numbers and hyphens).");

        var secret = (token ?? "").Trim();
        if (secret.Length > 4096 || secret.Any(c => char.IsControl(c) || c == ' '))
            throw new ValidationException("The token contains invalid characters.");

        var list = new List<string>();
        foreach (var repo in (repos ?? "").Split(',').Select(s => s.Trim()).Where(s => s.Length > 0))
        {
            var parts = repo.Split('/');
            var bad = parts.Length > 2
                || parts.Any(p => p.Length == 0 || p.Length > 100 || p is "." or ".." || !p.All(c => IsAscii(c) || c is '.' or '_' or '-'))
                || (parts.Length == 2 && !parts[0].All(c => IsAscii(c) || c == '-'));
            if (bad) throw new ValidationException("Use comma-separated repository names or owner/repository, without URLs.");
            if (!list.Any(r => r.Equals(repo, StringComparison.OrdinalIgnoreCase))) list.Add(repo);
        }
        return new ConnectionRequest(name, secret, list);
    }

    static bool IsAscii(char c) => c is >= 'a' and <= 'z' or >= 'A' and <= 'Z' or >= '0' and <= '9';
}
