using System.Reflection;

namespace uSync.Portal.Components;

/// <summary>
///  The client manifests the front end loads at start-up: one JSON file per component, listing
///  the views (and later other extensions) it adds and the module each one loads.
/// </summary>
/// <remarks>
///  A component registers its manifest in <see cref="IPortalComponent.ConfigureServices"/> with
///  <see cref="PortalClientManifestExtensions.AddPortalClientManifest{TComponent}"/>. The browser
///  reads the list from <c>GET /api/extensions</c>, so nothing scans folders for them.
/// </remarks>
public class PortalClientManifests
{
    public List<string> Urls { get; } = [];
}

public static class PortalClientManifestExtensions
{
    /// <summary>
    ///  Registers a client manifest by its URL, e.g. <c>/_content/My.Component/portal-manifest.json</c>.
    /// </summary>
    public static IServiceCollection AddPortalClientManifest(this IServiceCollection services, string url)
    {
        services.Configure<PortalClientManifests>(m =>
        {
            if (!m.Urls.Contains(url, StringComparer.OrdinalIgnoreCase)) m.Urls.Add(url);
        });
        return services;
    }

    /// <summary>
    ///  Registers a manifest that ships in the component's own Razor class library, from its
    ///  wwwroot: served at <c>/_content/{assembly name}/{path}</c>.
    /// </summary>
    public static IServiceCollection AddPortalClientManifest<TComponent>(this IServiceCollection services, string path = "portal-manifest.json")
        where TComponent : IPortalComponent
        => services.AddPortalClientManifest(StaticContentUrl(typeof(TComponent).Assembly, path));

    /// <summary>Where a Razor class library's wwwroot file is served.</summary>
    public static string StaticContentUrl(Assembly assembly, string path)
        => $"/_content/{assembly.GetName().Name}/{path.TrimStart('/')}";
}
