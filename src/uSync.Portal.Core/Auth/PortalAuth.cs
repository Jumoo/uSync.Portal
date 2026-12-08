using System.Net.Http.Headers;
using System.Security.Claims;
using System.Text.Json;

using Microsoft.AspNetCore.Authentication;
using Microsoft.AspNetCore.Authentication.Cookies;
using Microsoft.AspNetCore.Authentication.OAuth;
using Microsoft.AspNetCore.Authentication.OpenIdConnect;

namespace uSync.Portal.Auth;

/// <summary>
///  Sign-in for the portal: a cookie session, started by GitHub OAuth and/or any
///  OpenID Connect provider, with an allow list of admins in config.
/// </summary>
/// <remarks>
///  Anyone the provider knows can sign in; only the people in Auth:Admins get the
///  admin role, and every /api/sites call needs it.
/// </remarks>
public static class PortalAuth
{
    public const string AdminPolicy = "admin";
    public const string AdminRole = "admin";
    public const string ProviderClaim = "urn:dashboard:provider";

    public const string GitHub = "github";
    public const string Oidc = "oidc";
    public const string Dev = "dev";

    public record LoginProvider(string Id, string Name);

    public static WebApplicationBuilder AddPortalAuth(this WebApplicationBuilder builder)
    {
        var config = builder.Configuration.GetSection("Auth");
        var providers = new List<LoginProvider>();

        var auth = builder.Services
            .AddAuthentication(CookieAuthenticationDefaults.AuthenticationScheme)
            .AddCookie(options =>
            {
                options.Cookie.Name = "uds.auth";
                options.Cookie.HttpOnly = true;
                options.Cookie.SameSite = SameSiteMode.Strict;
                options.Cookie.SecurePolicy = builder.Environment.IsDevelopment()
                    ? CookieSecurePolicy.SameAsRequest
                    : CookieSecurePolicy.Always;
                options.ExpireTimeSpan = TimeSpan.FromHours(8);
                options.SlidingExpiration = true;

                // the front end is a single page: answer with status codes, never redirect.
                options.Events.OnRedirectToLogin = ctx => { ctx.Response.StatusCode = 401; return Task.CompletedTask; };
                options.Events.OnRedirectToAccessDenied = ctx => { ctx.Response.StatusCode = 403; return Task.CompletedTask; };
                options.Events.OnSigningIn = ctx => { AddRoles(ctx, config); return Task.CompletedTask; };
            });

        if (config["GitHub:ClientId"] is { Length: > 0 } githubId)
        {
            providers.Add(new LoginProvider(GitHub, "GitHub"));
            auth.AddOAuth(GitHub, "GitHub", options =>
            {
                options.ClientId = githubId;
                options.ClientSecret = config["GitHub:ClientSecret"] ?? string.Empty;
                options.CallbackPath = "/signin-github";
                options.AuthorizationEndpoint = "https://github.com/login/oauth/authorize";
                options.TokenEndpoint = "https://github.com/login/oauth/access_token";
                options.UserInformationEndpoint = "https://api.github.com/user";
                options.Scope.Add("read:user");
                options.UsePkce = true;

                options.ClaimActions.MapJsonKey(ClaimTypes.NameIdentifier, "id");
                options.ClaimActions.MapJsonKey(ClaimTypes.Name, "login");
                options.ClaimActions.MapJsonKey("urn:github:name", "name");

                options.Events.OnCreatingTicket = async ctx =>
                {
                    using var request = new HttpRequestMessage(HttpMethod.Get, ctx.Options.UserInformationEndpoint);
                    request.Headers.Authorization = new AuthenticationHeaderValue("Bearer", ctx.AccessToken);
                    request.Headers.Accept.ParseAdd("application/vnd.github+json");
                    request.Headers.UserAgent.ParseAdd("usync-portal");

                    using var response = await ctx.Backchannel.SendAsync(request, ctx.HttpContext.RequestAborted);
                    response.EnsureSuccessStatusCode();
                    using var user = JsonDocument.Parse(await response.Content.ReadAsStringAsync(ctx.HttpContext.RequestAborted));
                    ctx.RunClaimActions(user.RootElement);
                    ctx.Identity?.AddClaim(new Claim(ProviderClaim, GitHub));
                };
            });
        }

        if (config["Oidc:Authority"] is { Length: > 0 } authority)
        {
            var name = config["Oidc:DisplayName"] is { Length: > 0 } n ? n : "OpenID Connect";
            providers.Add(new LoginProvider(Oidc, name));
            auth.AddOpenIdConnect(Oidc, name, options =>
            {
                options.Authority = authority;
                options.ClientId = config["Oidc:ClientId"];
                options.ClientSecret = config["Oidc:ClientSecret"];
                options.CallbackPath = "/signin-oidc";
                options.ResponseType = "code";
                options.UsePkce = true;
                options.MapInboundClaims = false;
                options.SaveTokens = false;
                options.Scope.Clear();
                options.Scope.Add("openid");
                options.Scope.Add("profile");
                options.Scope.Add("email");
                options.TokenValidationParameters.NameClaimType = "name";
                options.Events.OnTokenValidated = ctx =>
                {
                    (ctx.Principal?.Identity as ClaimsIdentity)?.AddClaim(new Claim(ProviderClaim, Oidc));
                    return Task.CompletedTask;
                };
            });
        }

        var devLogin = builder.Environment.IsDevelopment() && config.GetValue<bool>("DevLogin") && providers.Count == 0;
        if (devLogin)
            providers.Add(new LoginProvider(Dev, "Local developer"));

        if (providers.Count == 0)
            throw new InvalidOperationException(
                "No login provider is set up. Set Auth:GitHub:ClientId or Auth:Oidc:Authority (see README).");

        builder.Services.AddSingleton(new LoginProviders(providers));
        builder.Services.AddAuthorizationBuilder()
            .AddPolicy(AdminPolicy, policy => policy.RequireAuthenticatedUser().RequireRole(AdminRole));

        return builder;
    }

