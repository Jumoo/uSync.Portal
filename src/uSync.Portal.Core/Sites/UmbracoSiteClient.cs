using System.Collections.Concurrent;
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

/// <summary>
///  Calls a site's Management API as its API User (client credentials).
///  Tokens are cached per site until shortly before they expire.
/// </summary>
public class UmbracoSiteClient
{
    public const string HttpClientName = "umbraco";
    private const string TokenPath = "/umbraco/management/api/v1/security/back-office/token";

    private readonly IHttpClientFactory _httpClientFactory;
    private readonly SiteRegistry _registry;
    private readonly ILogger<UmbracoSiteClient> _logger;
    private readonly ConcurrentDictionary<string, (string Token, DateTimeOffset Issued, DateTimeOffset Expires)> _tokens = new();

    // one token request per site at a time: parallel client_credentials requests to the same
    // site can stall (seen on SQLite sites), and the others only need to reuse the result.
    private readonly ConcurrentDictionary<string, SemaphoreSlim> _tokenLocks = new();

    private readonly bool _requireHttps;

    public UmbracoSiteClient(IHttpClientFactory httpClientFactory, SiteRegistry registry, ILogger<UmbracoSiteClient> logger,
        IConfiguration configuration, IHostEnvironment environment)
    {
        _httpClientFactory = httpClientFactory;
        _registry = registry;
        _logger = logger;
        _requireHttps = PortalHttps.IsRequired(configuration, environment);
    }

    public Task<SiteResponse> GetAsync(SiteConfig site, string path)
        => SendAsync(site, HttpMethod.Get, path, null);

    public Task<SiteResponse> PostAsync(SiteConfig site, string path, object? body = null)
        => SendAsync(site, HttpMethod.Post, path, body);

    public async Task<SiteResponse> SendAsync(SiteConfig site, HttpMethod method, string path, object? body)
    {
        if (!path.StartsWith("/umbraco/", StringComparison.OrdinalIgnoreCase))
            throw new ArgumentException("Only /umbraco/ paths can be called", nameof(path));

        // when the portal itself insists on HTTPS, it won't send a site's secret over plain HTTP either.
        if (_requireHttps && site.UrlProblem() is { } problem)
        {
            _logger.LogWarning("Not calling {site}: {problem}", site.Id, problem);
            return new SiteResponse(502, JsonError("The site's url in sites.json isn't https, so the portal won't send it credentials"));
        }

        var client = _httpClientFactory.CreateClient(HttpClientName);

        for (var attempt = 0; attempt < 2; attempt++)
        {
            var token = await GetTokenAsync(site, client, forceRefresh: attempt > 0);
            if (token is null)
                return new SiteResponse(502, JsonError("Could not get an access token for this site"));

            using var request = new HttpRequestMessage(method, new Uri(new Uri(site.Url), path));
            request.Headers.Authorization = new AuthenticationHeaderValue("Bearer", token);
            if (body is not null)
                request.Content = JsonContent.Create(body);
            else if (method == HttpMethod.Post)
                request.Content = new StringContent(string.Empty);

            try
            {
                using var response = await client.SendAsync(request);

                // a token the site no longer accepts (site restarted, key rotated): get a new one once.
                if (response.StatusCode == System.Net.HttpStatusCode.Unauthorized && attempt == 0)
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

        return new SiteResponse(401, JsonError("The site refused the dashboard's token"));
    }

    private async Task<string?> GetTokenAsync(SiteConfig site, HttpClient client, bool forceRefresh)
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

            return await RequestTokenAsync(site, client);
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

    private async Task<string?> RequestTokenAsync(SiteConfig site, HttpClient client)
    {

        var secret = _registry.GetSecret(site);
        if (string.IsNullOrEmpty(secret))
        {
            _logger.LogWarning("No secret in configuration key {secretRef} for site {site}", site.SecretRef, site.Id);
            return null;
        }

        try
        {
            using var response = await client.PostAsync(new Uri(new Uri(site.Url), TokenPath),
                new FormUrlEncodedContent(new Dictionary<string, string>
                {
                    ["grant_type"] = "client_credentials",
                    ["client_id"] = site.ClientId,
                    ["client_secret"] = secret,
                }));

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
        catch (Exception ex) when (ex is HttpRequestException or TaskCanceledException)
        {
            _logger.LogWarning(ex, "Token request for {site} failed", site.Id);
            return null;
        }
    }

    public static string JsonError(string message)
        => JsonSerializer.Serialize(new { title = message });
}
