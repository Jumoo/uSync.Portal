using System.Text.Json;

using uSync.Portal.Sites;
using uSync.Portal.Sites.Status;

namespace uSync.Portal.USync;

/// <summary>How uSync's import at startup went, as a fact in the Info view, for sites with the usync feature.</summary>
public class USyncStartupStatus(SiteClient client) : ISiteStatusContributor
{
    public const string StartupPath = "/umbraco/usync/api/v1/StartupStatus";

    public async Task<IEnumerable<StatusFact>> GetFactsAsync(SiteConfig site, CancellationToken cancellationToken)
    {
        if (!site.Has(USyncComponent.Feature) || !client.IsAllowedPath(site, StartupPath)) return [];

        var response = await client.GetAsync(site, StartupPath);
        if (!response.IsSuccess) return [new StatusFact("uSync startup", $"error {response.StatusCode}", "danger")];

        return Describe(response.Body) is { } fact ? [fact] : [];
    }

    public static StatusFact? Describe(string body)
    {
        StartupState? s;
        try { s = JsonSerializer.Deserialize<StartupState>(body, new JsonSerializerOptions(JsonSerializerDefaults.Web)); }
        catch (JsonException) { return null; }
        if (s?.State is not { Length: > 0 } state) return null;

        if (state == "NotConfigured") return new StatusFact("uSync startup", "import at startup is off");

        var when = s.CompletedUtc is { } c ? $" · {c:yyyy-MM-dd HH:mm} UTC" : string.Empty;
        return new StatusFact("uSync startup",
            $"{state}: {s.ItemsProcessed} items, {s.Changes} changes, {s.Errors} errors{when}",
            s.Errors > 0 ? "danger" : null);
    }

    private record StartupState(string? State, DateTime? CompletedUtc, int ItemsProcessed, int Changes, int Errors);
}
