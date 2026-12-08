namespace uSync.Portal.Components;

/// <summary>
///  A piece of the portal: its services and its API endpoints. Every built-in feature
///  (Umbraco views, Publisher, GitHub deploys) is one, and a site can add its own.
/// </summary>
/// <remarks>
///  Components need a public parameterless constructor. They're found automatically in any
///  assembly that references uSync.Portal.Core (see <see cref="ComponentDiscovery"/>), or added
///  by hand with <c>portal.AddComponent&lt;T&gt;()</c>.
/// </remarks>
public interface IPortalComponent
{
    /// <summary>Register services. Runs once, before the app is built.</summary>
    void ConfigureServices(IServiceCollection services, IConfiguration configuration) { }

    /// <summary>Map the component's endpoints. Runs once, after the app is built.</summary>
    void MapEndpoints(PortalEndpoints endpoints);
}

/// <summary>Where components put their endpoints.</summary>
/// <param name="App">the app itself, for anything outside /api/sites</param>
/// <param name="Sites">
///  <c>/api/sites</c>, already restricted to portal admins. Most endpoints go under
///  <c>{id}/...</c> here, so they act on one site from sites.json.
/// </param>
public record PortalEndpoints(IEndpointRouteBuilder App, RouteGroupBuilder Sites);
