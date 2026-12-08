using uSync.Portal.Components;
using uSync.Portal.Endpoints;
using uSync.Portal.Sites;

namespace uSync.Portal.Publisher;

/// <summary>
///  uSync.Complete Publisher between portal sites: list a site's Publisher servers, add another
///  portal site as one, and start and follow push or pull runs.
/// </summary>
public class PublisherComponent : IPortalComponent
{
    private const string USync = "/umbraco/usync/api/v1";
    private const string Feature = "publisher";

    public void ConfigureServices(IServiceCollection services, IConfiguration configuration)
        => services.AddPortalClientManifest<PublisherComponent>();

    public void MapEndpoints(PortalEndpoints endpoints)
    {
        var sites = endpoints.Sites;

        sites.MapGet("{id}/publisher/servers", (SiteActions c, string id)
            => c.Forward(id, Feature, s => c.Client.GetAsync(s, $"{USync}/Publisher/GetAllServers?enabledOnly=false")));

        sites.MapPost("{id}/publisher/link", Link);
        sites.MapPost("{id}/publisher/sync", Sync);
        sites.MapGet("{id}/publisher/status", RunStatus);
    }

    /// <summary>
    ///  Adds another portal site as a Publisher server on this site, so this site can push to it.
    ///  Both sites still need matching Publisher AppId/AppKey settings.
    /// </summary>
    private static async Task<IResult> Link(SiteActions c, string id, HttpRequest req)
    {
        var body = await PortalResults.ReadBodyAsync(req);
        var targetId = body?["targetId"]?.GetValue<string>();
        if (targetId is null || c.Registry.Get(targetId) is not { } target)
            return Results.BadRequest(new { title = "Unknown target site" });

        return await c.Forward(id, Feature, s => c.Client.PostAsync(s, $"{USync}/Publisher/SaveServer", new
        {
            alias = target.Id,
            name = target.Name,
            description = "Added by uSync.Portal",
            icon = "__blank__",
            url = target.Url.TrimEnd('/') + "/umbraco",
            enabled = true,
            pullEnabled = true,
            publisher = "realtime",
        }), $"link publisher to {target.Id}");
    }

    /// <summary>
    ///  Starts a Publisher run from this site against one of its Publisher servers.
    ///  direction: push | pull. scope: content | media | settings.
    /// </summary>
    private static async Task<IResult> Sync(SiteActions c, string id, HttpRequest req)
    {
        var body = await PortalResults.ReadBodyAsync(req);
        var server = body?["server"]?.GetValue<string>();
        var direction = body?["direction"]?.GetValue<string>();
        var scope = body?["scope"]?.GetValue<string>();

        if (string.IsNullOrWhiteSpace(server)
            || direction is not ("push" or "pull")
            || scope is null || !SyncScopes.ContainsKey(scope))
        {
            return Results.BadRequest(new { title = "server, direction (push or pull) and scope (content, media or settings) are required" });
        }

        var (entityType, items) = SyncScopes[scope];
        var mode = (scope, direction) switch
        {
            ("settings", "push") => "SettingsPush",
            ("settings", _) => "SettingsPull",
            (_, "push") => "Push",
            _ => "Pull",
        };

        return await c.Forward(id, Feature, s => c.Client.PostAsync(s, $"{USync}/Publisher/Start", new
        {
            mode,
            server,
            entityType,
            items = items.Select(udi => new { udi, includeChildren = true }),
            options = new { includeDependencies = true, includeMedia = true, includeMediaFiles = true },
        }), $"publisher {mode} {scope} with {server}");
    }

    private const string EmptyGuid = "00000000-0000-0000-0000-000000000000";

    /// <summary>
    ///  What each scope sends. Settings uses the same root UDIs as the Publisher
    ///  backoffice's server sync screen.
    /// </summary>
    private static readonly Dictionary<string, (string? EntityType, string[] Items)> SyncScopes = new()
    {
        ["content"] = ("document", []),
        ["media"] = ("media", []),
        ["settings"] = (null,
        [
            $"umb://document-type/{EmptyGuid}",
            $"umb://data-type/{EmptyGuid}",
            $"umb://member-type/{EmptyGuid}",
            $"umb://media-type/{EmptyGuid}",
            $"umb://document-blueprint/{EmptyGuid}",
            "umb://language/",
            $"umb://dictionary-item/{EmptyGuid}",
            "umb://template/",
            "umb://partial-view/",
            "umb://script/",
            "umb://stylesheet/",
        ]),
    };

    /// <summary>Polls a run that Publisher/Start returned. Only follows status urls on the site itself.</summary>
    private static async Task<IResult> RunStatus(SiteActions c, string id, string? path)
    {
        if (c.Registry.Get(id) is not { } site || !site.Has(Feature)) return PortalResults.UnknownSite();

        if (PipelineStatusPath(site, path) is not { } safePath)
            return Results.BadRequest(new { title = "Not a Publisher status url on this site" });

        return PortalResults.Raw(await c.Client.GetAsync(site, safePath));
    }

    private const string PipelineStatusPrefix = "/umbraco/jumoo/api/v1/processing/PipelineStatus/";

    /// <summary>
    ///  The path comes back from the browser, so it's held to the one shape Publisher/Start hands
    ///  out (Jumoo.Processing's PipelineStatus/{id}). Anything else under /umbraco/ would let the
    ///  browser read any endpoint the site's API user can.
    /// </summary>
    public static string? PipelineStatusPath(SiteConfig site, string? url)
    {
        if (PortalResults.ToSitePath(site, url) is not { } path
            || !path.StartsWith(PipelineStatusPrefix, StringComparison.OrdinalIgnoreCase))
            return null;

        var id = path[PipelineStatusPrefix.Length..];
        return id.Length is > 0 and <= 64 && id.All(ch => char.IsAsciiLetterOrDigit(ch) || ch == '-') ? path : null;
    }
}
