using System.Net.Http.Headers;
using System.Security.Claims;
using System.Text.Json;

using Microsoft.AspNetCore.Authentication;
using Microsoft.AspNetCore.Authentication.Cookies;
using Microsoft.AspNetCore.Authentication.OAuth;
using Microsoft.AspNetCore.Authentication.OpenIdConnect;

using uSync.Portal.Hosting;

namespace uSync.Portal.Auth;

/// <summary>
///  Sign-in for the portal: a cookie session, started by any number of OpenID Connect
///  providers and/or GitHub (Auth:Providers), with rules for who is let in (Auth:Access).
/// </summary>
/// <remarks>
///  Anyone a provider knows can sign in; only people an access rule matches get the
///  admin role, and every /api/sites call needs it.
/// </remarks>
public static class PortalAuth
{
    public const string AdminPolicy = "admin";
    public const string AdminRole = "admin";
    public const string ProviderClaim = "urn:dashboard:provider";

    public const string Dev = "dev";

    public record LoginProvider(string Id, string Name);

    public static WebApplicationBuilder AddPortalAuth(this WebApplicationBuilder builder)
    {
        var config = builder.Configuration.GetSection("Auth");
        var settings = AuthSettings.Read(config);
        var providers = new List<LoginProvider>();

        var auth = builder.Services
            .AddAuthentication(CookieAuthenticationDefaults.AuthenticationScheme)
            .AddCookie(options =>
            {
                options.Cookie.Name = "uds.auth";
                options.Cookie.HttpOnly = true;
                options.Cookie.SameSite = SameSiteMode.Strict;
                options.Cookie.SecurePolicy = PortalHttps.IsRequired(builder.Configuration, builder.Environment)
                    ? CookieSecurePolicy.Always
                    : CookieSecurePolicy.SameAsRequest;
                // idle for Auth:SessionHours ends a session; so does Auth:MaxSessionHours from sign-in.
                options.ExpireTimeSpan = SessionRules.IdleTimeout(config);
                options.SlidingExpiration = true;
                // the page polls status by itself: that isn't someone using the portal, so it
                // mustn't slide the idle expiry and keep an unattended session signed in.
                options.Events.OnCheckSlidingExpiration = ctx =>
                {
                    if (IsBackground(ctx.HttpContext.Request)) ctx.ShouldRenew = false;
                    return Task.CompletedTask;
                };

                // the front end is a single page: answer with status codes, never redirect.
                options.Events.OnRedirectToLogin = ctx => { ctx.Response.StatusCode = 401; return Task.CompletedTask; };
                options.Events.OnRedirectToAccessDenied = ctx => { ctx.Response.StatusCode = 403; return Task.CompletedTask; };
                options.Events.OnSigningIn = ctx =>
                {
                    var live = ctx.HttpContext.RequestServices.GetRequiredService<LiveAuthSettings>();
                    if (ctx.Principal?.Identity is ClaimsIdentity identity)
                        PortalSessions.Stamp(identity, live.Session, DateTimeOffset.UtcNow);
                    AddRoles(ctx, live.Current);
                    return Task.CompletedTask;
                };

                // the role is in the cookie, so check on every request that the session still
                // stands: not too old, not signed out by Auth:SessionVersion, and (for an admin)
                // still matching a rule in Auth:Access as it is now.
                options.Events.OnValidatePrincipal = async ctx =>
                {
                    if (ctx.Principal is null) return;

                    var services = ctx.HttpContext.RequestServices;
                    var live = services.GetRequiredService<LiveAuthSettings>();
                    var problem = PortalSessions.Problem(ctx.Principal, live.Current,
                        services.GetRequiredService<LoginProviders>().Has(Dev), live.Session, DateTimeOffset.UtcNow);
                    if (problem is null) return;

                    services.GetRequiredService<ILoggerFactory>().CreateLogger(typeof(PortalAuth))
                        .LogWarning("AUDIT {user} ({provider}) session ended: {reason}",
                            ctx.Principal.UserName(), ctx.Principal.Provider(), problem);
                    ctx.RejectPrincipal();
                    await ctx.HttpContext.SignOutAsync(CookieAuthenticationDefaults.AuthenticationScheme);
                };
            });

        foreach (var provider in settings.Providers)
        {
            providers.Add(new LoginProvider(provider.Key, provider.Name));
            if (provider.Type == ProviderSettings.GitHubType)
                AddGitHub(auth, provider);
            else
                AddOidc(auth, provider);
        }

        var devLogin = builder.Environment.IsDevelopment() && config.GetValue<bool>("DevLogin") && providers.Count == 0;
        if (devLogin)
            providers.Add(new LoginProvider(Dev, "Local developer"));

        if (providers.Count == 0)
            throw new InvalidOperationException(
                "No login provider is set up. Add one under Auth:Providers with a ClientId (see appsettings.json).");

        builder.Services.AddSingleton(settings);
        builder.Services.AddSingleton<LiveAuthSettings>();
        builder.Services.AddSingleton(new LoginProviders(providers));
        builder.Services.AddAuthorizationBuilder()
            .AddPolicy(AdminPolicy, policy => policy.RequireAuthenticatedUser().RequireRole(AdminRole));

        return builder;
    }

