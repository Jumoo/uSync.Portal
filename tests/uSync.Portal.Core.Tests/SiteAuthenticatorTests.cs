using System.Text;

using Microsoft.Extensions.Logging.Abstractions;

using uSync.Portal.Sites;

namespace uSync.Portal.Core.Tests;

public class SiteAuthenticatorTests
{
    private static readonly SiteConfig Site = new() { Id = "s", Url = "https://site.example", ClientId = "portal" };

    private static async Task<(string? Problem, HttpRequestMessage Request)> Sign(ISiteAuthenticator authenticator, SiteCredentials credentials, string? secret)
    {
        var request = new HttpRequestMessage(HttpMethod.Get, "https://site.example/x");
        using var client = new HttpClient();
        var problem = await authenticator.AuthorizeAsync(new SiteAuthContext(Site, credentials, secret, client, false), request, CancellationToken.None);
        return (problem, request);
    }

    [Fact]
    public async Task Basic_sends_the_username_and_secret()
    {
        var (problem, request) = await Sign(new BasicAuthenticator(), new() { Type = "basic", Username = "admin" }, "abcd efgh");
        Assert.Null(problem);
        Assert.Equal("Basic", request.Headers.Authorization?.Scheme);
        Assert.Equal("admin:abcd efgh", Encoding.UTF8.GetString(Convert.FromBase64String(request.Headers.Authorization!.Parameter!)));
    }

    [Fact]
    public async Task Basic_falls_back_to_the_client_id()
    {
        var (_, request) = await Sign(new BasicAuthenticator(), new() { Type = "basic" }, "pw");
        Assert.Equal("portal:pw", Encoding.UTF8.GetString(Convert.FromBase64String(request.Headers.Authorization!.Parameter!)));
    }

    [Theory]
    [InlineData("a:b", "pw")]
    [InlineData("admin", null)]
    public async Task Basic_refuses_what_it_cannot_send(string username, string? secret)
    {
        var (problem, request) = await Sign(new BasicAuthenticator(), new() { Type = "basic", Username = username }, secret);
        Assert.NotNull(problem);
        Assert.Null(request.Headers.Authorization);
    }

    [Fact]
    public async Task Header_needs_a_header_name()
    {
        Assert.NotNull((await Sign(new HeaderAuthenticator(), new() { Type = "header" }, "key")).Problem);

        var (problem, request) = await Sign(new HeaderAuthenticator(), new() { Type = "header", HeaderName = "X-Api-Key" }, "key");
        Assert.Null(problem);
        Assert.Equal("key", request.Headers.GetValues("X-Api-Key").Single());
    }

    [Theory]
    [InlineData(null)]
    [InlineData("https://evil.example/token")]
    [InlineData("//evil.example/token")]
    public async Task Client_credentials_only_ask_the_site_itself_for_a_token(string? tokenPath)
    {
        var authenticator = new ClientCredentialsAuthenticator(NullLogger<ClientCredentialsAuthenticator>.Instance);
        var (problem, request) = await Sign(authenticator, new() { Type = "clientCredentials", TokenPath = tokenPath }, "secret");
        Assert.NotNull(problem);
        Assert.Null(request.Headers.Authorization);
    }

    [Fact]
    public void None_sends_no_secret()
        => Assert.False(((ISiteAuthenticator)new NoAuthenticator()).SendsSecret);

    private sealed class CustomBasic : ISiteAuthenticator
    {
        public string Type => "basic";
        public Task<string?> AuthorizeAsync(SiteAuthContext context, HttpRequestMessage request, CancellationToken cancellationToken)
            => Task.FromResult<string?>(null);
    }

    [Fact]
    public void A_later_authenticator_replaces_a_built_in_one()
    {
        var authenticators = new SiteAuthenticators([new BasicAuthenticator(), new CustomBasic()]);
        Assert.IsType<CustomBasic>(authenticators.For("Basic"));
        Assert.Null(authenticators.For("wordpress-cookie"));
    }
}
