using Microsoft.AspNetCore.Hosting.StaticWebAssets;
using Microsoft.Extensions.FileProviders;
using Microsoft.Extensions.Options;

using uSync.Portal.Auth;
using uSync.Portal.Components;
using uSync.Portal.Endpoints;
using uSync.Portal.Hosting;
using uSync.Portal.Sites;

// in the framework's namespaces, so a site's Program.cs needs no usings.
namespace Microsoft.AspNetCore.Builder;

/// <summary>
///  The whole portal in two calls:
///  <code>
///  var builder = WebApplication.CreateBuilder(args);
///  builder.AddUSyncPortal();
///  var app = builder.Build();
///  app.UseUSyncPortal();
///  app.Run();
///  </code>
/// </summary>
public static class PortalHostExtensions
{
    /// <summary>
    ///  Registers the portal: sites.json, the site client, sign-in, and every component.
    ///  Components are found automatically; use <paramref name="configure"/> to add, remove
    ///  or turn discovery off.
    /// </summary>
    public static WebApplicationBuilder AddUSyncPortal(this WebApplicationBuilder builder, Action<PortalBuilder>? configure = null)
    {
        // The site's own wwwroot (it may have none: the front end comes from a package). Make sure
        // it exists, so there's always a web root to serve from and watch.
        var webRoot = Path.Combine(builder.Environment.ContentRootPath, "wwwroot");
        Directory.CreateDirectory(webRoot);
        builder.Environment.WebRootPath = webRoot;
        builder.Environment.WebRootFileProvider = new PhysicalFileProvider(webRoot);

        // The front end (uSync.Portal.Client, served at /) and component packages' client files
        // (_content/{package}/) are static web assets. Setting the web root above drops the ones
        // the host added, so add them back. After a publish they're real files in wwwroot and
        // this finds nothing to add.
        StaticWebAssetsLoader.UseStaticWebAssets(builder.Environment, builder.Configuration);

        // the site list is its own file, watched for changes. Secrets never go in it.
        builder.Configuration.AddJsonFile("sites.json", optional: false, reloadOnChange: true);
        builder.Services.Configure<SitesOptions>(builder.Configuration);

        builder.Services.AddHttpContextAccessor();
        builder.Services.AddHttpClient(UmbracoSiteClient.HttpClientName, client => client.Timeout = TimeSpan.FromSeconds(30));
        builder.Services.AddSingleton<SiteRegistry>();
        builder.Services.AddSingleton<UmbracoSiteClient>();
        builder.Services.AddScoped<SiteActions>();

        builder.AddPortalAuth();

        var portal = new PortalBuilder();
        configure?.Invoke(portal);
        var components = portal.Build();
        foreach (var component in components)
            component.ConfigureServices(builder.Services, builder.Configuration);
        builder.Services.AddSingleton(new PortalComponents(components));

        return builder;
    }

    /// <summary>
    ///  Security headers, the CSRF header check, the front end, sign-in, and every component's
    ///  endpoints.
    /// </summary>
    /// <remarks>
    ///  HTTPS is required everywhere but Development (see <see cref="PortalHttps"/>). Behind a
    ///  proxy that terminates TLS (App Service on Linux, nginx, a container host), set
    ///  ASPNETCORE_FORWARDEDHEADERS_ENABLED=true so the portal sees the requests as https.
    ///  IIS needs nothing.
    /// </remarks>
    public static WebApplication UseUSyncPortal(this WebApplication app)
    {
        app.Use(SecurityHeaders);

        if (PortalHttps.IsRequired(app.Configuration, app.Environment))
        {
            if (!app.Environment.IsDevelopment())
                app.UseHsts();
            app.UsePortalHttps();
        }
        else if (!app.Environment.IsDevelopment())
        {
            app.Logger.LogWarning("{setting} is off: the portal is serving plain HTTP outside Development. " +
                "Its sign-in cookie and the site secrets it handles need HTTPS.", PortalHttps.SettingKey);
        }

        app.UseDefaultFiles();
        app.UseStaticFiles();

        app.UseAuthentication();
        app.UseAuthorization();

        app.MapAuthEndpoints();
        app.MapPortalInfo();

        var sites = app.MapGroup("/api/sites").RequireAuthorization(PortalAuth.AdminPolicy);
        sites.MapGet("", (SiteRegistry registry) => Results.Json(registry.All.Select(s => new
        {
            s.Id, s.Name, s.Group, s.Url, s.BackofficeUrl, s.Features,
            deploy = s.Deploy is null ? null : new { s.Deploy.Repo, s.Deploy.Workflow, s.Deploy.Ref, s.Deploy.PromoteFrom },
        })));

        // the client manifests components registered; the front end loads each after sign-in.
        app.MapGet("/api/extensions", (IOptions<PortalClientManifests> manifests)
                => Results.Json(new { manifests = manifests.Value.Urls }))
            .RequireAuthorization(PortalAuth.AdminPolicy);

        var components = app.Services.GetRequiredService<PortalComponents>();
        var endpoints = new PortalEndpoints(app, sites);
        foreach (var component in components.All)
            component.MapEndpoints(endpoints);

        app.Logger.LogInformation("uSync.Portal components: {components}",
            string.Join(", ", components.All.Select(c => c.GetType().Name)));

        app.MapFallback("/api/{**rest}", () => Results.NotFound());
        app.MapFallbackToFile("index.html");

        return app;
    }

    private static async Task SecurityHeaders(HttpContext context, Func<Task> next)
    {
        var headers = context.Response.Headers;
        headers.ContentSecurityPolicy =
            "default-src 'self'; script-src 'self'; style-src 'self' 'unsafe-inline'; img-src 'self' data:; " +
            "font-src 'self'; connect-src 'self'; frame-ancestors 'none'; base-uri 'self'; form-action 'self'";
        headers.XContentTypeOptions = "nosniff";
        headers["Referrer-Policy"] = "no-referrer";
        // older browsers ignore frame-ancestors; links the portal opens can't reach back into it.
        headers.XFrameOptions = "DENY";
        headers["Cross-Origin-Opener-Policy"] = "same-origin";

        // cookie auth + state-changing calls: require a header a cross-site form can't send.
        if (!HttpMethods.IsGet(context.Request.Method) && !HttpMethods.IsHead(context.Request.Method)
            && (context.Request.Path.StartsWithSegments("/api") || context.Request.Path.StartsWithSegments("/auth"))
            && context.Request.Headers["X-Dashboard"] != "1")
        {
            context.Response.StatusCode = StatusCodes.Status400BadRequest;
            await context.Response.WriteAsJsonAsync(new { title = "Missing X-Dashboard header" });
            return;
        }

        await next();
    }
}
