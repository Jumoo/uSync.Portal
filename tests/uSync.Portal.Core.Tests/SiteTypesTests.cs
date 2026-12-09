using uSync.Portal.Endpoints;
using uSync.Portal.Sites;
using uSync.Portal.Sites.Status;
using uSync.Portal.Umbraco;
using uSync.Portal.USync;

namespace uSync.Portal.Core.Tests;

public class SiteTypesTests
{
    private static readonly SiteTypes Types = new([UmbracoSiteType.Definition]);

    private static SiteConfig Umbraco(string? backoffice = null)
        => new() { Id = "u", Url = "https://umbraco.example/", BackofficeUrl = backoffice };

    private static SiteConfig Http(Dictionary<string, string>? endpoints = null)
        => new() { Id = "h", Url = "https://web.example", Type = "http", Endpoints = endpoints };

    [Fact]
    public void Sites_without_a_type_are_umbraco()
        => Assert.Equal("Umbraco", Types.For(new SiteConfig())?.DisplayName);

    [Fact]
    public void Unknown_types_have_no_definition()
        => Assert.Null(Types.For(new SiteConfig { Type = "wordpress" }));

    [Theory]
    [InlineData("/umbraco/management/api/v1/server/status", true)]
    [InlineData("/umbraco/usync/api/v1/Sets?x=1", true)]
    [InlineData("/health", false)]
    [InlineData("//evil.example/umbraco/x", false)]
    [InlineData("/umbraco/../secret", false)]
    [InlineData("/umbraco/%2e%2e/secret", false)]
    [InlineData("https://evil.example/umbraco/", false)]
    [InlineData("umbraco/x", false)]
    public void Umbraco_sites_only_allow_umbraco_paths(string path, bool expected)
        => Assert.Equal(expected, Types.IsAllowedPath(Umbraco(), path));

    [Theory]
    [InlineData("/health", true)]
    [InlineData("/health?full=true", true)]
    [InlineData("/version", true)]
    [InlineData("/healthz", false)]
    [InlineData("/umbraco/management/api/v1/server/status", false)]
    [InlineData("/", false)]
    public void Http_sites_only_allow_their_endpoints(string path, bool expected)
        => Assert.Equal(expected, Types.IsAllowedPath(Http(new() { ["status"] = "/health", ["version"] = "/version" }), path));

    [Fact]
    public void A_sites_endpoint_wins_over_its_types()
    {
        var site = Umbraco();
        Assert.Equal("/umbraco/management/api/v1/deployment/info", Types.Endpoint(site, SiteEndpoints.DeploymentInfo));

        site.Endpoints = new() { ["DeploymentInfo"] = "/my-info" };
        Assert.Equal("/my-info", Types.Endpoint(site, SiteEndpoints.DeploymentInfo));
        Assert.True(Types.IsAllowedPath(site, "/my-info"));
    }

    [Fact]
    public void Http_sites_have_no_endpoints_or_credentials_by_default()
    {
        Assert.Null(Types.Endpoint(Http(), SiteEndpoints.Status));
        Assert.Equal(SiteCredentials.None, Types.Credentials(Http()).Type);
        Assert.Equal(SiteCredentials.ClientCredentials, Types.Credentials(Umbraco()).Type);
    }

    [Fact]
    public void Umbraco_sites_link_to_their_backoffice()
    {
        Assert.Equal("https://umbraco.example/umbraco", Types.Links(Umbraco()).Single().Url);
        Assert.Equal("https://admin.example/umbraco", Types.Links(Umbraco("https://admin.example/umbraco")).Single().Url);
        Assert.Empty(Types.Links(Http()));
    }

    [Fact]
    public void Site_links_must_be_http()
    {
        var site = Http();
        site.Links = [new() { Label = "ok", Url = "https://x.example" }, new() { Label = "bad", Url = "javascript:alert(1)" }, new() { Label = "", Url = "https://y.example" }];
        Assert.Equal(["ok"], Types.Links(site).Select(l => l.Label));
    }

    [Fact]
    public void A_status_url_from_a_site_must_be_a_path_its_type_allows()
    {
        var site = Umbraco();
        Assert.Equal("/umbraco/x/status/1", PortalResults.ToSitePath(site, "https://umbraco.example/umbraco/x/status/1", Types));
        Assert.Null(PortalResults.ToSitePath(site, "https://umbraco.example/other", Types));
        Assert.Null(PortalResults.ToSitePath(site, "https://evil.example/umbraco/x", Types));
    }

    [Theory]
    [InlineData("Healthy", "Healthy")]
    [InlineData("{\"status\":\"Degraded\",\"entries\":{}}", "Degraded")]
    [InlineData("{\"Status\":\"Unhealthy\"}", "Unhealthy")]
    [InlineData("{\"status\":\"ok\"}", null)]
    [InlineData("<html>", null)]
    public void Health_check_answers_are_read(string body, string? expected)
        => Assert.Equal(expected, HttpStatusProvider.ReadHealth(body));

    [Theory]
    [InlineData("{\"version\":\"1.2.3\"}", "1.2.3")]
    [InlineData("{\"informationalVersion\":\"1.2.3+abc\"}", "1.2.3+abc")]
    [InlineData("\"2.0\"", "2.0")]
    [InlineData("3.1.4", "3.1.4")]
    [InlineData("<html><body>not a version</body></html>", null)]
    [InlineData("{\"name\":\"x\"}", null)]
    public void Versions_are_read(string body, string? expected)
        => Assert.Equal(expected, HttpStatusProvider.ReadVersion(body));

    [Fact]
    public void USync_startup_is_described()
    {
        var fact = USyncStartupStatus.Describe("{\"state\":\"Completed\",\"itemsProcessed\":3,\"changes\":1,\"errors\":2}");
        Assert.Equal("Completed: 3 items, 1 changes, 2 errors", fact?.Value);
        Assert.Equal("danger", fact?.Color);
        Assert.Equal("import at startup is off", USyncStartupStatus.Describe("{\"state\":\"NotConfigured\"}")?.Value);
        Assert.Null(USyncStartupStatus.Describe("not json"));
    }
}