    /// <summary>
    ///  GitHub isn't OpenID Connect, so it's plain OAuth plus a call to its user API. Whether to
    ///  read the person's orgs follows the access rules as they are at sign-in, not at start-up,
    ///  so an Org rule added while the portal runs works without a restart.
    /// </summary>
    /// <summary>Sent by the front end on requests it makes by itself, such as polling status.</summary>
    public const string BackgroundHeader = "X-Portal-Background";

    /// <summary>A request the page made by itself rather than for someone: it doesn't renew the session.</summary>
    public static bool IsBackground(HttpRequest request) => request.Headers.ContainsKey(BackgroundHeader);

    private static void AddGitHub(AuthenticationBuilder auth, ProviderSettings provider)
    {
        auth.AddOAuth(provider.Key, provider.Name, options =>
        {
            options.ClientId = provider.ClientId!;
            options.ClientSecret = provider.ClientSecret ?? string.Empty;
            options.CallbackPath = provider.Callback;
            options.AuthorizationEndpoint = "https://github.com/login/oauth/authorize";
            options.TokenEndpoint = "https://github.com/login/oauth/access_token";
            options.UserInformationEndpoint = "https://api.github.com/user";
            // the default; /auth/login sets the scopes from the live rules on each challenge.
            options.Scope.Add("read:user");
            foreach (var scope in provider.Scopes) options.Scope.Add(scope);
            options.UsePkce = true;
            options.CorrelationCookie.SameSite = SameSiteMode.Lax;

            options.ClaimActions.MapJsonKey(ClaimTypes.NameIdentifier, "id");
            options.ClaimActions.MapJsonKey(ClaimTypes.Name, "login");
            options.ClaimActions.MapJsonKey("urn:github:name", "name");

            options.Events.OnCreatingTicket = async ctx =>
            {
                using var user = await GitHubGet(ctx, ctx.Options.UserInformationEndpoint);
                ctx.RunClaimActions(user.RootElement);
                ctx.Identity?.AddClaim(new Claim(ProviderClaim, provider.Key));

                var services = ctx.HttpContext.RequestServices;
                var live = services.GetRequiredService<LiveAuthSettings>().Current;
                var logger = services.GetRequiredService<ILoggerFactory>().CreateLogger(typeof(PortalAuth));

                // an org that restricts OAuth apps hides itself, and its teams, until it approves this one.
                // A failed call is an Org or Team rule added between the redirect to GitHub and the
                // callback, so this token has no read:org: sign in without them; the next sign-in asks for it.
                if (live.NeedsOrgs(provider.Key))
                {
                    // active memberships only.
                    using var orgs = await GitHubGet(ctx, "https://api.github.com/user/memberships/orgs?state=active&per_page=100", required: false);
                    if (orgs is null)
                        logger.LogWarning("GitHub sign-in for {user} couldn't read org memberships (no read:org yet); Org rules won't match this session", ctx.Identity?.Name);
                    else
                        foreach (var membership in orgs.RootElement.EnumerateArray())
                            if (membership.TryGetProperty("organization", out var org) && org.TryGetProperty("login", out var login)
                                && login.GetString() is { } name)
                                ctx.Identity?.AddClaim(new Claim(AccessRules.OrgClaim, name));
                }

                if (live.NeedsTeams(provider.Key))
                {
                    using var teams = await GitHubGet(ctx, "https://api.github.com/user/teams?per_page=100", required: false);
                    if (teams is null)
                        logger.LogWarning("GitHub sign-in for {user} couldn't read team memberships (no read:org yet); Team rules won't match this session", ctx.Identity?.Name);
                    else
                        foreach (var team in teams.RootElement.EnumerateArray())
                            if (team.TryGetProperty("slug", out var slug) && slug.GetString() is { } teamSlug
                                && team.TryGetProperty("organization", out var org) && org.TryGetProperty("login", out var login)
                                && login.GetString() is { } orgName)
                                ctx.Identity?.AddClaim(new Claim(AccessRules.TeamClaim, $"{orgName}/{teamSlug}"));
                }
            };
        });
    }

