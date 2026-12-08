using System.Net;
using System.Security.Claims;

using Microsoft.AspNetCore.Http;
using Microsoft.Extensions.Configuration;

using uSync.Portal.Auth;
using uSync.Portal.Publisher;
using uSync.Portal.Sites;

namespace uSync.Portal.Core.Tests;

public class SecurityTests
{
    [Theory]
    [InlineData("/", true)]
    [InlineData("/site/source", true)]
    [InlineData("/?x=1#y", true)]
    [InlineData(null, false)]
    [InlineData("", false)]
    [InlineData("//evil.example", false)]
    [InlineData("/\evil.example", false)]
    [InlineData("https://evil.example", false)]
    [InlineData("evil.example", false)]
    // browsers drop tabs and newlines, so these arrive as //evil.example.
    [InlineData("/\t/evil.example", false)]
    [InlineData("/\n/evil.example", false)]
    [InlineData("/\r\n/evil.example", false)]
    [InlineData("/ /evil.example", false)]
    public void ReturnUrl_must_be_a_plain_local_path(string? url, bool expected)
        => Assert.Equal(expected, PortalAuth.IsLocalUrl(url));

    private static HttpRequest Request(params (string name, string value)[] headers)
    {
        var context = new DefaultHttpContext();
        foreach (var (name, value) in headers) context.Request.Headers[name] = value;
        return context.Request;
    }

    [Fact]
    public void Dev_login_needs_a_direct_loopback_request()
    {
        Assert.True(PortalAuth.IsDirectLocalRequest(Request(), IPAddress.Loopback));
        Assert.True(PortalAuth.IsDirectLocalRequest(Request(), IPAddress.IPv6Loopback));
        Assert.False(PortalAuth.IsDirectLocalRequest(Request(), null));
        Assert.False(PortalAuth.IsDirectLocalRequest(Request(), IPAddress.Parse("192.168.1.10")));

        // a proxy on this machine passed it on, or forwarded headers rewrote the address.
        Assert.False(PortalAuth.IsDirectLocalRequest(Request(("X-Forwarded-For", "203.0.113.5")), IPAddress.Loopback));
        Assert.False(PortalAuth.IsDirectLocalRequest(Request(("X-Original-For", "203.0.113.5:1234")), IPAddress.Loopback));
        Assert.False(PortalAuth.IsDirectLocalRequest(Request(("Forwarded", "for=203.0.113.5")), IPAddress.Loopback));
    }

    private static AuthSettings Settings(params (string key, string? value)[] values)
        => AuthSettings.Read(new ConfigurationBuilder()
            .AddInMemoryCollection(values.Select(v => new KeyValuePair<string, string?>(v.key, v.value)))
            .Build()
            .GetSection("Auth"));

    private static readonly (string, string?)[] GitHubOctocat =
    [
        ("Auth:Providers:github:Type", "github"),
        ("Auth:Providers:github:ClientId", "id"),
        ("Auth:Providers:github:ClientSecret", "secret"),
        ("Auth:Access:0:Provider", "github"),
        ("Auth:Access:0:User", "octocat"),
    ];

    private static ClaimsPrincipal Session(string provider, string? login, bool admin)
    {
        var claims = new List<Claim> { new(PortalAuth.ProviderClaim, provider) };
        if (login is not null) claims.Add(new Claim(AccessRules.UserClaim, login));
        if (admin) claims.Add(new Claim(ClaimTypes.Role, PortalAuth.AdminRole));
        return new ClaimsPrincipal(new ClaimsIdentity(claims, "Cookies"));
    }

    [Fact]
    public void Session_stands_while_a_rule_still_matches()
    {
        var settings = Settings(GitHubOctocat);
        Assert.True(PortalAuth.IsSessionValid(Session("github", "octocat", admin: true), settings, devLoginEnabled: false));
        // signed in without access: nothing to take away.
        Assert.True(PortalAuth.IsSessionValid(Session("github", "someone", admin: false), settings, devLoginEnabled: false));
    }

    [Fact]
    public void Session_ends_when_its_rule_is_gone()
    {
        var settings = Settings(GitHubOctocat);
        Assert.False(PortalAuth.IsSessionValid(Session("github", "someone", admin: true), settings, devLoginEnabled: false));
    }

    [Fact]
    public void Session_ends_when_its_provider_is_gone()
    {
        var settings = Settings(GitHubOctocat);
        Assert.False(PortalAuth.IsSessionValid(Session("google", "octocat", admin: true), settings, devLoginEnabled: false));
        Assert.False(PortalAuth.IsSessionValid(new ClaimsPrincipal(new ClaimsIdentity([], "Cookies")), settings, devLoginEnabled: false));
    }

    [Fact]
    public void Dev_session_only_while_the_dev_login_is_on()
    {
        var settings = Settings(GitHubOctocat);
        Assert.True(PortalAuth.IsSessionValid(Session(PortalAuth.Dev, null, admin: true), settings, devLoginEnabled: true));
        Assert.False(PortalAuth.IsSessionValid(Session(PortalAuth.Dev, null, admin: true), settings, devLoginEnabled: false));
    }

    [Fact]
    public void Provider_role_claims_are_dropped()
    {
        var identity = new ClaimsIdentity(
            [new Claim("sub", "1"), new Claim(ClaimTypes.Role, "admin"), new Claim("roles", "admin")],
            "oidc", "name", "roles");

        PortalAuth.StripRoles(identity);

        Assert.DoesNotContain(identity.Claims, c => c.Type is ClaimTypes.Role or "roles");
        Assert.Contains(identity.Claims, c => c.Type == "sub");
    }

    private static readonly SiteConfig Site = new() { Id = "source", Url = "https://localhost:49544" };

    [Theory]
    [InlineData("/umbraco/jumoo/api/v1/processing/PipelineStatus/3f2c1a0e-0000-4000-8000-000000000001", true)]
    [InlineData("https://localhost:49544/umbraco/jumoo/api/v1/processing/PipelineStatus/abc123", true)]
    [InlineData("/umbraco/management/api/v1/user/current", false)]
    [InlineData("/umbraco/management/api/v1/user?take=100", false)]
    [InlineData("/umbraco/jumoo/api/v1/processing/PipelineStatus/", false)]
    [InlineData("/umbraco/jumoo/api/v1/processing/PipelineStatus/x?y=1", false)]
    [InlineData("/umbraco/jumoo/api/v1/processing/PipelineStatus/x/../../../../management/api/v1/user", false)]
    [InlineData("/umbraco/jumoo/api/v1/processing/PipelineStatus/%2e%2e", false)]
    [InlineData("https://evil.example/umbraco/jumoo/api/v1/processing/PipelineStatus/x", false)]
    [InlineData(null, false)]
    public void Publisher_status_only_follows_pipeline_status_urls(string? url, bool expected)
        => Assert.Equal(expected, PublisherComponent.PipelineStatusPath(Site, url) is not null);
}
