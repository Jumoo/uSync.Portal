using System.Collections.Concurrent;
using System.Diagnostics;
using System.Net.Http.Headers;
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
///  Calls a site, signed in the way its type (or sites.json) says: see <see cref="SiteCredentials"/>.
///  Only paths the site's type allows (<see cref="SiteTypes.IsAllowedPath"/>), only on the site's
///  own address, and never following a redirect. Tokens are cached per site until shortly
///  before they expire.
/// </summary>
public class SiteClient
{
    public const string HttpClientName = "sites";

    private readonly IHttpClientFactory _httpClientFactory;
    private readonly SiteRegistry _registry;
    private readonly ILogger<SiteClient> _logger;
    private readonly ConcurrentDictionary<string, (string Token, DateTimeOffset Issued, DateTimeOffset Expires)> _tokens = new();

    // one token request per site at a time: parallel client_credentials requests to the same
    // site can stall (seen on SQLite Umbraco sites), and the others only need to reuse the result.
    private readonly ConcurrentDictionary<string, SemaphoreSlim> _tokenLocks = new();

    private readonly bool _requireHttps;

    public SiteClient(IHttpClientFactory httpClientFactory, SiteRegistry registry, SiteTypes types, ILogger<SiteClient> logger,
        IConfiguration configuration, IHostEnvironment environment)
    {
        _httpClientFactory = httpClientFactory;
        _registry = registry;
        Types = types;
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

        // when the portal itself insists on HTTPS, it won't send a site's secret over plain HTTP either.
        if (_requireHttps && credentials.Type != SiteCredentials.None && site.UrlProblem() is { } problem)
        {
            _logger.LogWarning("Not calling {site}: {problem}", site.Id, problem);
            return new SiteResponse(502, JsonError("The site's url in sites.json isn't https, so the portal won't send it credentials"));
        }

        var client = _httpClientFactory.CreateClient(HttpClientName);

        for (var attempt = 0; attempt < 2; attempt++)
        {
            using var request = new HttpRequestMessage(method, new Uri(new Uri(site.Url), path));
            if (await AuthorizeAsync(site, credentials, request, client, forceRefresh: attempt > 0) is { } refused)
                return refused;

            if (body is not null)
                request.Content = JsonContent.Create(body);
            else if (method == HttpMethod.Post)
                request.Content = new StringContent(string.Empty);

            try
            {
                using var response = await client.SendAsync(request);

                // a token the site no longer accepts (site restarted, key rotated): get a new one once.
                if (response.StatusCode == System.Net.HttpStatusCode.Unauthorized && attempt == 0
                    && credentials.Type == SiteCredentials.ClientCredentials)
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

    /// <summary>Signs the request in; a response to hand back instead when that can't be done.</summary>
    private async Task<SiteResponse?> AuthorizeAsync(SiteConfig site, SiteCredentials credentials, HttpRequestMessage request, HttpClient client, bool forceRefresh)
    {
        if (credentials.Type == SiteCredentials.None) return null;

        var secret = _registry.GetSecret(site);
        if (string.IsNullOrEmpty(secret))
        {
            _logger.LogWarning("No secret in configuration key {secretRef} for site {site}", site.SecretRef, site.Id);
            return new SiteResponse(502, JsonError("The portal has no secret for this site"));
        }

        switch (credentials.Type)
        {
            case SiteCredentials.Bearer:
                request.Headers.Authorization = new AuthenticationHeaderValue("Bearer", secret);
                return null;

            case SiteCredentials.Header when credentials.HeaderName is { Length: > 0 } header:
                request.Headers.TryAddWithoutValidation(header, secret);
                return null;

            case SiteCredentials.ClientCredentials when SiteTypes.IsLocalPath(credentials.TokenPath):
                var token = await GetTokenAsync(site, credentials, secret, client, forceRefresh);
                if (token is null) return new SiteResponse(502, JsonError("Could not get an access token for this site"));
                request.Headers.Authorization = new AuthenticationHeaderValue("Bearer", token);
                return null;

            default:
                return new SiteResponse(502, JsonError($"The site's credentials ({credentials.Type}) aren't complete"));
        }
    }

    private async Task<string?> GetTokenAsync(SiteConfig site, SiteCredentials credentials, string secret, HttpClient client, bool forceRefresh)
    {
        var asked = DateTimeOffset.UtcNow;
        if (!forceRefresh && Cached(site) is { } token) return token;

        var gate = _tokenLocks.GetOrAdd(site.Id, _ => new SemaphoreSlim(1, 1));
        await gate.WaitAsync();
        try
        {
            // another request may have fetched one while this one waited.
            if (_tokens.TryGetValue(site.Id, out var fresh) && (!forceRefresh || fresh.Issued > asked)
                && fresh.Expires > DateTimeOffset.UtcNow.AddSeconds(30))
            {
                return fresh.Token;
            }

            return await RequestTokenAsync(site, credentials, secret, client);
        }
        finally
        {
            gate.Release();
        }
    }

    private string? Cached(SiteConfig site)
        => _tokens.TryGetValue(site.Id, out var cached) && cached.Expires > DateTimeOffset.UtcNow.AddSeconds(30)
            ? cached.Token
            : null;

    private async Task<string?> RequestTokenAsync(SiteConfig site, SiteCredentials credentials, string secret, HttpClient client)
    {
        var form = new Dictionary<string, string>
        {
            ["grant_type"] = "client_credentials",
            ["client_id"] = site.ClientId,
            ["client_secret"] = secret,
        };
        if (!string.IsNullOrWhiteSpace(credentials.Scope)) form["scope"] = credentials.Scope;

        try
        {
            using var response = await client.PostAsync(new Uri(new Uri(site.Url), credentials.TokenPath), new FormUrlEncodedContent(form));

            if (!response.IsSuccessStatusCode)
            {
                _logger.LogWarning("Token request for {site} returned {status}", site.Id, (int)response.StatusCode);
                return null;
            }

            using var doc = JsonDocument.Parse(await response.Content.ReadAsStringAsync());
            var token = doc.RootElement.GetProperty("access_token").GetString();
            var expiresIn = doc.RootElement.TryGetProperty("expires_in", out var e) ? e.GetInt32() : 300;
            if (token is null) return null;

            _tokens[site.Id] = (token, DateTimeOffset.UtcNow, DateTimeOffset.UtcNow.AddSeconds(expiresIn));
            return token;
        }
        catch (Exception ex) when (ex is HttpRequestException or TaskCanceledException or JsonException or KeyNotFoundException)
        {
            _logger.LogWarning(ex, "Token request for {site} failed", site.Id);
            return null;
        }
    }

    public static string JsonError(string message)
        => JsonSerializer.Serialize(new { title = message });
}
