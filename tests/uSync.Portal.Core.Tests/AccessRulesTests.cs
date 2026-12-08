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
        var settings = Settings([.. Google, ("Auth:Access:0:Provider", "google"), ("Auth:Access:0:EmailDomain", "jumoo.co.uk")]);

        Assert.True(Allowed(settings, "google", Oidc(settings, "google", ("sub", "1"), ("email", "kev@jumoo.co.uk"), ("email_verified", "true"))));
        Assert.False(Allowed(settings, "google", Oidc(settings, "google", ("sub", "1"), ("email", "kev@jumoo.co.uk"))));
        Assert.False(Allowed(settings, "google", Oidc(settings, "google", ("sub", "1"), ("email", "kev@jumoo.co.uk"), ("email_verified", "false"))));
    }

    [Fact]
    public void EmailDomain_is_exact()
    {
        var settings = Settings([.. Google, ("Auth:Access:0:Provider", "google"), ("Auth:Access:0:EmailDomain", "jumoo.co.uk")]);

        Assert.False(Allowed(settings, "google", Oidc(settings, "google", ("email", "x@evil-jumoo.co.uk"), ("email_verified", "True"))));
        Assert.False(Allowed(settings, "google", Oidc(settings, "google", ("email", "x@jumoo.co.uk.evil.com"), ("email_verified", "True"))));
        Assert.False(Allowed(settings, "google", Oidc(settings, "google", ("email", "x@sub.jumoo.co.uk"), ("email_verified", "True"))));
        Assert.True(Allowed(settings, "google", Oidc(settings, "google", ("email", "x@JUMOO.co.uk"), ("email_verified", "True"))));
    }

    [Fact]
    public void TrustEmail_counts_an_unflagged_email()
    {
        var settings = Settings([.. Google, ("Auth:Providers:google:TrustEmail", "true"),
            ("Auth:Access:0:Provider", "google"), ("Auth:Access:0:Email", "kev@jumoo.co.uk")]);

        Assert.True(Allowed(settings, "google", Oidc(settings, "google", ("email", "kev@jumoo.co.uk"))));
    }

    [Fact]
    public void A_rule_only_trusts_its_own_provider()
    {
        var settings = Settings([.. Google, .. GitHub, ("Auth:Access:0:Provider", "github"), ("Auth:Access:0:User", "kevinjump")]);

        Assert.True(Allowed(settings, "github", GitHubUser(settings, "KevinJump", "42")));
        Assert.False(Allowed(settings, "google", Oidc(settings, "google", ("preferred_username", "kevinjump"))));
    }

    [Fact]
    public void Every_condition_in_a_rule_must_match()
    {
        var settings = Settings([.. Google, ("Auth:Access:0:Provider", "google"),
            ("Auth:Access:0:Tenant", "t1"), ("Auth:Access:0:EmailDomain", "jumoo.co.uk")]);

        Assert.True(Allowed(settings, "google", Oidc(settings, "google", ("tid", "t1"), ("email", "a@jumoo.co.uk"), ("email_verified", "true"))));
        Assert.False(Allowed(settings, "google", Oidc(settings, "google", ("tid", "t2"), ("email", "a@jumoo.co.uk"), ("email_verified", "true"))));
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
            ("Auth:Admins:0", "github:KevinJump"), ("Auth:Admins:1", "oidc:kev@jumoo.co.uk"));

        Assert.Equal(["github", "oidc"], settings.Providers.Select(p => p.Key));
        Assert.Equal("/signin-github", settings.Find("github")!.Callback);
        Assert.Equal("/signin-oidc", settings.Find("oidc")!.Callback);
        Assert.True(Allowed(settings, "github", GitHubUser(settings, "kevinjump", "1")));
        Assert.True(Allowed(settings, "oidc", Oidc(settings, "oidc", ("preferred_username", "kev@jumoo.co.uk"))));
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
            ("Auth:Access:0:Provider", "github"), ("Auth:Access:0:EmailDomain", "jumoo.co.uk")]));
        Assert.Contains("no verified email", error.Message);
    }

    [Fact]
    public void Oidc_needs_an_authority()
    {
        var error = Assert.Throws<InvalidOperationException>(() => Settings(("Auth:Providers:okta:ClientId", "id")));
        Assert.Contains("needs an Authority", error.Message);
    }
}
