using uSync.Portal.Sites;
using uSync.Portal.Sites.Status;

namespace uSync.Portal.Endpoints;

/// <summary>The endpoints every site has, whatever its type: its status and a home page thumbnail.</summary>
internal static class SiteEndpointsMapping
{
    public static void MapSiteStatus(this RouteGroupBuilder sites)
    {
        sites.MapGet("{id}/status", async (string id, SiteRegistry registry, SiteStatusService status, CancellationToken ct)
            => registry.Get(id) is { } site
                ? Results.Json(await status.GetStatusAsync(site, ct))
                : PortalResults.UnknownSite());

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
    }
}
