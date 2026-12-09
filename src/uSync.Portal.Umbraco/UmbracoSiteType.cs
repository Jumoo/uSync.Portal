using System.Text.Json.Nodes;

using uSync.Portal.Endpoints;
using uSync.Portal.Sites;
using uSync.Portal.Sites.Status;

namespace uSync.Portal.Umbraco;

/// <summary>
///  Umbraco v17+ sites (<c>"type": "umbraco"</c>, the default): signed in to as an API User
///  with client credentials, and only <c>/umbraco/</c> paths may be called.
/// </summary>
public static class UmbracoSiteType
{
    public const string Type = SiteConfig.DefaultType;
    public const string ManagementApi = "/umbraco/management/api/v1";

    public static readonly SiteType Definition = new()
    {
        Type = Type,
        DisplayName = "Umbraco",
        PathPrefixes = ["/umbraco/"],
        Credentials = new SiteCredentials
        {
            Type = SiteCredentials.ClientCredentials,
            TokenPath = $"{ManagementApi}/security/back-office/token",
        },
        Endpoints = new Dictionary<string, string>
        {
            // added by the uSync.Portal.Umbraco.Agent package, installed in the site.
            [SiteEndpoints.DeploymentInfo] = $"{ManagementApi}/deployment/info",
        },
        Links = site =>
        [
            new SiteLink { Label = "Backoffice", Url = site.BackofficeUrl ?? $"{site.Url.TrimEnd('/')}/umbraco" },
        ],
    };
}

/// <summary>An Umbraco site's status from the Management API: server status and information.</summary>
public class UmbracoStatusProvider(SiteClient client) : ISiteStatusProvider
{
    public string Type => UmbracoSiteType.Type;

    public async Task<SiteStatus> GetStatusAsync(SiteConfig site, CancellationToken cancellationToken)
    {
        var timer = System.Diagnostics.Stopwatch.StartNew();
        var statusTask = client.GetAsync(site, $"{UmbracoSiteType.ManagementApi}/server/status");
        var infoTask = client.GetAsync(site, $"{UmbracoSiteType.ManagementApi}/server/information");
        await Task.WhenAll(statusTask, infoTask);

        var status = statusTask.Result;
        var ms = (int)timer.ElapsedMilliseconds;
        if (!status.IsSuccess)
            return SiteStatus.Down($"down ({status.StatusCode})", PortalResults.Title(status)) with { ResponseMs = ms };

        var serverStatus = ReadString(status.Body, "serverStatus") ?? "up";
        var info = infoTask.Result;
        var runtimeMode = info.IsSuccess ? ReadString(info.Body, "runtimeMode") : null;

        return new SiteStatus
        {
            State = serverStatus == "Run" ? SiteState.Up : SiteState.Degraded,
            Label = serverStatus,
            Version = info.IsSuccess ? ReadString(info.Body, "version") : null,
            ResponseMs = ms,
            Facts = runtimeMode is null ? [] : [new StatusFact("Runtime mode", runtimeMode)],
        };
    }

    private static string? ReadString(string body, string property)
        => PortalResults.TryParse(body) is JsonObject json && json[property] is JsonValue value && value.TryGetValue<string>(out var s) ? s : null;
}