    private static async Task<JsonDocument> GitHubGet(OAuthCreatingTicketContext ctx, string url)
        => (await GitHubGet(ctx, url, required: true))!;

    /// <summary>Null when the call fails and isn't <paramref name="required"/>.</summary>
    private static async Task<JsonDocument?> GitHubGet(OAuthCreatingTicketContext ctx, string url, bool required)
    {
        using var request = new HttpRequestMessage(HttpMethod.Get, url);
        request.Headers.Authorization = new AuthenticationHeaderValue("Bearer", ctx.AccessToken);
        request.Headers.Accept.ParseAdd("application/vnd.github+json");
        request.Headers.UserAgent.ParseAdd("usync-portal");

        using var response = await ctx.Backchannel.SendAsync(request, ctx.HttpContext.RequestAborted);
        if (!required && !response.IsSuccessStatusCode) return null;
        response.EnsureSuccessStatusCode();
        return JsonDocument.Parse(await response.Content.ReadAsStringAsync(ctx.HttpContext.RequestAborted));
    }

    /// <summary>Any OpenID Connect provider: Entra ID, Google, Okta, Auth0, Keycloak...</summary>
    private static void AddOidc(AuthenticationBuilder auth, ProviderSettings provider)
    {
        auth.AddOpenIdConnect(provider.Key, provider.Name, options =>
        {
            options.Authority = provider.Authority;
            options.ClientId = provider.ClientId;
            options.ClientSecret = provider.ClientSecret;
            options.CallbackPath = provider.Callback;
            options.ResponseType = "code";
            // the code comes back on the query string, a top-level GET, so the Lax correlation and
            // nonce cookies make it back (a form_post needs SameSite=None, which needs https).
            options.ResponseMode = "query";
            options.CorrelationCookie.SameSite = SameSiteMode.Lax;
            options.NonceCookie.SameSite = SameSiteMode.Lax;
            options.UsePkce = true;
            options.RequireHttpsMetadata = true;
            options.MapInboundClaims = false;
            options.SaveTokens = false;
            options.Scope.Clear();
            options.Scope.Add("openid");
            options.Scope.Add("profile");
            options.Scope.Add("email");
            foreach (var scope in provider.Scopes) options.Scope.Add(scope);

            // some providers (Okta, Auth0) only send email on the userinfo endpoint.
            options.GetClaimsFromUserInfoEndpoint = true;
            options.ClaimActions.MapUniqueJsonKey("email_verified", "email_verified");
            options.ClaimActions.MapUniqueJsonKey("preferred_username", "preferred_username");

            options.TokenValidationParameters.NameClaimType = "name";
            options.Events.OnTokenValidated = ctx =>
            {
                (ctx.Principal?.Identity as ClaimsIdentity)?.AddClaim(new Claim(ProviderClaim, provider.Key));
                return Task.CompletedTask;
            };
        });
    }

    public class LoginProviders(IReadOnlyList<LoginProvider> all)
    {
        public IReadOnlyList<LoginProvider> All { get; } = all;
        public bool Has(string id) => All.Any(p => p.Id == id);
    }

    /// <summary>
    ///  Runs once, as the session cookie is issued: adds the portal claims and grants admin
    ///  when an access rule matches.
    /// </summary>
    private static void AddRoles(CookieSigningInContext ctx, AuthSettings settings)
    {
        if (ctx.Principal?.Identity is not ClaimsIdentity identity) return;

        var key = identity.FindFirst(ProviderClaim)?.Value;
        if (key is null || settings.Find(key) is not { } provider) return;

        // only an access rule grants the role: drop any role claim the provider's token carried.
        // Normalize first: it copies the provider's roles claim to portal role claims, which
        // StripRoles leaves alone whatever the identity's role claim type is.
        AccessRules.Normalize(identity, provider);
        StripRoles(identity);

        var logger = ctx.HttpContext.RequestServices.GetRequiredService<ILoggerFactory>().CreateLogger(typeof(PortalAuth));
        if (AccessRules.Match(settings.Access, key, identity) is { } rule)
        {
            identity.AddClaim(new Claim(ClaimTypes.Role, AdminRole));
            logger.LogInformation("AUDIT {user} ({provider}, subject {subject}) signed in as admin, by rule: {rule}",
                identity.Name, key, identity.FindFirst(AccessRules.SubjectClaim)?.Value, rule);
        }
        else
        {
            logger.LogWarning("AUDIT {user} ({provider}) signed in, but no access rule matches: user {login}, subject {subject}, email {email}, tenant {tenant}",
                identity.Name, key,
                identity.FindFirst(AccessRules.UserClaim)?.Value, identity.FindFirst(AccessRules.SubjectClaim)?.Value,
                identity.FindFirst(AccessRules.EmailClaim)?.Value ?? "(none verified)", identity.FindFirst(AccessRules.TenantClaim)?.Value);
        }
    }

