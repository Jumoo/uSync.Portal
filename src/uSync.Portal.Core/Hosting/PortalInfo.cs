using System.Diagnostics;
using System.Reflection;
using System.Runtime.InteropServices;

using Microsoft.AspNetCore.Hosting;

using uSync.Portal.Auth;
using uSync.Portal.Components;
using uSync.Portal.Sites;

namespace uSync.Portal.Hosting;

/// <summary>
///  What this copy of the portal is and where it runs: the "about" box behind the header logo.
/// </summary>
internal static class PortalInfo
{
    public static void MapPortalInfo(this WebApplication app)
    {
        app.MapGet("/api/portal", (IWebHostEnvironment env, PortalComponents components,
                SiteRegistry sites, PortalAuth.LoginProviders providers) =>
            {
                var (version, commit) = Version(typeof(PortalInfo).Assembly);
                var site = Assembly.GetEntryAssembly();

                return Results.Json(new
                {
                    version,
                    commit,
                    site = site?.GetName().Name,
                    siteVersion = site is null ? null : Version(site).version,
                    environment = env.EnvironmentName,
                    hosting = Hosting(),
                    runtime = RuntimeInformation.FrameworkDescription,
                    os = RuntimeInformation.OSDescription,
                    architecture = RuntimeInformation.ProcessArchitecture.ToString(),
                    machine = Environment.MachineName,
                    contentRoot = env.ContentRootPath,
                    started = Process.GetCurrentProcess().StartTime.ToUniversalTime(),
                    sites = sites.All.Count(),
                    logins = providers.All.Select(p => p.Name),
                    components = components.All.Select(c =>
                    {
                        var assembly = c.GetType().Assembly;
                        return new { name = c.GetType().Name, package = assembly.GetName().Name, version = Version(assembly).version };
                    }),
                });
            })
            .RequireAuthorization(PortalAuth.AdminPolicy);
    }

    /// <summary>The informational version, split from the commit the SDK appends ("0.1.0+abc123...").</summary>
    private static (string? version, string? commit) Version(Assembly assembly)
    {
        var info = assembly.GetCustomAttribute<AssemblyInformationalVersionAttribute>()?.InformationalVersion
            ?? assembly.GetName().Version?.ToString();
        if (info is null) return (null, null);

        var plus = info.IndexOf('+');
        return plus < 0 ? (info, null) : (info[..plus], info[(plus + 1)..]);
    }

    private static string Hosting()
    {
        if (!string.IsNullOrEmpty(Environment.GetEnvironmentVariable("WEBSITE_SITE_NAME"))) return "Azure App Service";
        if (!string.IsNullOrEmpty(Environment.GetEnvironmentVariable("ASPNETCORE_IIS_PHYSICAL_PATH"))) return "IIS";
        return "Kestrel";
    }
}
