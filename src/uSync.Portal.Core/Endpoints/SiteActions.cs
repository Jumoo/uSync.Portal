using System.Security.Claims;
using System.Text.Json.Nodes;

using uSync.Portal.Activity;
using uSync.Portal.Auth;
using uSync.Portal.Sites;

namespace uSync.Portal.Endpoints;

/// <summary>
///  What most site endpoints need, injected as one parameter: the site list, the client that
///  calls sites, and <see cref="Forward"/>, which does the checks and the audit line.
/// </summary>
public class SiteActions(SiteRegistry registry, SiteClient client, ILogger<SiteActions> logger, IHttpContextAccessor http, ActivityLog activity)
{
    public SiteRegistry Registry { get; } = registry;
    public SiteClient Client { get; } = client;

    /// <summary>
    ///  Calls one fixed endpoint on a site, if the site exists and has <paramref name="feature"/>.
    ///  Pass <paramref name="auditAction"/> for anything that changes the site; it's logged with
    ///  who ran it.
    /// </summary>
    public async Task<IResult> Forward(string id, string feature, Func<SiteConfig, Task<SiteResponse>> call, string? auditAction = null)
    {
        if (Registry.Get(id) is not { } site || !site.Has(feature)) return PortalResults.UnknownSite();

        if (auditAction is not null) Audit(site, auditAction);

        SiteResponse result;
        try
        {
            result = await call(site);
        }
        catch (ArgumentException)
        {
            // the component asked for a path this site's type doesn't allow: a feature listed on
            // a site of the wrong type (uSync on a plain web site).
            return Results.BadRequest(new { title = $"'{feature}' isn't available on a {site.Type} site" });
        }

        // a long job answers 202 with its status url in Location; hand back a path the browser
        // can poll through the component's own status endpoint.
        if (result.Location is not null && PortalResults.ToSitePath(site, result.Location, Client.Types) is { } statusPath)
        {
            var node = PortalResults.TryParse(result.Body) as JsonObject ?? new JsonObject();
            node["dashboardStatusPath"] = statusPath;
            return Results.Json(node, statusCode: result.StatusCode);
        }

        return PortalResults.Raw(result);
    }

    /// <summary>Writes the AUDIT line for an action on a site, and adds it to the Activity page.</summary>
    public void Audit(SiteConfig site, string action) => Audit(site.Id, action);

    public void Audit(string siteId, string action)
    {
        var user = http.HttpContext?.User;
        logger.LogInformation("AUDIT {user} ({provider}) ran '{action}' on {site}",
            user?.UserName(), user?.Provider(), action, siteId);
        activity.Add(new ActivityEntry(DateTimeOffset.UtcNow, user?.UserName(), user?.Provider(), siteId, action));
    }
}