    public static IEndpointRouteBuilder MapAuthEndpoints(this IEndpointRouteBuilder app)
    {
        app.MapGet("/auth/login", async (HttpContext http, LoginProviders providers, string? provider, string? returnUrl) =>
        {
            provider ??= providers.All.Count == 1 ? providers.All[0].Id : null;
            if (provider is null || !providers.Has(provider))
                return Results.BadRequest(new { title = "Unknown login provider" });

            var redirect = IsLocalUrl(returnUrl) ? returnUrl! : "/";

            if (provider == Dev)
            {
                // Development only, only for requests from this machine, and not from a link on
                // another site (which could sign the browser in without the developer asking).
                if (!IsDirectLocalRequest(http.Request, http.Connection.RemoteIpAddress)
                    || http.Request.Headers["Sec-Fetch-Site"] == "cross-site")
                    return Results.Forbid();

                var identity = new ClaimsIdentity(
                [
                    new Claim(ClaimTypes.Name, "local developer"),
                    new Claim(ProviderClaim, Dev),
                    new Claim(ClaimTypes.Role, AdminRole),
                ], CookieAuthenticationDefaults.AuthenticationScheme);

                await http.SignInAsync(new ClaimsPrincipal(identity));
                return Results.LocalRedirect(redirect);
            }

            var live = http.RequestServices.GetRequiredService<LiveAuthSettings>().Current;
            AuthenticationProperties properties = live.Find(provider) is { Type: ProviderSettings.GitHubType } github
                ? new OAuthChallengeProperties { RedirectUri = redirect, Scope = [.. live.GitHubScopes(github)] }
                : new AuthenticationProperties { RedirectUri = redirect };
            return Results.Challenge(properties, [provider]);
        });

        app.MapPost("/auth/logout", async (HttpContext http, ILoggerFactory loggers) =>
        {
            if (http.User.Identity?.IsAuthenticated == true)
                loggers.CreateLogger(typeof(PortalAuth)).LogInformation("AUDIT {user} ({provider}) signed out", http.User.UserName(), http.User.Provider());
            await http.SignOutAsync(CookieAuthenticationDefaults.AuthenticationScheme);
            return Results.NoContent();
        });

        app.MapGet("/api/me", (ClaimsPrincipal user, LoginProviders providers) => Results.Json(new
        {
            signedIn = user.Identity?.IsAuthenticated == true,
            name = user.Identity?.Name,
            provider = user.FindFirst(ProviderClaim)?.Value,
            isAdmin = user.IsInRole(AdminRole),
            providers = providers.All,
        }));

        return app;
    }

    public static string? UserName(this ClaimsPrincipal user) => user.Identity?.Name;

    public static string? Provider(this ClaimsPrincipal user) => user.FindFirst(ProviderClaim)?.Value;

    /// <summary>
    ///  A path on this site to go back to after sign-in. Not //host or /\host, and no control
    ///  characters or spaces: browsers drop tabs and newlines from a URL, so "/&lt;tab&gt;/evil.example"
    ///  would arrive as "//evil.example".
    /// </summary>
    public static bool IsLocalUrl(string? url)
        => !string.IsNullOrEmpty(url) && url[0] == '/'
            && (url.Length == 1 || (url[1] != '/' && url[1] != '\\'))
            && !url.Any(c => char.IsControl(c) || char.IsWhiteSpace(c));

    /// <summary>
    ///  A request from this machine that no proxy passed on. A proxy on this machine (IIS out of
    ///  process, nginx, a dev server opened to the network) makes every request look local, and
    ///  with forwarded headers on, the client address is whatever the request says it is.
    /// </summary>
    public static bool IsDirectLocalRequest(HttpRequest request, System.Net.IPAddress? remote)
        => remote is not null && System.Net.IPAddress.IsLoopback(remote)
            && !request.Headers.ContainsKey("X-Forwarded-For")
            && !request.Headers.ContainsKey("X-Original-For")
            && !request.Headers.ContainsKey("Forwarded");

    /// <summary>Removes role claims, of the identity's role claim type and the standard one.</summary>
    internal static void StripRoles(ClaimsIdentity identity)
    {
        foreach (var claim in identity.Claims.Where(c => c.Type == ClaimTypes.Role || c.Type == identity.RoleClaimType).ToList())
            identity.TryRemoveClaim(claim);
    }
}
