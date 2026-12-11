using System.Security.Claims;

using Microsoft.Extensions.Configuration;

using uSync.Portal.Auth;

namespace uSync.Portal.Core.Tests;

public class AccessRulesTests
{
    private static AuthSettings Settings(params (string key, string? value)[] values)
        => AuthSettings.Read(new ConfigurationBuilder()
            .AddInMemoryCollection(values.Select(v => new KeyValuePair<string, string?>(v.key, v.value)))
            .Build()
            .GetSection("Auth"));

    private static readonly (string, string?)[] Google =
    [
        ("Auth:Providers:google:Type", "oidc"),
        ("Auth:Providers:google:Authority", "https://accounts.google.com"),
        ("Auth:Providers:google:ClientId", "id"),
    ];

    private static readonly (string, string?)[] GitHub =
    [
        ("Auth:Providers:github:Type", "github"),
        ("Auth:Providers:github:ClientId", "id"),
        ("Auth:Providers:github:ClientSecret", "secret"),
    ];

    private static ClaimsIdentity Oidc(AuthSettings settings, string key, params (string type, string value)[] claims)
    {
        var identity = new ClaimsIdentity(claims.Select(c => new Claim(c.type, c.value)), "test", "name", "role");
        AccessRules.Normalize(identity, settings.Find(key)!);
        return identity;
    }

    private static ClaimsIdentity GitHubUser(AuthSettings settings, string login, string id, params string[] orgs)
    {
        var identity = new ClaimsIdentity(
            [new Claim(ClaimTypes.Name, login), new Claim(ClaimTypes.NameIdentifier, id), .. orgs.Select(o => new Claim(AccessRules.OrgClaim, o))],
            "test");
        AccessRules.Normalize(identity, settings.Find("github")!);
        return identity;
    }

    private static bool Allowed(AuthSettings settings, string key, ClaimsIdentity identity)
        => AccessRules.Match(settings.Access, key, identity) is not null;

    [Fact]
    public void EmailDomain_needs_a_verified_email()
    {
        var settings = Settings([.. Google, ("Auth:Access:0:Provider", "google"), ("Auth:Access:0:EmailDomain", "example.com")]);

        Assert.True(Allowed(settings, "google", Oidc(settings, "google", ("sub", "1"), ("email", "sam@example.com"), ("email_verified", "true"))));
        Assert.False(Allowed(settings, "google", Oidc(settings, "google", ("sub", "1"), ("email", "sam@example.com"))));
        Assert.False(Allowed(settings, "google", Oidc(settings, "google", ("sub", "1"), ("email", "sam@example.com"), ("email_verified", "false"))));
    }

    [Fact]
    public void EmailDomain_is_exact()
    {
        var settings = Settings([.. Google, ("Auth:Access:0:Provider", "google"), ("Auth:Access:0:EmailDomain", "example.com")]);

        Assert.False(Allowed(settings, "google", Oidc(settings, "google", ("email", "x@evil-example.com"), ("email_verified", "True"))));
        Assert.False(Allowed(settings, "google", Oidc(settings, "google", ("email", "x@example.com.evil.com"), ("email_verified", "True"))));
        Assert.False(Allowed(settings, "google", Oidc(settings, "google", ("email", "x@sub.example.com"), ("email_verified", "True"))));
        Assert.True(Allowed(settings, "google", Oidc(settings, "google", ("email", "x@EXAMPLE.com"), ("email_verified", "True"))));
    }

    [Fact]
    public void TrustEmail_counts_an_unflagged_email()
    {
        var settings = Settings([.. Google, ("Auth:Providers:google:TrustEmail", "true"),
            ("Auth:Access:0:Provider", "google"), ("Auth:Access:0:Email", "sam@example.com")]);

        Assert.True(Allowed(settings, "google", Oidc(settings, "google", ("email", "sam@example.com"))));
    }

    [Fact]
    public void A_rule_only_trusts_its_own_provider()
    {
        var settings = Settings([.. Google, .. GitHub, ("Auth:Access:0:Provider", "github"), ("Auth:Access:0:User", "samexample")]);

        Assert.True(Allowed(settings, "github", GitHubUser(settings, "SamExample", "42")));
        Assert.False(Allowed(settings, "google", Oidc(settings, "google", ("preferred_username", "samexample"))));
    }

