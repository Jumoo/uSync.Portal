using System.Text.Json;

using Microsoft.Extensions.Options;

using uSync.Portal.Alerts;
using uSync.Portal.Sites;

namespace uSync.Portal.Umbraco;

/// <summary>An error spike: at least Alerts:ErrorsPerHour errors and fatals in the site's log in the last hour (sites with logs).</summary>
public class UmbracoErrorAlertCheck(SiteClient client, IOptionsMonitor<AlertOptions> options, TimeProvider time) : IAlertCheck
{
    public async Task<IEnumerable<AlertCondition>> CheckAsync(SiteConfig site, CancellationToken cancellationToken)
    {
        var threshold = options.CurrentValue.ErrorsPerHour;
        if (threshold <= 0 || !site.Is(UmbracoSiteType.Type) || !site.Has("logs")) return [];

        var since = Uri.EscapeDataString(time.GetUtcNow().UtcDateTime.AddHours(-1).ToString("yyyy-MM-ddTHH:mm:ss"));
        var response = await client.GetAsync(site, $"{UmbracoSiteType.ManagementApi}/log-viewer/level-count?startDate={since}");
        if (!response.IsSuccess) return [];

        return Errors(response.Body) is { } errors && errors >= threshold
            ? [new AlertCondition("errors", AlertSeverity.Warning, $"{errors} errors logged in the last hour", $"The threshold is {threshold} an hour (Alerts:ErrorsPerHour).")]
            : [];
    }

    public static int? Errors(string body)
    {
        try
        {
            var counts = JsonSerializer.Deserialize<Dictionary<string, int>>(body, new JsonSerializerOptions(JsonSerializerDefaults.Web));
            if (counts is null) return null;
            int Get(string level) => counts.FirstOrDefault(kv => string.Equals(kv.Key, level, StringComparison.OrdinalIgnoreCase)).Value;
            return Get("error") + Get("fatal");
        }
        catch (JsonException) { return null; }
    }
}
