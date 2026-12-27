using System.Text.Json.Nodes;

namespace RunnerWatch.Core;

/// <summary>Flattens GitHub's paged list responses into one array, whatever envelope key the endpoint uses.</summary>
public static class ResponseDecoder
{
    /// <summary>Flattens the pages of a paginated response into one array of items.</summary>
    public static JsonArray Decode(string endpoint, JsonArray pages)
    {
        string? key = endpoint.StartsWith("user/repos?") || endpoint.StartsWith("user/orgs?") ? null
            : endpoint.Contains("/runners?") ? "runners"
            : endpoint.Contains("/jobs?") ? "jobs"
            : "workflow_runs";

        var items = new JsonArray();
        foreach (var page in pages)
        {
            var entries = (key is null ? page : (page as JsonObject)?[key]) as JsonArray
                ?? throw new GitHubException("Invalid GitHub response page.");
            foreach (var item in entries) items.Add(item?.DeepClone());
        }
        return items;
    }
}