    [Fact]
    public void Every_condition_in_a_rule_must_match()
    {
        var settings = Settings([.. Google, ("Auth:Access:0:Provider", "google"),
            ("Auth:Access:0:Tenant", "t1"), ("Auth:Access:0:EmailDomain", "example.com")]);

        Assert.True(Allowed(settings, "google", Oidc(settings, "google", ("tid", "t1"), ("email", "a@example.com"), ("email_verified", "true"))));
        Assert.False(Allowed(settings, "google", Oidc(settings, "google", ("tid", "t2"), ("email", "a@example.com"), ("email_verified", "true"))));
        Assert.False(Allowed(settings, "google", Oidc(settings, "google", ("tid", "t1"))));
    }

    [Fact]
    public void GitHub_org_and_subject_rules()
    {
        var settings = Settings([.. GitHub,
            ("Auth:Access:0:Provider", "github"), ("Auth:Access:0:Org", "Jumoo"),
            ("Auth:Access:1:Provider", "github"), ("Auth:Access:1:Subject", "99")]);

        Assert.True(Allowed(settings, "github", GitHubUser(settings, "someone", "1", "jumoo")));
        Assert.True(Allowed(settings, "github", GitHubUser(settings, "renamed", "99")));
        Assert.False(Allowed(settings, "github", GitHubUser(settings, "someone", "1", "other")));
    }

    [Fact]
    public void Anyone_lets_everyone_from_that_provider_in()
    {
        var settings = Settings([.. Google, ("Auth:Access:0:Provider", "google"), ("Auth:Access:0:Anyone", "true")]);
        Assert.True(Allowed(settings, "google", Oidc(settings, "google", ("sub", "x"))));
    }

    [Fact]
    public void Old_settings_still_work()
    {
        var settings = Settings(
            ("Auth:GitHub:ClientId", "id"), ("Auth:GitHub:ClientSecret", "secret"),
            ("Auth:Oidc:Authority", "https://login.microsoftonline.com/t/v2.0"), ("Auth:Oidc:ClientId", "id"),
            ("Auth:Admins:0", "github:SamExample"), ("Auth:Admins:1", "oidc:sam@example.com"));

        Assert.Equal(["github", "oidc"], settings.Providers.Select(p => p.Key));
        Assert.Equal("/signin-github", settings.Find("github")!.Callback);
        Assert.Equal("/signin-oidc", settings.Find("oidc")!.Callback);
        Assert.True(Allowed(settings, "github", GitHubUser(settings, "samexample", "1")));
        // an address in Auth:Admins is a verified email, not a username anyone could pick.
        Assert.False(Allowed(settings, "oidc", Oidc(settings, "oidc", ("preferred_username", "sam@example.com"))));
        Assert.True(Allowed(settings, "oidc", Oidc(settings, "oidc", ("email", "sam@example.com"), ("email_verified", "true"))));
    }

    [Fact]
    public void Old_oidc_admins_can_match_the_username_when_the_provider_is_trusted_for_it()
    {
        var settings = Settings(
            ("Auth:Oidc:Authority", "https://login.microsoftonline.com/t/v2.0"), ("Auth:Oidc:ClientId", "id"), ("Auth:Oidc:TrustUsername", "true"),
            ("Auth:Admins:0", "oidc:sam@example.com"));

        Assert.True(Allowed(settings, "oidc", Oidc(settings, "oidc", ("preferred_username", "sam@example.com"))));
    }

    [Fact]
    public void Oidc_user_rules_need_a_trusted_username_or_a_tenant()
    {
        var error = Assert.Throws<InvalidOperationException>(() => Settings([.. Google, ("Auth:Access:0:Provider", "google"), ("Auth:Access:0:User", "kev")]));
        Assert.Contains("TrustUsername", error.Message);

        var trusted = Settings([.. Google, ("Auth:Providers:google:TrustUsername", "true"), ("Auth:Access:0:Provider", "google"), ("Auth:Access:0:User", "kev")]);
        Assert.True(Allowed(trusted, "google", Oidc(trusted, "google", ("preferred_username", "kev"))));
        Assert.Contains(trusted.Warnings, w => w.Contains("TrustUsername"));

        var tenant = Settings([.. Google, ("Auth:Access:0:Provider", "google"), ("Auth:Access:0:User", "kev"), ("Auth:Access:0:Tenant", "t1")]);
        Assert.True(Allowed(tenant, "google", Oidc(tenant, "google", ("preferred_username", "kev"), ("tid", "t1"))));
        Assert.False(Allowed(tenant, "google", Oidc(tenant, "google", ("preferred_username", "kev"), ("tid", "t2"))));
    }

