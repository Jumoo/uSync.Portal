using uSync.Portal.Components;
using uSync.Portal.Endpoints;
using uSync.Portal.Sites;

namespace uSync.Portal.Umbraco;

/// <summary>
///  What any Umbraco site can tell the portal through the Management API: status, details,
///  a home page thumbnail, Examine indexes, the published cache, health checks and logs.
///  Each endpoint maps to one fixed site call; there is deliberately no pass-through proxy.
/// </summary>
public class UmbracoComponent : IPortalComponent
{
    private const string Mgmt = "/umbraco/management/api/v1";
    private const string USync = "/umbraco/usync/api/v1";

    public void ConfigureServices(IServiceCollection services, IConfiguration configuration)
        => services.AddSingleton<ThumbnailService>();

    public void MapEndpoints(PortalEndpoints endpoints)
    {
        var sites = endpoints.Sites;

        sites.MapGet("{id}/status", SiteStatus);
        sites.MapGet("{id}/details", SiteDetails);

        // a picture of the home page; ?fresh=true skips the 10 minute cache. 204 when
        // Thumbnails:Enabled is false, so the Info view leaves the picture out.
        sites.MapGet("{id}/thumbnail", async (string id, bool? fresh, SiteRegistry registry, ThumbnailService thumbnails, HttpContext http) =>
        {
            if (registry.Get(id) is not { } site) return PortalResults.UnknownSite();
            if (!thumbnails.Enabled) return Results.NoContent();
            var png = await thumbnails.GetAsync(site, fresh == true, http.RequestAborted);
            http.Response.Headers.CacheControl = "no-store";
            return png is null
                ? Results.NotFound(new { title = thumbnails.BrowserPath is null ? "No Edge or Chrome on the portal's machine" : "The screenshot failed" })
                : Results.File(png, "image/png");
        });

        sites.MapGet("{id}/indexes", (SiteActions c, string id)
            => c.Forward(id, "indexes", s => c.Client.GetAsync(s, $"{Mgmt}/indexer?skip=0&take=100")));

        sites.MapPost("{id}/indexes/{name}/rebuild", (SiteActions c, string id, string name)
            => c.Forward(id, "indexes", s => c.Client.PostAsync(s, $"{Mgmt}/indexer/{Uri.EscapeDataString(name)}/rebuild"), $"rebuild index {name}"));

        sites.MapPost("{id}/cache/rebuild", (SiteActions c, string id)
            => c.Forward(id, "cache", s => c.Client.PostAsync(s, $"{Mgmt}/published-cache/rebuild"), "rebuild published cache"));

        sites.MapGet("{id}/cache/status", (SiteActions c, string id)
            => c.Forward(id, "cache", s => c.Client.GetAsync(s, $"{Mgmt}/published-cache/rebuild/status")));

        sites.MapGet("{id}/health", (SiteActions c, string id)
            => c.Forward(id, "health", s => c.Client.GetAsync(s, $"{Mgmt}/health-check-group?skip=0&take=100")));

        // a group's checks, with their names and descriptions.
        sites.MapGet("{id}/health/{group}", (SiteActions c, string id, string group)
            => c.Forward(id, "health", s => c.Client.GetAsync(s, $"{Mgmt}/health-check-group/{Uri.EscapeDataString(group)}")));

        sites.MapPost("{id}/health/{group}/check", (SiteActions c, string id, string group)
            => c.Forward(id, "health", s => c.Client.PostAsync(s, $"{Mgmt}/health-check-group/{Uri.EscapeDataString(group)}/check"), $"health check {group}"));

        sites.MapGet("{id}/logs", SiteLogs);

        sites.MapGet("{id}/logs/levels", (SiteActions c, string id, string? since)
            => Since(since, out var start)
                ? c.Forward(id, "logs", s => c.Client.GetAsync(s, $"{Mgmt}/log-viewer/level-count{DateQuery(start, '?')}"))
                : Task.FromResult(Results.BadRequest(new { title = "Unknown period" })));

        sites.MapGet("{id}/logs/searches", (SiteActions c, string id)
            => c.Forward(id, "logs", s => c.Client.GetAsync(s, $"{Mgmt}/log-viewer/saved-search?skip=0&take=100")));
    }