    public class LoginProviders(IReadOnlyList<LoginProvider> all)
    {
        public IReadOnlyList<LoginProvider> All { get; } = all;
        public bool Has(string id) => All.Any(p => p.Id == id);
    }

    /// <summary>
    ///  Runs once, as the session cookie is issued: tags the provider and grants admin
    ///  to the people listed in Auth:Admins.
    /// </summary>
    private static void AddRoles(CookieSigningInContext ctx, IConfigurationSection config)
    {
        if (ctx.Principal?.Identity is not ClaimsIdentity identity) return;

        var provider = identity.FindFirst(ProviderClaim)?.Value;
        if (provider is null || identity.HasClaim(ClaimTypes.Role, AdminRole)) return;

        var admins = config.GetSection("Admins").Get<string[]>() ?? [];
        if (AdminKeys(identity, provider).Any(key => admins.Contains(key, StringComparer.OrdinalIgnoreCase)))
            identity.AddClaim(new Claim(ClaimTypes.Role, AdminRole));
    }

    /// <summary>
    ///  The values an admin entry can match. Only identifiers the provider controls,
    ///  never a display name the user can set.
    /// </summary>
    private static IEnumerable<string> AdminKeys(ClaimsIdentity identity, string provider)
    {
        switch (provider)
        {
            case GitHub:
                if (identity.FindFirst(ClaimTypes.Name)?.Value is { } login) yield return $"github:{login}";
                break;
            case Oidc:
                if (identity.FindFirst("preferred_username")?.Value is { } upn) yield return $"oidc:{upn}";
                if (identity.FindFirst("email")?.Value is { } email) yield return $"oidc:{email}";
                break;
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
                // Development only, and only for requests from this machine.
                if (http.Connection.RemoteIpAddress is not { } ip || !System.Net.IPAddress.IsLoopback(ip))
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

            return Results.Challenge(new AuthenticationProperties { RedirectUri = redirect }, [provider]);
        });

        app.MapPost("/auth/logout", async (HttpContext http) =>
        {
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

    private static bool IsLocalUrl(string? url)
        => !string.IsNullOrEmpty(url) && url[0] == '/' && (url.Length == 1 || (url[1] != '/' && url[1] != '\\'));
}