    private static readonly (string, string?)[] EntraCommon =
    [
        ("Auth:Providers:ms:Type", "oidc"),
        ("Auth:Providers:ms:Authority", "https://login.microsoftonline.com/common/v2.0"),
        ("Auth:Providers:ms:ClientId", "id"),
    ];

    [Theory]
    [InlineData("Auth:Access:0:Anyone", "true")]
    [InlineData("Auth:Access:0:EmailDomain", "example.com")]
    public void Multi_tenant_entra_rules_need_a_tenant_or_subject(string key, string value)
    {
        var error = Assert.Throws<InvalidOperationException>(() => Settings([.. EntraCommon, ("Auth:Access:0:Provider", "ms"), (key, value)]));
        Assert.Contains("Tenant or a Subject", error.Message);

    }

    [Fact]
    public void Multi_tenant_entra_rules_with_a_tenant_are_fine()
        => Settings([.. EntraCommon, ("Auth:Access:0:Provider", "ms"), ("Auth:Access:0:EmailDomain", "example.com"), ("Auth:Access:0:Tenant", "t1")]);

    [Theory]
    [InlineData("TrustEmail")]
    [InlineData("TrustUsername")]
    public void Multi_tenant_entra_cannot_trust_email_or_username(string setting)
    {
        var error = Assert.Throws<InvalidOperationException>(() => Settings([.. EntraCommon, ($"Auth:Providers:ms:{setting}", "true")]));
        Assert.Contains("single tenant", error.Message);
    }

    [Fact]
    public void Anyone_on_github_is_refused()
    {
        var error = Assert.Throws<InvalidOperationException>(() => Settings([.. GitHub, ("Auth:Access:0:Provider", "github"), ("Auth:Access:0:Anyone", "true")]));
        Assert.Contains("everyone with a GitHub account", error.Message);
    }

    [Fact]
    public void GitHub_login_rules_warn_that_logins_can_change()
    {
        Assert.Contains(Settings([.. GitHub, ("Auth:Access:0:Provider", "github"), ("Auth:Access:0:User", "octocat")]).Warnings,
            w => w.Contains("renamed"));
        Assert.Empty(Settings([.. GitHub, ("Auth:Access:0:Provider", "github"), ("Auth:Access:0:Subject", "583231")]).Warnings);
    }

    [Fact]
    public void Authority_must_be_https()
    {
        var error = Assert.Throws<InvalidOperationException>(() => Settings(
            ("Auth:Providers:kc:Authority", "http://keycloak.local/realms/x"), ("Auth:Providers:kc:ClientId", "id")));
        Assert.Contains("https", error.Message);
    }

    [Fact]
    public void A_provider_with_no_client_id_is_off_with_its_rules()
    {
        var settings = Settings(
            ("Auth:Providers:github:Type", "github"), ("Auth:Providers:github:ClientId", ""),
            ("Auth:Access:0:Provider", "github"), ("Auth:Access:0:Org", "Jumoo"),
            ("Auth:Admins:0", "github:someone"));

        Assert.Empty(settings.Providers);
        Assert.Empty(settings.Access);
    }

    [Theory]
    [InlineData("Auth:Access:0:Provider", "googel", "no sign-in provider")]
    [InlineData("Auth:Access:0:Provider", "google", "either Anyone")]
    public void Mistakes_stop_start_up(string key, string value, string message)
    {
        var error = Assert.Throws<InvalidOperationException>(() => Settings([.. Google, (key, value)]));
        Assert.Contains(message, error.Message);
    }

    [Fact]
    public void GitHub_rules_cannot_use_email()
    {
        var error = Assert.Throws<InvalidOperationException>(() => Settings([.. GitHub,
            ("Auth:Access:0:Provider", "github"), ("Auth:Access:0:EmailDomain", "example.com")]));
        Assert.Contains("no verified email", error.Message);
    }

    [Fact]
    public void Oidc_needs_an_authority()
    {
        var error = Assert.Throws<InvalidOperationException>(() => Settings(("Auth:Providers:okta:ClientId", "id")));
        Assert.Contains("needs an Authority", error.Message);
    }

    [Fact]
    public void GitHub_asks_for_read_org_only_while_an_org_rule_needs_it()
    {
        var bySubject = Settings([.. GitHub, ("Auth:Access:0:Provider", "github"), ("Auth:Access:0:Subject", "1")]);
        Assert.Equal(["read:user"], bySubject.GitHubScopes(bySubject.Find("github")!));

        var byOrg = Settings([.. GitHub, ("Auth:Access:0:Provider", "github"), ("Auth:Access:0:Org", "acme")]);
        Assert.Equal(["read:user", "read:org"], byOrg.GitHubScopes(byOrg.Find("github")!));

        var byTeam = Settings([.. GitHub, ("Auth:Access:0:Provider", "github"), ("Auth:Access:0:Team", "acme/admins")]);
        Assert.Equal(["read:user", "read:org"], byTeam.GitHubScopes(byTeam.Find("github")!));
    }

