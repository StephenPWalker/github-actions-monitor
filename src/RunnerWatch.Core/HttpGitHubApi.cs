using System.Net;
using System.Net.Http.Headers;
using System.Text.Json;
using System.Text.Json.Nodes;
using System.Text.RegularExpressions;

namespace RunnerWatch.Core;

/// <summary>
/// Read-only GitHub REST client. One pooled HTTP/2 connection carries every overlapping call,
/// which is what lets a large account load in a couple of seconds. The token is only ever
/// sent to api.github.com, never in a URL, and never appears in an error message.
/// Repeat requests are conditional (see <see cref="EtagCache"/>) so unchanged data is free.
/// </summary>
public sealed partial class HttpGitHubApi(HttpClient http, ITokenProvider tokens, TimeSpan? timeout = null) : IGitHubApi, IScopeReporter
{
    /// <summary>The most one call (all of its pages together) may download.</summary>
    public const int MaxBytes = 16 * 1024 * 1024;
    const int MaxPages = 100;
    const string ApiHost = "api.github.com";

    readonly TimeSpan _timeout = timeout ?? TimeSpan.FromSeconds(20);
    readonly EtagCache _cache = new();
    readonly ResponseMetadata _meta = new();

    /// <summary>The latest quota GitHub reported (null until a response has said).</summary>
    public QuotaInfo? Quota => _meta.Quota;

    /// <summary>The token's OAuth scopes as GitHub last reported them; null if it never said (fine-grained tokens).</summary>
    public IReadOnlyCollection<string>? TokenScopes => _meta.Scopes;

    /// <summary>Requests sent (and how many were billed) since this was last asked.</summary>
    public RequestUsage TakeUsage() => _meta.TakeUsage();

    [GeneratedRegex("<([^>]+)>\\s*;\\s*rel=\"next\"")]
    private static partial Regex NextLink();

    /// <summary>One decoded page: its JSON, the next page's address (if any), and the bytes it used.</summary>
    sealed record Page(JsonNode Node, Uri? Next, int Used);

    public async Task<JsonNode> GetAsync(string endpoint, CancellationToken ct = default)
    {
        using var limit = CancellationTokenSource.CreateLinkedTokenSource(ct);
        limit.CancelAfter(_timeout);
        try
        {
            var token = await tokens.GetTokenAsync(limit.Token).ConfigureAwait(false);
            return await FetchAllPagesAsync(endpoint, token, limit.Token).ConfigureAwait(false);
        }
        catch (OperationCanceledException) when (!ct.IsCancellationRequested)
        {
            throw new GitHubException($"GitHub request timed out after {_timeout.TotalSeconds:0} seconds. Check your connection.");
        }
        catch (HttpRequestException)
        {
            throw new GitHubException(GitHubErrors.Describe(""));
        }
    }

    /// <summary>Follows the Link header page by page within the download budget and flattens the result.</summary>
    async Task<JsonNode> FetchAllPagesAsync(string endpoint, string token, CancellationToken ct)
    {
        var url = new Uri($"https://{ApiHost}/{endpoint}");
        var pages = new JsonArray();
        var budget = MaxBytes;
        for (var page = 1; ; page++)
        {
            var fetched = await FetchPageAsync(url, token, budget, ct).ConfigureAwait(false);
            if (endpoint == "user") return fetched.Node; // a single object, not a list
            budget -= fetched.Used;
            pages.Add(fetched.Node);
            if (fetched.Next is null) return ResponseDecoder.Decode(endpoint, pages);
            if (page >= MaxPages) throw new GitHubException("GitHub returned too many pages. Select fewer repositories.");
            url = fetched.Next;
        }
    }

    /// <summary>Requests one page (conditionally if we hold a saved copy) and turns the reply into a <see cref="Page"/>.</summary>
    async Task<Page> FetchPageAsync(Uri url, string token, int budget, CancellationToken ct)
    {
        var key = url.AbsoluteUri;
        _cache.TryGet(key, out var saved);
        using var request = BuildRequest(url, token, saved.ETag);

        _meta.CountRequest();
        using var response = await http.SendAsync(request, HttpCompletionOption.ResponseHeadersRead, ct).ConfigureAwait(false);
        _meta.Observe(response.Headers);
        var body = await ReadBoundedAsync(response, budget, ct).ConfigureAwait(false);

        var (content, link) = Interpret(response, body, saved);
        var node = ParseJson(content);
        // Only a reply that parsed is worth keeping: a broken body must never be revived by a later 304.
        if (response.StatusCode != HttpStatusCode.NotModified) _cache.Store(key, response.Headers.ETag?.ToString(), content, link);
        return new Page(node, ParseNextLink(link), content.Length);
    }

