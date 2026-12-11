using System.Security.Claims;

namespace uSync.Portal.Auth;

/// <summary>
///  Who gets in. Each provider's claims are first boiled down to a few portal claims
///  (<see cref="Normalize"/>), so the rules only ever see values the provider vouches for.
/// </summary>
public static class AccessRules
{
    public const string UserClaim = "urn:portal:user";
    public const string SubjectClaim = "urn:portal:subject";
    /// <summary>Only set for an address the provider says is verified (or one it is trusted for).</summary>
    public const string EmailClaim = "urn:portal:email";
    public const string TenantClaim = "urn:portal:tenant";
    /// <summary>GitHub organisations, one claim each; added when the provider's rules need them.</summary>
    public const string OrgClaim = "urn:portal:org";
    /// <summary>GitHub teams, as org/team-slug, one claim each; added when the provider's rules need them.</summary>
    public const string TeamClaim = "urn:portal:team";
    /// <summary>OIDC roles (Entra ID app roles), one claim each, from the token's roles claim.</summary>
    public const string RoleClaim = "urn:portal:role";

    /// <summary>Adds the portal claims for a signed-in identity, from the provider's own claims.</summary>
    public static void Normalize(ClaimsIdentity identity, ProviderSettings provider)
    {
        string? user, subject, email = null, tenant = null;

        if (provider.Type == ProviderSettings.GitHubType)
        {
            user = identity.FindFirst(ClaimTypes.Name)?.Value;
            subject = identity.FindFirst(ClaimTypes.NameIdentifier)?.Value;
        }
        else
        {
            user = identity.FindFirst("preferred_username")?.Value;
            subject = identity.FindFirst("sub")?.Value;
            tenant = identity.FindFirst("tid")?.Value;

            // app roles assigned on the provider's side; copied to portal claims, since the
            // provider's own role claims are stripped so they can't grant the portal's admin role.
            foreach (var role in identity.FindAll("roles").Select(c => c.Value).ToList())
                Add(identity, RoleClaim, role);

            var verified = string.Equals(identity.FindFirst("email_verified")?.Value, "true", StringComparison.OrdinalIgnoreCase);
            if (verified || provider.TrustEmail)
                email = identity.FindFirst("email")?.Value;

            // something readable for the header and the audit log, when the provider sends no name.
            if (identity.Name is null && (user ?? email ?? subject) is { } fallback)
                identity.AddClaim(new Claim(identity.NameClaimType, fallback));
        }

        Add(identity, UserClaim, user);
        Add(identity, SubjectClaim, subject);
        Add(identity, EmailClaim, email);
        Add(identity, TenantClaim, tenant);
    }

    /// <summary>The first rule for this provider that lets the identity in, or null.</summary>
    public static AccessRule? Match(IEnumerable<AccessRule> rules, string provider, ClaimsIdentity identity)
        => rules.FirstOrDefault(rule => rule.Provider == provider && Matches(rule, identity));

    private static bool Matches(AccessRule rule, ClaimsIdentity identity)
    {
        if (rule.Anyone) return true;

        var email = identity.FindFirst(EmailClaim)?.Value;

        return Is(rule.User, identity.FindFirst(UserClaim)?.Value)
            && (rule.Subject is null || rule.Subject == identity.FindFirst(SubjectClaim)?.Value)
            && Is(rule.Email, email)
            && (rule.EmailDomain is null || (email is not null && Domain(email) is { } domain
                && string.Equals(domain, rule.EmailDomain.TrimStart('@'), StringComparison.OrdinalIgnoreCase)))
            && Is(rule.Tenant, identity.FindFirst(TenantClaim)?.Value)
            && Has(identity, OrgClaim, rule.Org)
            && Has(identity, TeamClaim, rule.Team)
            && Has(identity, RoleClaim, rule.Role);
    }

    /// <summary>A condition that isn't set always matches; one that is needs one of the claims of that type.</summary>
    private static bool Has(ClaimsIdentity identity, string type, string? wanted)
        => wanted is null || identity.FindAll(type).Any(c => string.Equals(c.Value, wanted, StringComparison.OrdinalIgnoreCase));

    /// <summary>A condition that isn't set always matches; one that is needs the claim, compared ignoring case.</summary>
    private static bool Is(string? wanted, string? actual)
        => wanted is null || (actual is not null && string.Equals(wanted, actual, StringComparison.OrdinalIgnoreCase));

    private static string? Domain(string email)
    {
        var at = email.LastIndexOf('@');
        return at > 0 && at < email.Length - 1 ? email[(at + 1)..] : null;
    }

    private static void Add(ClaimsIdentity identity, string type, string? value)
    {
        if (value is { Length: > 0 } && !identity.HasClaim(type, value))
            identity.AddClaim(new Claim(type, value));
    }
}
