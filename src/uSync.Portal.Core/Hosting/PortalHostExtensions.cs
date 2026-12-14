using Microsoft.AspNetCore.Hosting.StaticWebAssets;
using Microsoft.Extensions.DependencyInjection.Extensions;
using Microsoft.Extensions.FileProviders;
using Microsoft.Extensions.Options;

using uSync.Portal.Activity;
using uSync.Portal.Alerts;
using uSync.Portal.Auth;
using uSync.Portal.Components;
using uSync.Portal.Endpoints;
using uSync.Portal.Hosting;
using uSync.Portal.Sites;
using uSync.Portal.Sites.Status;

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

        // the site list is its own file, watched for changes. Secrets never go in it. It's in the
        // app's folder, or in Portal:ConfigPath's (the container image's mounted /config).
        PortalStorage.AddConfigFiles(builder.Configuration, builder.Configuration, builder.Environment.ContentRootPath);
        builder.Services.Configure<SitesOptions>(builder.Configuration);
        // wwwroot is served to anyone: none of the portal's own folders may be in it.
        PortalStorage.CheckNotServed(builder.Configuration, builder.Environment.ContentRootPath, webRoot);
        PortalStorage.AddKeys(builder.Services, builder.Configuration, builder.Environment.ContentRootPath);

        builder.Services.AddHttpContextAccessor();
        // no redirects: a 307 from a site's token endpoint would resend the client secret wherever it points.
        builder.Services.AddHttpClient(SiteClient.HttpClientName, client => client.Timeout = TimeSpan.FromSeconds(30))
            .ConfigurePrimaryHttpMessageHandler(() => new HttpClientHandler { AllowAutoRedirect = false });
        builder.Services.AddSingleton<SiteRegistry>();
        builder.Services.AddSingleton<SiteTypes>();
        builder.Services.AddBuiltInSiteAuthenticators();
        builder.Services.AddSingleton<SiteAuthenticators>();
        builder.Services.AddSingleton<SiteClient>();
        builder.Services.AddScoped<SiteActions>();
        builder.Services.AddSingleton(PortalDataFolder.From(builder.Configuration, builder.Environment.ContentRootPath));
        builder.Services.AddSingleton<ActivityLog>();

        // status for every site type: a type's own provider, or a plain request for its url.
        builder.Services.AddSingleton<HttpStatusProvider>();
        builder.Services.AddSingleton<SiteStatusService>();
        // the https certificate's expiry, for every https site.
        builder.Services.TryAddSingleton(TimeProvider.System);
        builder.Services.AddSingleton<ISiteStatusContributor, CertificateStatus>();
        builder.Services.AddSingleton<ThumbnailService>();

        // alerts: checks run in the background and go to whichever channels are set up.
        builder.Services.Configure<AlertOptions>(builder.Configuration.GetSection(AlertOptions.Section));
        WebhookAlertChannel.AddClient(builder.Services);
        builder.Services.AddSingleton<IAlertCheck, StatusAlertCheck>();
        builder.Services.AddSingleton<IAlertChannel, WebhookAlertChannel>();
        builder.Services.AddSingleton<IAlertChannel, EmailAlertChannel>();
        builder.Services.AddHostedService<AlertMonitor>();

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
        LogSettingWarnings(app);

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
        app.MapPortalBrand();
        app.MapActivity();

        var sites = app.MapGroup("/api/sites").RequireAuthorization(PortalAuth.AdminPolicy);
        sites.MapGet("", (SiteRegistry registry, SiteTypes types) => Results.Json(registry.All.Select(s => new
        {
            s.Id, s.Name, s.Group, s.Url, s.Type, s.Features,
            typeName = types.For(s)?.DisplayName ?? s.Type,
            links = types.Links(s).Select(l => new { l.Label, l.Url }),
            deploy = s.Deploy is null ? null : new { s.Deploy.Repo, s.Deploy.Workflow, s.Deploy.Ref, s.Deploy.PromoteFrom },
        })));
        sites.MapSiteStatus();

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

    /// <summary>
    ///  Settings that work but are weaker than they should be: logged at start-up, and the
    ///  live sign-in settings start watching for changes.
    /// </summary>
    private static void LogSettingWarnings(WebApplication app)
    {
        var live = app.Services.GetRequiredService<LiveAuthSettings>();
        foreach (var warning in live.Current.Warnings)
            app.Logger.LogWarning("Sign-in settings: {warning}", warning);

        var types = app.Services.GetRequiredService<SiteTypes>();
        var authenticators = app.Services.GetRequiredService<SiteAuthenticators>();
        foreach (var site in app.Services.GetRequiredService<SiteRegistry>().All)
        {
            if (site.UrlProblem() is { } problem)
                app.Logger.LogWarning("sites.json: {problem}", problem);
            if (types.For(site) is null)
                app.Logger.LogWarning("sites.json: site '{site}' has type '{type}', which no component adds (known: {types})",
                    site.Id, site.Type, string.Join(", ", types.All.Select(t => t.Type)));
            else if (authenticators.For(types.Credentials(site).Type) is null)
                app.Logger.LogWarning("sites.json: site '{site}' has credentials type '{type}', which no component adds (known: {types})",
                    site.Id, types.Credentials(site).Type, string.Join(", ", authenticators.Types));
        }

        if (app.Configuration.GetValue<bool>("FORWARDEDHEADERS_ENABLED") && !app.Environment.IsDevelopment())
            app.Logger.LogInformation("Forwarded headers are on and trusted from any address: make sure only the proxy can reach the portal.");
    }

    private static async Task SecurityHeaders(HttpContext context, Func<Task> next)
    {
        var headers = context.Response.Headers;
        // style-src-attr: UUI and Lit templates set style="..." attributes, which can't be hashed.
        // Style elements and sheets are still only the portal's own (the theme is a constructed
        // stylesheet), so injected markup can't add CSS rules or pull in CSS from elsewhere.
        // img-src blob: the Info view fetches the home page thumbnail and shows it from a blob
        // URL; only the portal's own scripts can make one, so no outside images get in.
        headers.ContentSecurityPolicy =
            "default-src 'self'; script-src 'self'; style-src 'self'; style-src-attr 'unsafe-inline'; img-src 'self' data: blob:; " +
            "font-src 'self'; connect-src 'self'; object-src 'none'; frame-ancestors 'none'; base-uri 'self'; form-action 'self'";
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
