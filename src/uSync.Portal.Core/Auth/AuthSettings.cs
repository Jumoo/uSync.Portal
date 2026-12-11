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

    /// <summary>
    ///  oidc: let Auth:Access <c>User</c> rules match preferred_username. Off by default: many
    ///  providers let people pick or change it (Auth0, Okta, Keycloak, a personal Microsoft
    ///  account). Only for a provider whose usernames its own admins hand out, such as a
    ///  single-tenant Entra ID (the UPN). A rule that also gives a Tenant doesn't need it.
    /// </summary>
    public bool TrustUsername { get; set; }

    /// <summary>
    ///  oidc: true for Entra ID's shared endpoints (common, organizations, consumers), where
    ///  anyone with any Microsoft account or tenant can sign in.
    /// </summary>
    public bool IsMultiTenant => Type == OidcType && Authority is { } a
        && System.Text.RegularExpressions.Regex.IsMatch(a, @"/(common|organizations|consumers)(/|$)", System.Text.RegularExpressions.RegexOptions.IgnoreCase);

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

    /// <summary>
    ///  github: the login (people can rename theirs, and someone else can then take it: prefer
    ///  Subject). oidc: preferred_username, only with the provider's TrustUsername or a Tenant.
    /// </summary>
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

    /// <summary>
    ///  oidc: a value in the token's roles claim, such as an Entra ID app role assigned to the
    ///  person (or to a group they're in) on the portal's app registration.
    /// </summary>
    public string? Role { get; set; }

    /// <summary>github: a team the user is a member of, as org/team-slug. Adds the read:org scope.</summary>
    public string? Team { get; set; }

    internal bool HasCondition => User is not null || Subject is not null || Email is not null
        || EmailDomain is not null || Tenant is not null || Org is not null || Role is not null || Team is not null;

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
        Role is null ? null : $"role {Role}",
        Team is null ? null : $"team {Team}",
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

    /// <summary>Settings that work but are weaker than they could be; logged at start-up.</summary>
    public IReadOnlyList<string> Warnings => _warnings;
    private readonly List<string> _warnings = [];

    public AuthSettings(IReadOnlyList<ProviderSettings> providers, IReadOnlyList<AccessRule> access)
    {
        Providers = providers;
        Access = access;
        Validate();
    }

    public ProviderSettings? Find(string key) => Providers.FirstOrDefault(p => p.Key == key);

    /// <summary>Whether any access rule for this provider is an Org rule, so sign-in must read the person's orgs.</summary>
    public bool NeedsOrgs(string providerKey) => Access.Any(r => r.Provider == providerKey && r.Org is not null);

    /// <summary>Whether any access rule for this provider is a Team rule, so sign-in must read the person's teams.</summary>
    public bool NeedsTeams(string providerKey) => Access.Any(r => r.Provider == providerKey && r.Team is not null);

    /// <summary>
    ///  The scopes a GitHub sign-in asks for under these rules: read:org only while an Org or
    ///  Team rule needs it, so people aren't asked for more than the rules use.
    /// </summary>
    public IReadOnlyList<string> GitHubScopes(ProviderSettings provider)
        => ["read:user", .. NeedsOrgs(provider.Key) || NeedsTeams(provider.Key) ? ["read:org"] : Array.Empty<string>(), .. provider.Scopes];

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
                TrustEmail = auth.GetValue<bool>("Oidc:TrustEmail"),
                TrustUsername = auth.GetValue<bool>("Oidc:TrustUsername"),
            });

        switchedOff.ExceptWith(providers.Select(p => p.Key));

        var access = auth.GetSection("Access").Get<List<AccessRule>>() ?? [];
        foreach (var rule in access)
            rule.Provider = rule.Provider.ToLowerInvariant();
        access.RemoveAll(rule => switchedOff.Contains(rule.Provider));

        // Auth:Admins, "provider:value": the provider's user name, or (oidc) a verified email.
        // Entries for a provider that isn't set up are skipped, as they always were. An oidc
        // address only matches as a verified email, unless the provider trusts its usernames.
        foreach (var entry in auth.GetSection("Admins").Get<string[]>() ?? [])
        {
            var colon = entry.IndexOf(':');
            if (colon <= 0 || colon == entry.Length - 1)
                throw new InvalidOperationException($"Auth:Admins entry '{entry}' should be provider:value, e.g. github:octocat.");

            var key = entry[..colon].ToLowerInvariant();
            var value = entry[(colon + 1)..];
            if (providers.FirstOrDefault(p => p.Key == key) is not { } adminProvider) continue;

            var oidcEmail = adminProvider.Type == ProviderSettings.OidcType && value.Contains('@');
            if (!oidcEmail || adminProvider.TrustUsername)
                access.Add(new AccessRule { Provider = key, User = value });
            if (oidcEmail)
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

            if (provider.Type == ProviderSettings.GitHubType && (rule.Email ?? rule.EmailDomain ?? rule.Tenant ?? rule.Role) is not null)
                throw Error($"Auth:Access ({rule}): GitHub rules can use User, Subject, Org or Team; GitHub sends no verified email, tenant or roles.");

            if (provider.Type == ProviderSettings.OidcType && (rule.Org ?? rule.Team) is not null)
                throw Error($"Auth:Access ({rule}): Org and Team are for GitHub providers. For OpenID Connect use Tenant, Role or EmailDomain.");

            if (rule.Team is { } team && team.Split('/') is not [{ Length: > 0 }, { Length: > 0 }])
                throw Error($"Auth:Access ({rule}): Team is org/team-slug, for example Jumoo/portal-admins.");

            if (provider.Type == ProviderSettings.GitHubType && rule.Anyone)
                throw Error($"Auth:Access ({rule}): Anyone on GitHub is everyone with a GitHub account. Use Org, Subject or User.");

            if (provider.Type == ProviderSettings.OidcType && rule.User is not null && rule.Tenant is null && !provider.TrustUsername)
                throw Error($"Auth:Access ({rule}): preferred_username isn't checked by most providers, so a User rule needs a Tenant, " +
                    $"or TrustUsername: true on Auth:Providers:{provider.Key} if its usernames are handed out by its admins. " +
                    "Subject (the sub claim) or a verified Email are safer.");

            if (provider.IsMultiTenant && rule.Tenant is null && rule.Subject is null)
                throw Error($"Auth:Access ({rule}): {provider.Authority} signs in any Microsoft account or tenant, " +
                    "so each rule needs a Tenant or a Subject.");

            if (provider.Type == ProviderSettings.GitHubType && rule.User is not null && rule.Subject is null)
                _warnings.Add($"Auth:Access ({rule}): GitHub logins can be renamed, and a freed login can be taken by someone else. " +
                    "Subject (the numeric user id, in the sign-in log line) always means the same person.");

            if (rule.Anyone)
                _warnings.Add($"Auth:Access ({rule}): everyone {provider.Name} signs in is an admin. Only for a provider that is already private.");
        }

        foreach (var p in Providers.Where(p => p.IsMultiTenant))
        {
            if (p.TrustEmail || p.TrustUsername)
                throw Error($"Auth:Providers:{p.Key}: {p.Authority} signs in any tenant, whose admins set their own users' email and username. " +
                    "TrustEmail and TrustUsername are only for a single tenant (use its tenant id in the Authority).");
        }

        foreach (var p in Providers.Where(p => p.Authority is { } a && a.StartsWith("http://", StringComparison.OrdinalIgnoreCase)))
            throw Error($"Auth:Providers:{p.Key}: the Authority must be https.");

        foreach (var p in Providers.Where(p => p.TrustEmail || p.TrustUsername))
            _warnings.Add($"Auth:Providers:{p.Key}: {(p.TrustEmail ? "TrustEmail" : "TrustUsername")} is on. Make sure only {p.Name}'s own admins can set users' " +
                $"{(p.TrustEmail ? "email addresses" : "usernames")}.");
    }

    private static InvalidOperationException Error(string message) => new(message);

    [GeneratedRegex("^[a-z0-9][a-z0-9-]*$")]
    private static partial Regex KeyPattern();
}
