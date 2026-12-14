using uSync.Portal.Auth;

namespace uSync.Portal.Activity;

internal static class ActivityEndpoints
{
    /// <summary>GET /api/activity?site=&amp;take=: the newest activity first.</summary>
    public static void MapActivity(this IEndpointRouteBuilder app)
        => app.MapGet("/api/activity", (ActivityLog log, string? site, int? take)
                => Results.Json(new { items = log.Recent(string.IsNullOrWhiteSpace(site) ? null : site, take ?? 200) }))
            .RequireAuthorization(PortalAuth.AdminPolicy);
}
