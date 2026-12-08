using System.Text.RegularExpressions;

namespace uSync.Portal.Auth;

/// <summary>A sign-in provider from Auth:Providers:{key}.</summary>
public class ProviderSettings
{
    public const string OidcType = "oidc";
    public const string GitHubType = "github";

    /// <summary>The key under Auth:Providers: the login URL's ?provider= and the prefix in Auth:Admins.</summary>
    public string Key { get; set; } = string.Empty;

    /// <summary>"oidc" (any OpenID Connect provider) or "github".</summary>
    public string Type { get; set; } = OidcType;

    public string? DisplayName { get; set; }
    public string? ClientId { get; set; }
    public string? ClientSecret { get; set; }

    /// <summary>oidc: the issuer, which serves /.well-known/openid-configuration.</summary>
    public string? Authority { get; set; }

    /// <summary>Scopes on top of the defaults (oidc: openid profile email; github: read:user).</summary>
    public string[] Scopes { get; set; } = [];

    /// <summary>
    ///  oidc: treat the email claim as verified even without email_verified. Only for a provider
    ///  that controls its users' addresses, such as a single-tenant Entra ID.
    /// </summary>
    public bool TrustEmail { get; set; }

    /// <summary>Defaults to /signin-{key}. The provider's app registration needs https://host + this.</summary>
    public string? CallbackPath { get; set; }

    public string Name => DisplayName is { Length: > 0 } ? DisplayName : Type == GitHubType ? "GitHub" : Key;
    public string Callback => CallbackPath is { Length: > 0 } ? CallbackPath : $"/signin-{Key}";
}

/// <summary>
///  One entry in Auth:Access. A person is let in when any rule matches; within a rule every
///  condition given must match.
/// </summary>
public class AccessRule
{
    /// <summary>The provider key this rule trusts. Required.</summary>
    public string Provider { get; set; } = string.Empty;

    /// <summary>Everyone the provider signs in. Only for a provider that is already private (a single-tenant Entra ID).</summary>
    public bool Anyone { get; set; }

    /// <summary>github: the login. oidc: preferred_username.</summary>
    public string? User { get; set; }

    /// <summary>The provider's stable id: github's numeric user id, oidc's sub.</summary>
    public string? Subject { get; set; }

    /// <summary>oidc: a verified email address.</summary>
    public string? Email { get; set; }

    /// <summary>oidc: the domain of a verified email address, e.g. jumoo.co.uk (exact, no subdomains).</summary>
    public string? EmailDomain { get; set; }

    /// <summary>oidc: the tid claim (Entra ID tenant id).</summary>
    public string? Tenant { get; set; }

    /// <summary>github: an organisation the user is an active member of. Adds the read:org scope.</summary>
    public string? Org { get; set; }

    internal bool HasCondition => User is not null || Subject is not null || Email is not null
        || EmailDomain is not null || Tenant is not null || Org is not null;

    public override string ToString() => string.Join(", ", new[]
    {
        $"provider {Provider}",
        Anyone ? "anyone" : null,
        User is null ? null : $"user {User}",
        Subject is null ? null : $"subject {Subject}",
        Email is null ? null : $"email {Email}",
        EmailDomain is null ? null : $"email domain {EmailDomain}",
        Tenant is null ? null : $"tenant {Tenant}",
        Org is null ? null : $"org {Org}",
    }.Where(s => s is not null));
}

/// <summary>
///  Auth:Providers and Auth:Access, read once at start-up and checked, plus the older
///  Auth:GitHub, Auth:Oidc and Auth:Admins settings, which still work.
/// </summary>
public partial class AuthSettings
{
    public IReadOnlyList<ProviderSettings> Providers { get; }
    public IReadOnlyList<AccessRule> Access { get; }

    public AuthSettings(IReadOnlyList<ProviderSettings> providers, IReadOnlyList<AccessRule> access)
    {
        Providers = providers;
        Access = access;
        Validate();
    }

    public ProviderSettings? Find(string key) => Providers.FirstOrDefault(p => p.Key == key);

