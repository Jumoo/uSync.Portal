using System.Diagnostics;
using System.Net.Http.Json;
using System.Text.Json;

using Microsoft.Extensions.Logging;

using uSync.Portal.Hosting;

namespace uSync.Portal.Sites;

public record SiteResponse(int StatusCode, string Body, string? Location = null)
{
    public bool IsSuccess => StatusCode is >= 200 and < 300;
}

/// <summary>The answer to a plain request for a site's own url.</summary>
public record SiteProbe(int StatusCode, TimeSpan Elapsed, string? Error = null)
{
    /// <summary>Answered with anything but a server error. A redirect counts: the site is there.</summary>
    public bool IsUp => Error is null && StatusCode is >= 200 and < 500;
}

/// <summary>
///  Calls a site, signed in the way its type (or sites.json) says, by the
///  <see cref="ISiteAuthenticator"/> for its credentials. Only paths the site's type allows
///  (<see cref="SiteTypes.IsAllowedPath"/>), only on the site's own address, never following a
///  redirect, and no secrets over plain HTTP when the portal requires HTTPS.
/// </summary>
public class SiteClient
{
    public const string HttpClientName = "sites";

    private readonly IHttpClientFactory _httpClientFactory;
    private readonly SiteRegistry _registry;
    private readonly SiteAuthenticators _authenticators;
    private readonly ILogger<SiteClient> _logger;
    private readonly bool _requireHttps;

    public SiteClient(IHttpClientFactory httpClientFactory, SiteRegistry registry, SiteTypes types, SiteAuthenticators authenticators,
        ILogger<SiteClient> logger, IConfiguration configuration, IHostEnvironment environment)
    {
        _httpClientFactory = httpClientFactory;
        _registry = registry;
        Types = types;
        _authenticators = authenticators;
        _logger = logger;
        _requireHttps = PortalHttps.IsRequired(configuration, environment);
    }

    public SiteTypes Types { get; }

    /// <summary>The path of one of the site's endpoints (see <see cref="SiteEndpoints"/>), or null.</summary>
    public string? Endpoint(SiteConfig site, string name) => Types.Endpoint(site, name);

    public bool IsAllowedPath(SiteConfig site, string path) => Types.IsAllowedPath(site, path);

    public Task<SiteResponse> GetAsync(SiteConfig site, string path)
        => SendAsync(site, HttpMethod.Get, path, null);

    public Task<SiteResponse> PostAsync(SiteConfig site, string path, object? body = null)
        => SendAsync(site, HttpMethod.Post, path, body);

    /// <summary>Calls one of the site's endpoints by name; a 404 when the site has none by that name.</summary>
    public Task<SiteResponse> GetEndpointAsync(SiteConfig site, string name)
        => Endpoint(site, name) is { } path
            ? GetAsync(site, path)
            : Task.FromResult(new SiteResponse(404, JsonError($"The site has no '{name}' endpoint")));

    public async Task<SiteResponse> SendAsync(SiteConfig site, HttpMethod method, string path, object? body)
    {
        if (!IsAllowedPath(site, path))
            throw new ArgumentException($"'{path}' isn't a path the portal may call on a {site.Type} site", nameof(path));

        if (Types.For(site) is null)
            return new SiteResponse(502, JsonError($"No component adds the site type '{site.Type}'"));

        var credentials = Types.Credentials(site);
        if (_authenticators.For(credentials.Type) is not { } authenticator)
            return new SiteResponse(502, JsonError($"No component adds the credentials type '{credentials.Type}'"));

        // when the portal itself insists on HTTPS, it won't send a site's secret over plain HTTP either.
        if (_requireHttps && authenticator.SendsSecret && site.UrlProblem() is { } problem)
        {
            _logger.LogWarning("Not calling {site}: {problem}", site.Id, problem);
            return new SiteResponse(502, JsonError("The site's url in sites.json isn't https, so the portal won't send it credentials"));
        }

        var client = _httpClientFactory.CreateClient(HttpClientName);

        for (var attempt = 0; attempt < 2; attempt++)
        {
            using var request = new HttpRequestMessage(method, new Uri(new Uri(site.Url), path));
            var context = new SiteAuthContext(site, credentials, authenticator.SendsSecret ? _registry.GetSecret(site) : null, client, ForceRefresh: attempt > 0);
            if (await authenticator.AuthorizeAsync(context, request, CancellationToken.None) is { } refused)
            {
                _logger.LogWarning("Not calling {site}: {problem} ({credentials}, secretRef {secretRef})", site.Id, refused, credentials.Type, site.SecretRef);
                return new SiteResponse(502, JsonError(refused));
            }

            if (body is not null)
                request.Content = JsonContent.Create(body);
            else if (method == HttpMethod.Post)
                request.Content = new StringContent(string.Empty);

            try
            {
                using var response = await client.SendAsync(request);

                // a token the site no longer accepts (site restarted, key rotated): get a new one once.
                if (response.StatusCode == System.Net.HttpStatusCode.Unauthorized && attempt == 0 && authenticator.RetryOnUnauthorized)
                    continue;

                var content = await response.Content.ReadAsStringAsync();
                return new SiteResponse((int)response.StatusCode, content, response.Headers.Location?.ToString());
            }
            catch (HttpRequestException ex)
            {
                _logger.LogWarning(ex, "Call to {site} {path} failed", site.Id, path);
                return new SiteResponse(502, JsonError($"Site unreachable: {ex.Message}"));
            }
            catch (TaskCanceledException)
            {
                return new SiteResponse(504, JsonError("Site did not answer in time"));
            }
        }

        return new SiteResponse(401, JsonError("The site refused the portal's token"));
    }

    /// <summary>
    ///  Requests the site's own url with no credentials and no redirects followed: is anything
    ///  there, and how quickly does it answer.
    /// </summary>
    public async Task<SiteProbe> ProbeAsync(SiteConfig site, CancellationToken cancellationToken = default)
    {
        if (!Uri.TryCreate(site.Url, UriKind.Absolute, out var url))
            return new SiteProbe(0, TimeSpan.Zero, "The site's url isn't an absolute address");

        var client = _httpClientFactory.CreateClient(HttpClientName);
        var timer = Stopwatch.StartNew();
        try
        {
            using var response = await client.GetAsync(url, HttpCompletionOption.ResponseHeadersRead, cancellationToken);
            return new SiteProbe((int)response.StatusCode, timer.Elapsed);
        }
        catch (HttpRequestException ex)
        {
            return new SiteProbe(0, timer.Elapsed, ex.Message);
        }
        catch (TaskCanceledException) when (!cancellationToken.IsCancellationRequested)
        {
            return new SiteProbe(0, timer.Elapsed, "The site did not answer in time");
        }
    }

    public static string JsonError(string message)
        => JsonSerializer.Serialize(new { title = message });
}