    private static async Task<IResult> SiteStatus(SiteActions c, string id)
    {
        if (c.Registry.Get(id) is not { } site) return PortalResults.UnknownSite();

        var status = c.Client.GetAsync(site, $"{Mgmt}/server/status");
        var info = c.Client.GetAsync(site, $"{Mgmt}/server/information");
        var startup = site.Has("usync")
            ? c.Client.GetAsync(site, $"{USync}/StartupStatus")
            : Task.FromResult<SiteResponse>(null!);

        await Task.WhenAll(status, info, startup);

        return Results.Json(new
        {
            status = PortalResults.Part(status.Result),
            information = PortalResults.Part(info.Result),
            usyncStartup = startup.Result is null ? null : PortalResults.Part(startup.Result),
        });
    }

    /// <summary>
    ///  Everything else the Info view shows, read-only: the backoffice's system information,
    ///  languages, installed packages, the last day's log counts, models builder and webhooks.
    ///  Each part can fail on its own (an older site, a user group without access).
    /// </summary>
    private static async Task<IResult> SiteDetails(SiteActions c, string id)
    {
        if (c.Registry.Get(id) is not { } site) return PortalResults.UnknownSite();

        var since = Uri.EscapeDataString(DateTime.UtcNow.AddDays(-1).ToString("yyyy-MM-ddTHH:mm:ss"));
        var calls = new Dictionary<string, Task<SiteResponse>>
        {
            ["system"] = c.Client.GetAsync(site, $"{Mgmt}/server/troubleshooting"),
            ["languages"] = c.Client.GetAsync(site, $"{Mgmt}/language?skip=0&take=100"),
            // all manifests: uSync.Complete and its parts mark theirs public, so /private misses them.
            ["packages"] = c.Client.GetAsync(site, $"{Mgmt}/manifest/manifest"),
            ["logs"] = c.Client.GetAsync(site, $"{Mgmt}/log-viewer/level-count?startDate={since}"),
            ["modelsBuilder"] = c.Client.GetAsync(site, $"{Mgmt}/models-builder/dashboard"),
            ["webhooks"] = c.Client.GetAsync(site, $"{Mgmt}/webhook?skip=0&take=0"),
        };
        await Task.WhenAll(calls.Values);

        return Results.Json(calls.ToDictionary(kv => kv.Key, kv => PortalResults.Part(kv.Value.Result)));
    }

    private static readonly string[] LogLevels = ["Verbose", "Debug", "Information", "Warning", "Error", "Fatal"];

    /// <summary>
    ///  A page of the site's log, newest first unless asked. Every part of the query is checked
    ///  here; search is a Serilog filter expression, as in the backoffice log viewer.
    /// </summary>
    private static Task<IResult> SiteLogs(SiteActions c, string id, int? skip, int? take, string? levels, string? search, string? since, string? order)
    {
        if (!Since(since, out var start)) return Task.FromResult(Results.BadRequest(new { title = "Unknown period" }));

        var levelList = (levels ?? string.Empty).Split(',', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries);
        if (levelList.Any(l => !LogLevels.Contains(l))) return Task.FromResult(Results.BadRequest(new { title = "Unknown log level" }));
        if (search?.Length > 500) return Task.FromResult(Results.BadRequest(new { title = "Search is too long" }));

        var query = new List<string>
        {
            $"skip={Math.Max(0, skip ?? 0)}",
            $"take={Math.Clamp(take ?? 50, 1, 100)}",
            $"orderDirection={(order == "asc" ? "Ascending" : "Descending")}",
        };
        query.AddRange(levelList.Select(l => $"logLevel={l}"));
        if (!string.IsNullOrWhiteSpace(search)) query.Add($"filterExpression={Uri.EscapeDataString(search)}");

        return c.Forward(id, "logs", s => c.Client.GetAsync(s, $"{Mgmt}/log-viewer/log?{string.Join('&', query)}{DateQuery(start, '&')}"));
    }

    /// <summary>The periods the Logs view offers; null start means the whole log.</summary>
    private static bool Since(string? since, out DateTime? start)
    {
        var now = DateTime.UtcNow;
        start = since switch
        {
            "1h" => now.AddHours(-1),
            null or "" or "24h" => now.AddDays(-1),
            "7d" => now.AddDays(-7),
            "30d" => now.AddDays(-30),
            _ => null,
        };
        return start is not null || since == "all";
    }

    private static string DateQuery(DateTime? start, char separator)
        => start is { } s ? $"{separator}startDate={Uri.EscapeDataString(s.ToString("yyyy-MM-ddTHH:mm:ss"))}" : string.Empty;
}
