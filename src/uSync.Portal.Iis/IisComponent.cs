using uSync.Portal.Components;
using uSync.Portal.Endpoints;
using uSync.Portal.Sites;

namespace uSync.Portal.Iis;

/// <summary>
///  Start, stop and recycle sites hosted in IIS on the same server as the portal. For sites
///  with the <c>iis</c> feature and an <c>iis</c> block in sites.json:
///  <code>"iis": { "site": "My Site", "appPool": "My Site" }</code>
///  The IIS names come from sites.json, never from the browser.
/// </summary>
/// <remarks>
///  Uses Microsoft.Web.Administration, so the portal must run on Windows as an identity that
///  can manage IIS (an administrator, or an app pool identity given that right).
/// </remarks>
public class IisComponent : IPortalComponent
{
    public const string Feature = "iis";

    public void ConfigureServices(IServiceCollection services, IConfiguration configuration)
    {
        services.AddSingleton<IisSites>();
        services.AddPortalClientManifest<IisComponent>();
    }

    public void MapEndpoints(PortalEndpoints endpoints)
    {
        var iis = endpoints.Sites.MapGroup("{id}/iis");

        iis.MapGet("", (string id, SiteRegistry registry, IisSites sites)
            => For(id, registry) is { } s ? ToResult(sites.State(s.Config)) : PortalResults.UnknownSite());

        iis.MapPost("{action}", (string id, string action, SiteRegistry registry, IisSites sites, SiteActions actions) =>
        {
            if (For(id, registry) is not { } s) return PortalResults.UnknownSite();
            if (!Enum.TryParse<IisAction>(action, ignoreCase: true, out var a) || !Enum.IsDefined(a))
                return Results.NotFound(new { title = $"Unknown action '{action}'" });

            actions.Audit(id, $"iis {a.ToString().ToLowerInvariant()} {s.Config.Site}");
            return ToResult(sites.Run(s.Config, a));
        });
    }

    private record Match(SiteConfig Site, IisSiteConfig Config);

    private static Match? For(string id, SiteRegistry registry)
        => registry.Get(id) is { } site && site.Has(Feature)
            && registry.GetSection<IisSiteConfig>(id, "iis") is { Site.Length: > 0 } config
                ? new Match(site, config)
                : null;

    private static IResult ToResult(IisResult result)
        => result.State is { } state
            ? Results.Json(state)
            : Results.Json(new { title = result.Error }, statusCode: result.StatusCode);
}
