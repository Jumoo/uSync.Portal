using System.Globalization;
using System.Security.Claims;

using Microsoft.Extensions.Primitives;

namespace uSync.Portal.Auth;

/// <summary>
///  How long a session lasts, and the switch that ends them all. Read from Auth on every
///  request, so a change to appsettings.json or user secrets applies without a restart.
/// </summary>
/// <param name="MaxAge">from sign-in, however active the session (Auth:MaxSessionHours, default 12)</param>
/// <param name="Version">
///  Auth:SessionVersion: each session remembers the value it started with, and ends when it
///  changes. Change it to sign everyone out.
/// </param>
public record SessionRules(TimeSpan MaxAge, string Version)
{
    public const int DefaultIdleHours = 8;
    public const int DefaultMaxHours = 12;

    public static SessionRules Read(IConfiguration auth)
        => new(TimeSpan.FromHours(Hours(auth, "MaxSessionHours", DefaultMaxHours)), auth["SessionVersion"] ?? string.Empty);

    /// <summary>How long an idle session lasts (Auth:SessionHours, default 8): the cookie's sliding expiry.</summary>
    public static TimeSpan IdleTimeout(IConfiguration auth)
        => TimeSpan.FromHours(Hours(auth, "SessionHours", DefaultIdleHours));

    private static double Hours(IConfiguration auth, string key, int fallback)
        => auth.GetValue<double?>(key) is { } hours && hours > 0 ? hours : fallback;
}

/// <summary>
///  The sign-in settings as they are now. Providers are fixed at start-up (each is an
///  authentication handler); Auth:Access is read again whenever the configuration changes, so
///  taking someone's rule out ends their session on their next request, without a restart.
/// </summary>
public sealed class LiveAuthSettings : IDisposable
{
    private readonly AuthSettings _startup;
    private readonly IConfigurationSection _auth;
    private readonly ILogger _logger;
    private readonly IDisposable _subscription;
    private volatile AuthSettings _current;

    public LiveAuthSettings(AuthSettings startup, IConfiguration configuration, ILogger<LiveAuthSettings> logger)
    {
        _startup = startup;
        _current = startup;
        _auth = configuration.GetSection("Auth");
        _logger = logger;
        _subscription = ChangeToken.OnChange(configuration.GetReloadToken, Reload);
    }

    public AuthSettings Current => _current;

    public SessionRules Session => SessionRules.Read(_auth);

    internal void Reload()
    {
        try
        {
            var fresh = AuthSettings.Read(_auth);
            var next = new AuthSettings(_startup.Providers, fresh.Access.Where(r => _startup.Find(r.Provider) is not null).ToList());
            if (Describe(next) == Describe(_current)) return;

            _current = next;
            _logger.LogWarning("AUDIT Auth:Access reloaded: {rules}", Describe(next));
            if (fresh.Providers.Select(p => p.Key).Except(_startup.Providers.Select(p => p.Key)).Any())
                _logger.LogWarning("Auth:Providers changed: a new sign-in provider needs a restart");
        }
        catch (InvalidOperationException ex)
        {
            _logger.LogError("Auth settings changed but aren't valid, so the previous access rules stay: {error}", ex.Message);
        }
    }

    private static string Describe(AuthSettings settings)
        => settings.Access.Count == 0 ? "(none)" : string.Join("; ", settings.Access.Select(r => r.ToString()));

    public void Dispose() => _subscription.Dispose();
}

public static class PortalSessions
{
    public const string SignedInClaim = "urn:portal:signed-in";
    public const string VersionClaim = "urn:portal:session-version";

    /// <summary>Stamps a new session with when it started and the session version it started under.</summary>
    public static void Stamp(ClaimsIdentity identity, SessionRules rules, DateTimeOffset now)
    {
        foreach (var claim in identity.Claims.Where(c => c.Type is SignedInClaim or VersionClaim).ToList())
            identity.TryRemoveClaim(claim);
        identity.AddClaim(new Claim(SignedInClaim, now.ToUnixTimeSeconds().ToString(CultureInfo.InvariantCulture)));
        identity.AddClaim(new Claim(VersionClaim, rules.Version));
    }

    /// <summary>
    ///  Why a session cookie no longer stands with the settings the portal runs with now, or
    ///  null if it does: too old, signed out by Auth:SessionVersion, its provider gone (the dev
    ///  login only while it's on), or an admin no rule matches any more.
    /// </summary>
    public static string? Problem(ClaimsPrincipal principal, AuthSettings settings, bool devLoginEnabled, SessionRules rules, DateTimeOffset now)
    {
        if (principal.Identity is not ClaimsIdentity identity) return "no identity";

        if (!long.TryParse(identity.FindFirst(SignedInClaim)?.Value, NumberStyles.None, CultureInfo.InvariantCulture, out var signedIn))
            return "it has no sign-in time";
        if (now - DateTimeOffset.FromUnixTimeSeconds(signedIn) > rules.MaxAge)
            return $"it is older than {rules.MaxAge.TotalHours:0.##} hours";
        if (identity.FindFirst(VersionClaim)?.Value != rules.Version)
            return "Auth:SessionVersion has changed";

        var key = identity.FindFirst(PortalAuth.ProviderClaim)?.Value;
        if (key == PortalAuth.Dev) return devLoginEnabled ? null : "the dev login is off";
        if (key is null || settings.Find(key) is null) return $"its sign-in provider '{key}' isn't set up";

        return principal.IsInRole(PortalAuth.AdminRole) && AccessRules.Match(settings.Access, key, identity) is null
            ? "no access rule matches it any more"
            : null;
    }
}