    private static readonly (string, string?)[] Entra =
    [
        ("Auth:Providers:microsoft:Authority", "https://login.microsoftonline.com/tenant-1/v2.0"),
        ("Auth:Providers:microsoft:ClientId", "id"),
    ];

    [Fact]
    public void Role_matches_an_app_role_in_the_token()
    {
        var settings = Settings([.. Entra, ("Auth:Access:0:Provider", "microsoft"),
            ("Auth:Access:0:Tenant", "tenant-1"), ("Auth:Access:0:Role", "Portal.Admin")]);

        Assert.True(Allowed(settings, "microsoft", Oidc(settings, "microsoft", ("tid", "tenant-1"), ("roles", "Reader"), ("roles", "portal.admin"))));
        Assert.False(Allowed(settings, "microsoft", Oidc(settings, "microsoft", ("tid", "tenant-1"), ("roles", "Reader"))));
        Assert.False(Allowed(settings, "microsoft", Oidc(settings, "microsoft", ("tid", "tenant-1"))));
        // the rule's other conditions still apply.
        Assert.False(Allowed(settings, "microsoft", Oidc(settings, "microsoft", ("tid", "tenant-2"), ("roles", "Portal.Admin"))));
    }

    [Fact]
    public void Roles_survive_when_roles_is_the_identitys_role_claim_type()
    {
        var settings = Settings([.. Entra, ("Auth:Access:0:Provider", "microsoft"), ("Auth:Access:0:Role", "Portal.Admin")]);
        var identity = new ClaimsIdentity([new Claim("roles", "Portal.Admin")], "test", "name", "roles");

        AccessRules.Normalize(identity, settings.Find("microsoft")!);
        PortalAuth.StripRoles(identity);

        Assert.False(identity.HasClaim("roles", "Portal.Admin"));
        Assert.True(Allowed(settings, "microsoft", identity));
    }

    [Fact]
    public void Team_matches_org_and_slug()
    {
        var settings = Settings([.. GitHub, ("Auth:Access:0:Provider", "github"), ("Auth:Access:0:Team", "Jumoo/portal-admins")]);

        ClaimsIdentity WithTeams(params string[] teams)
        {
            var identity = GitHubUser(settings, "sam", "1");
            foreach (var team in teams) identity.AddClaim(new Claim(AccessRules.TeamClaim, team));
            return identity;
        }

        Assert.True(Allowed(settings, "github", WithTeams("jumoo/Portal-Admins")));
        Assert.False(Allowed(settings, "github", WithTeams("Jumoo/members")));
        Assert.False(Allowed(settings, "github", WithTeams("other/portal-admins")));
        Assert.False(Allowed(settings, "github", WithTeams()));
    }

    [Theory]
    [InlineData("github", "Team", "portal-admins", "org/team-slug")]
    [InlineData("github", "Team", "Jumoo/", "org/team-slug")]
    [InlineData("github", "Role", "Portal.Admin", "no verified email, tenant or roles")]
    [InlineData("microsoft", "Team", "Jumoo/portal-admins", "Org and Team are for GitHub")]
    public void Role_and_Team_belong_to_their_providers(string provider, string condition, string value, string message)
    {
        var error = Assert.Throws<InvalidOperationException>(() => Settings([.. GitHub, .. Entra,
            ("Auth:Access:0:Provider", provider), ("Auth:Access:0:Tenant", provider == "microsoft" ? "tenant-1" : null),
            ($"Auth:Access:0:{condition}", value)]));
        Assert.Contains(message, error.Message);
    }

    [Fact]
    public void A_multi_tenant_Role_rule_needs_a_tenant()
    {
        // any tenant's admins can assign the app's roles to their own users.
        var error = Assert.Throws<InvalidOperationException>(() => Settings(
            ("Auth:Providers:microsoft:Authority", "https://login.microsoftonline.com/organizations/v2.0"),
            ("Auth:Providers:microsoft:ClientId", "id"),
            ("Auth:Access:0:Provider", "microsoft"), ("Auth:Access:0:Role", "Portal.Admin")));
        Assert.Contains("needs a Tenant or a Subject", error.Message);
    }
}