    static HttpRequestMessage BuildRequest(Uri url, string token, string? etag)
    {
        var request = new HttpRequestMessage(HttpMethod.Get, url);
        request.Headers.Authorization = new AuthenticationHeaderValue("Bearer", token);
        request.Headers.TryAddWithoutValidation("Accept", "application/vnd.github+json");
        request.Headers.TryAddWithoutValidation("X-GitHub-Api-Version", "2022-11-28");
        request.Headers.UserAgent.Add(new ProductInfoHeaderValue("RunnerWatch", "1.0"));
        if (etag is not null) request.Headers.TryAddWithoutValidation("If-None-Match", etag);
        return request;
    }

    /// <summary>
    /// Decides which body and Link header to use: a 304 means "use the saved copy" (free, and a 304 need
    /// not repeat the Link header, so that is saved too); any other failure becomes a safe error message.
    /// </summary>
    (byte[] Body, string? Link) Interpret(HttpResponseMessage response, byte[] body, SavedResponse saved)
    {
        if (response.StatusCode == HttpStatusCode.NotModified)
        {
            _meta.RefundNotModified();
            if (saved.Body is null) throw new GitHubException("GitHub returned an unexpected response. Try again.");
            return (saved.Body, saved.Link);
        }
        if (!response.IsSuccessStatusCode) throw new GitHubException(GitHubErrors.Describe(Diagnostic(response, body)));
        return (body, response.Headers.TryGetValues("Link", out var sent) ? string.Join(",", sent) : null);
    }

    static JsonNode ParseJson(byte[] body)
    {
        try { return JsonNode.Parse(body) ?? throw new GitHubException("GitHub returned invalid JSON."); }
        catch (JsonException) { throw new GitHubException("GitHub returned invalid JSON."); }
    }

    /// <summary>Extracts the rel="next" address, refusing anything off GitHub's API host so the token cannot leak.</summary>
    static Uri? ParseNextLink(string? linkHeader)
    {
        var match = linkHeader is null ? null : NextLink().Match(linkHeader);
        if (match is not { Success: true }) return null;
        if (!Uri.TryCreate(match.Groups[1].Value, UriKind.Absolute, out var next) || next.Scheme != Uri.UriSchemeHttps || next.Host != ApiHost)
            throw new GitHubException("GitHub returned an unexpected pagination link.");
        return next;
    }

    /// <summary>Reads a body, failing as soon as it would exceed the remaining download budget.</summary>
    static async Task<byte[]> ReadBoundedAsync(HttpResponseMessage response, int budget, CancellationToken ct)
    {
        await using var stream = await response.Content.ReadAsStreamAsync(ct).ConfigureAwait(false);
        using var buffer = new MemoryStream();
        var chunk = new byte[81920];
        int read;
        while ((read = await stream.ReadAsync(chunk, ct).ConfigureAwait(false)) > 0)
        {
            if (buffer.Length + read > budget)
                throw new GitHubException("GitHub response exceeded 16 MiB. Select fewer repositories.");
            buffer.Write(chunk, 0, read);
        }
        return buffer.ToArray();
    }

    /// <summary>Builds an inspectable (never displayed) diagnostic, mirroring the gh CLI's stderr text.</summary>
    static string Diagnostic(HttpResponseMessage response, byte[] body)
    {
        var message = "";
        try { message = (string?)JsonNode.Parse(body)?["message"] ?? ""; } catch (JsonException) { }
        var text = $"HTTP {(int)response.StatusCode} {message}";
        var exhausted = response.Headers.TryGetValues("X-RateLimit-Remaining", out var remaining) && remaining.FirstOrDefault() == "0";
        return response.StatusCode == HttpStatusCode.Forbidden && exhausted ? text + " rate limit" : text;
    }
}
