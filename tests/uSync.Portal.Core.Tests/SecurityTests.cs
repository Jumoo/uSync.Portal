using System.Net;
using System.Security.Claims;

using Microsoft.AspNetCore.Http;
using Microsoft.Extensions.Configuration;

using uSync.Portal.Endpoints;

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

    [Fact]
    public void Background_requests_are_marked_by_their_header()
    {
        Assert.True(PortalAuth.IsBackground(Request((PortalAuth.BackgroundHeader, "1"))));
        Assert.False(PortalAuth.IsBackground(Request(("X-Dashboard", "1"))));
    }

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

    private static readonly DateTimeOffset Now = new(2026, 12, 8, 12, 0, 0, TimeSpan.Zero);
    private static readonly SessionRules Rules = new(TimeSpan.FromHours(12), "1");

    private static ClaimsPrincipal Session(string provider, string? login, bool admin, DateTimeOffset? signedIn = null, string version = "1")
    {
        var identity = new ClaimsIdentity([new Claim(PortalAuth.ProviderClaim, provider)], "Cookies");
        if (login is not null) identity.AddClaim(new Claim(AccessRules.UserClaim, login));
        if (admin) identity.AddClaim(new Claim(ClaimTypes.Role, PortalAuth.AdminRole));
        PortalSessions.Stamp(identity, Rules with { Version = version }, signedIn ?? Now.AddHours(-1));
        return new ClaimsPrincipal(identity);
    }

    private static string? Problem(ClaimsPrincipal session, AuthSettings settings, bool devLogin = false)
        => PortalSessions.Problem(session, settings, devLogin, Rules, Now);

    [Fact]
    public void Session_stands_while_a_rule_still_matches()
    {
        var settings = Settings(GitHubOctocat);
        Assert.Null(Problem(Session("github", "octocat", admin: true), settings));
        // signed in without access: nothing to take away.
        Assert.Null(Problem(Session("github", "someone", admin: false), settings));
    }

    [Fact]
    public void Session_ends_when_its_rule_is_gone()
        => Assert.NotNull(Problem(Session("github", "someone", admin: true), Settings(GitHubOctocat)));

    [Fact]
    public void Session_ends_when_its_provider_is_gone()
    {
        var settings = Settings(GitHubOctocat);
        Assert.NotNull(Problem(Session("google", "octocat", admin: true), settings));
        Assert.NotNull(Problem(new ClaimsPrincipal(new ClaimsIdentity([], "Cookies")), settings));
    }

    [Fact]
    public void Dev_session_only_while_the_dev_login_is_on()
    {
        var settings = Settings(GitHubOctocat);
        Assert.Null(Problem(Session(PortalAuth.Dev, null, admin: true), settings, devLogin: true));
        Assert.NotNull(Problem(Session(PortalAuth.Dev, null, admin: true), settings, devLogin: false));
    }

    [Fact]
    public void Session_ends_at_its_maximum_age_however_active()
    {
        var settings = Settings(GitHubOctocat);
        Assert.Null(Problem(Session("github", "octocat", admin: true, signedIn: Now.AddHours(-11.9)), settings));
        Assert.Contains("older", Problem(Session("github", "octocat", admin: true, signedIn: Now.AddHours(-12.1)), settings));
    }

    [Fact]
    public void Changing_the_session_version_signs_everyone_out()
    {
        var settings = Settings(GitHubOctocat);
        Assert.Contains("SessionVersion", Problem(Session("github", "octocat", admin: true, version: "0"), settings));
        Assert.Contains("SessionVersion", Problem(Session(PortalAuth.Dev, null, admin: true, version: ""), settings, devLogin: true));
    }

    [Fact]
    public void A_session_from_before_the_limits_is_ended()
    {
        var identity = new ClaimsIdentity([new Claim(PortalAuth.ProviderClaim, "github"), new Claim(AccessRules.UserClaim, "octocat")], "Cookies");
        Assert.NotNull(Problem(new ClaimsPrincipal(identity), Settings(GitHubOctocat)));
    }

    [Fact]
    public void Session_limits_come_from_settings()
    {
        var auth = new ConfigurationBuilder().AddInMemoryCollection(new Dictionary<string, string?>
        {
            ["Auth:SessionHours"] = "2", ["Auth:MaxSessionHours"] = "4", ["Auth:SessionVersion"] = "2026-12-08",
        }).Build().GetSection("Auth");

        Assert.Equal(TimeSpan.FromHours(2), SessionRules.IdleTimeout(auth));
        Assert.Equal(new SessionRules(TimeSpan.FromHours(4), "2026-12-08"), SessionRules.Read(auth));

        var empty = new ConfigurationBuilder().Build().GetSection("Auth");
        Assert.Equal(TimeSpan.FromHours(SessionRules.DefaultIdleHours), SessionRules.IdleTimeout(empty));
        Assert.Equal(new SessionRules(TimeSpan.FromHours(SessionRules.DefaultMaxHours), ""), SessionRules.Read(empty));
    }

    [Fact]
    public void Access_rules_reload_without_a_restart()
    {
        var source = new Dictionary<string, string?>(GitHubOctocat.Select(v => new KeyValuePair<string, string?>(v.Item1, v.Item2)));
        var config = new ConfigurationBuilder().AddInMemoryCollection(source).Build();
        var live = new LiveAuthSettings(AuthSettings.Read(config.GetSection("Auth")), config,
            Microsoft.Extensions.Logging.Abstractions.NullLogger<LiveAuthSettings>.Instance);
        var octocat = Session("github", "octocat", admin: true);
        Assert.Null(PortalSessions.Problem(octocat, live.Current, false, Rules, Now));

        config["Auth:Access:0:User"] = "someone-else";
        live.Reload();
        Assert.NotNull(PortalSessions.Problem(octocat, live.Current, false, Rules, Now));

        // a mistake keeps the rules that were working.
        config["Auth:Access:0:Email"] = "x@y.z";
        live.Reload();
        Assert.Equal("someone-else", live.Current.Access.Single().User);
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

    [Theory]
    [InlineData("https://www.acme.example", null)]
    [InlineData("http://localhost:5000", null)]
    [InlineData("http://127.0.0.1:5000", null)]
    [InlineData("http://www.acme.example", "plain HTTP")]
    [InlineData("ftp://www.acme.example", "http(s)")]
    [InlineData("www.acme.example", "http(s)")]
    public void Site_urls_must_be_https_off_this_machine(string url, string? problem)
    {
        var result = new SiteConfig { Id = "x", Url = url }.UrlProblem();
        if (problem is null) Assert.Null(result);
        else Assert.Contains(problem, result);
    }

    [Fact]
    public void Site_errors_are_cut_down_to_title_and_detail()
    {
        var body = """{ "title": "Boom", "detail": "Index missing", "stackTrace": "at Secret.Thing()", "exceptionType": "X" }""";
        var json = System.Text.Json.JsonSerializer.Serialize(PortalResults.Problem(new SiteResponse(500, body)));

        Assert.Contains("Boom", json);
        Assert.Contains("Index missing", json);
        Assert.DoesNotContain("Secret", json);
        Assert.Contains("API user", System.Text.Json.JsonSerializer.Serialize(PortalResults.Problem(new SiteResponse(401, ""))));
        Assert.Equal(502, PortalResults.UpstreamStatus(401));
        Assert.Equal(502, PortalResults.UpstreamStatus(403));
        Assert.Equal(404, PortalResults.UpstreamStatus(404));
    }
}