    public static AuthSettings Read(IConfigurationSection auth)
    {
        var providers = new List<ProviderSettings>();
        // providers named in settings but with no ClientId yet: switched off, along with their rules.
        var switchedOff = new HashSet<string>();
        foreach (var section in auth.GetSection("Providers").GetChildren())
        {
            var provider = section.Get<ProviderSettings>() ?? new ProviderSettings();
            provider.Key = section.Key.ToLowerInvariant();
            provider.Type = provider.Type.ToLowerInvariant();
            if (provider.ClientId is { Length: > 0 }) providers.Add(provider);
            else switchedOff.Add(provider.Key);
        }

        // the original single-provider settings, kept so existing setups carry on.
        if (auth["GitHub:ClientId"] is { Length: > 0 } githubId && !providers.Any(p => p.Key == "github"))
            providers.Add(new ProviderSettings
            {
                Key = "github", Type = ProviderSettings.GitHubType,
                ClientId = githubId, ClientSecret = auth["GitHub:ClientSecret"],
            });

        if (auth["Oidc:Authority"] is { Length: > 0 } authority && !providers.Any(p => p.Key == "oidc"))
            providers.Add(new ProviderSettings
            {
                Key = "oidc", Type = ProviderSettings.OidcType, Authority = authority,
                DisplayName = auth["Oidc:DisplayName"] is { Length: > 0 } n ? n : "OpenID Connect",
                ClientId = auth["Oidc:ClientId"], ClientSecret = auth["Oidc:ClientSecret"],
            });

        switchedOff.ExceptWith(providers.Select(p => p.Key));

        var access = auth.GetSection("Access").Get<List<AccessRule>>() ?? [];
        foreach (var rule in access)
            rule.Provider = rule.Provider.ToLowerInvariant();
        access.RemoveAll(rule => switchedOff.Contains(rule.Provider));

        // Auth:Admins, "provider:value": the provider's user name, or (oidc) a verified email.
        // Entries for a provider that isn't set up are skipped, as they always were.
        foreach (var entry in auth.GetSection("Admins").Get<string[]>() ?? [])
        {
            var colon = entry.IndexOf(':');
            if (colon <= 0 || colon == entry.Length - 1)
                throw new InvalidOperationException($"Auth:Admins entry '{entry}' should be provider:value, e.g. github:octocat.");

            var key = entry[..colon].ToLowerInvariant();
            var value = entry[(colon + 1)..];
            if (!providers.Any(p => p.Key == key)) continue;
            access.Add(new AccessRule { Provider = key, User = value });
            if (value.Contains('@') && providers.FirstOrDefault(p => p.Key == key)?.Type == ProviderSettings.OidcType)
                access.Add(new AccessRule { Provider = key, Email = value });
        }

        return new AuthSettings(providers, access);
    }

    /// <summary>Settings mistakes stop the app starting, rather than letting the wrong people in.</summary>
    private void Validate()
    {
        foreach (var p in Providers)
        {
            if (!KeyPattern().IsMatch(p.Key) || p.Key == PortalAuth.Dev)
                throw Error($"Auth:Providers:{p.Key}: keys are lower case letters, digits and dashes, and not 'dev'.");

            switch (p.Type)
            {
                case ProviderSettings.OidcType when p.Authority is not { Length: > 0 }:
                    throw Error($"Auth:Providers:{p.Key}: an oidc provider needs an Authority.");
                case ProviderSettings.GitHubType when p.ClientSecret is not { Length: > 0 }:
                    throw Error($"Auth:Providers:{p.Key}: a GitHub provider needs a ClientSecret (user secrets or an environment variable).");
                case ProviderSettings.OidcType or ProviderSettings.GitHubType:
                    break;
                default:
                    throw Error($"Auth:Providers:{p.Key}: unknown Type '{p.Type}' (use oidc or github).");
            }
        }

        foreach (var duplicate in Providers.GroupBy(p => p.Callback, StringComparer.OrdinalIgnoreCase).Where(g => g.Count() > 1))
            throw Error($"Auth:Providers: {string.Join(" and ", duplicate.Select(p => p.Key))} share the callback {duplicate.Key}.");

        foreach (var rule in Access)
        {
            var provider = Find(rule.Provider)
                ?? throw Error($"Auth:Access ({rule}): there's no sign-in provider '{rule.Provider}'. Set up: {string.Join(", ", Providers.Select(p => p.Key))}.");

            if (rule.Anyone == rule.HasCondition)
                throw Error($"Auth:Access ({rule}): give either Anyone: true or at least one condition.");

            if (provider.Type == ProviderSettings.GitHubType && (rule.Email ?? rule.EmailDomain ?? rule.Tenant) is not null)
                throw Error($"Auth:Access ({rule}): GitHub rules can use User, Subject or Org; GitHub sends no verified email or tenant.");

            if (provider.Type == ProviderSettings.OidcType && rule.Org is not null)
                throw Error($"Auth:Access ({rule}): Org is for GitHub providers. For OpenID Connect use Tenant or EmailDomain.");
        }
    }

    private static InvalidOperationException Error(string message) => new(message);

    [GeneratedRegex("^[a-z0-9][a-z0-9-]*$")]
    private static partial Regex KeyPattern();
}
