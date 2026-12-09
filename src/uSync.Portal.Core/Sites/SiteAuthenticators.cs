using System.Collections.Concurrent;
using System.Net.Http.Headers;
using System.Text;
using System.Text.Json;

using Microsoft.Extensions.Logging;

namespace uSync.Portal.Sites;

/// <summary>
///  Signs the portal's requests to a site in for one kind of credentials (<c>credentials.type</c>
///  in sites.json): bearer, header, basic, clientCredentials, or one a component adds for a
///  system that signs in some other way.
/// </summary>
/// <remarks>
///  <see cref="SiteClient"/> keeps the checks that apply whatever the sign-in: only paths the
///  site's type allows, only the site's own address, no redirects, and no secrets over plain
///  HTTP. An authenticator only adds what the request needs to be let in. Register one from a
///  component: <c>services.AddSiteAuthenticator&lt;MyAuthenticator&gt;()</c>; a later one for the
///  same type replaces an earlier one.
/// </remarks>
public interface ISiteAuthenticator
{
    /// <summary>Matches <c>credentials.type</c> in sites.json, e.g. "basic".</summary>
    string Type { get; }

    /// <summary>Does it send the site's secret? Then the portal won't send it over plain HTTP.</summary>
    bool SendsSecret => true;

    /// <summary>
    ///  Can a 401 be cured by asking again with <see cref="SiteAuthContext.ForceRefresh"/>
    ///  (a cached token the site no longer accepts)?
    /// </summary>
    bool RetryOnUnauthorized => false;

    /// <summary>Adds the sign-in to <paramref name="request"/>. Null when it's done, otherwise what's wrong.</summary>
    Task<string?> AuthorizeAsync(SiteAuthContext context, HttpRequestMessage request, CancellationToken cancellationToken);
}

/// <summary>What an authenticator gets for one request.</summary>
/// <param name="Site">the site from sites.json</param>
/// <param name="Credentials">the site's credentials, or its type's when it has none</param>
/// <param name="Secret">the value under the site's secretRef, or null when there isn't one</param>
/// <param name="Client">
///  an HttpClient that doesn't follow redirects, for a token request. Send it only to the site's
///  own address (<see cref="SiteUrl"/>), never somewhere sites.json or a response names.
/// </param>
/// <param name="ForceRefresh">the site refused the last attempt: don't reuse a cached token</param>
public record SiteAuthContext(SiteConfig Site, SiteCredentials Credentials, string? Secret, HttpClient Client, bool ForceRefresh)
{
    /// <summary>A path on the site's own address, or null when it isn't a plain local path.</summary>
    public Uri? SiteUrl(string? path) => SiteTypes.IsLocalPath(path) ? new Uri(new Uri(Site.Url), path) : null;

    public const string NoSecret = "The portal has no secret for this site";
}

/// <summary>The authenticators the portal knows, by credentials type.</summary>
public class SiteAuthenticators
{
    private readonly Dictionary<string, ISiteAuthenticator> _authenticators = new(StringComparer.OrdinalIgnoreCase);

    public SiteAuthenticators(IEnumerable<ISiteAuthenticator> authenticators)
    {
        foreach (var authenticator in authenticators) _authenticators[authenticator.Type] = authenticator;
    }

    public IEnumerable<string> Types => _authenticators.Keys;

    public ISiteAuthenticator? For(string type) => _authenticators.GetValueOrDefault(type);
}

public static class SiteAuthenticatorExtensions
{
    /// <summary>Adds a way of signing in to sites, for <c>credentials.type</c> in sites.json.</summary>
    public static IServiceCollection AddSiteAuthenticator<T>(this IServiceCollection services) where T : class, ISiteAuthenticator
        => services.AddSingleton<ISiteAuthenticator, T>();

    internal static IServiceCollection AddBuiltInSiteAuthenticators(this IServiceCollection services)
        => services
            .AddSiteAuthenticator<NoAuthenticator>()
            .AddSiteAuthenticator<BearerAuthenticator>()
            .AddSiteAuthenticator<HeaderAuthenticator>()
            .AddSiteAuthenticator<BasicAuthenticator>()
            .AddSiteAuthenticator<ClientCredentialsAuthenticator>();
}

/// <summary><c>none</c>: no sign-in.</summary>
public class NoAuthenticator : ISiteAuthenticator
{
    public string Type => SiteCredentials.None;
    public bool SendsSecret => false;
    public Task<string?> AuthorizeAsync(SiteAuthContext context, HttpRequestMessage request, CancellationToken cancellationToken)
        => Task.FromResult<string?>(null);
}

/// <summary><c>bearer</c>: the secret as a bearer token.</summary>
public class BearerAuthenticator : ISiteAuthenticator
{
    public string Type => SiteCredentials.Bearer;

    public Task<string?> AuthorizeAsync(SiteAuthContext context, HttpRequestMessage request, CancellationToken cancellationToken)
    {
        if (string.IsNullOrEmpty(context.Secret)) return Task.FromResult<string?>(SiteAuthContext.NoSecret);
        request.Headers.Authorization = new AuthenticationHeaderValue("Bearer", context.Secret);
        return Task.FromResult<string?>(null);
    }
}

/// <summary><c>header</c>: the secret in the header <c>headerName</c> names, an API key.</summary>
public class HeaderAuthenticator : ISiteAuthenticator
{
    public string Type => SiteCredentials.Header;

    public Task<string?> AuthorizeAsync(SiteAuthContext context, HttpRequestMessage request, CancellationToken cancellationToken)
    {
        if (context.Credentials.HeaderName is not { Length: > 0 } header) return Task.FromResult<string?>("credentials.headerName is missing");
        if (string.IsNullOrEmpty(context.Secret)) return Task.FromResult<string?>(SiteAuthContext.NoSecret);
        request.Headers.TryAddWithoutValidation(header, context.Secret);
        return Task.FromResult<string?>(null);
    }
}

/// <summary>
///  <c>basic</c>: HTTP Basic, with <c>credentials.username</c> (or the site's clientId) and the
///  secret as the password. WordPress application passwords, for one.
/// </summary>
public class BasicAuthenticator : ISiteAuthenticator
{
    public string Type => SiteCredentials.Basic;

    public Task<string?> AuthorizeAsync(SiteAuthContext context, HttpRequestMessage request, CancellationToken cancellationToken)
    {
        var username = context.Credentials.Username is { Length: > 0 } u ? u : context.Site.ClientId;
        if (string.IsNullOrEmpty(username)) return Task.FromResult<string?>("credentials.username is missing");
        if (username.Contains(':')) return Task.FromResult<string?>("credentials.username can't contain ':'");
        if (string.IsNullOrEmpty(context.Secret)) return Task.FromResult<string?>(SiteAuthContext.NoSecret);

        var value = Convert.ToBase64String(Encoding.UTF8.GetBytes($"{username}:{context.Secret}"));
        request.Headers.Authorization = new AuthenticationHeaderValue("Basic", value);
        return Task.FromResult<string?>(null);
    }
}

/// <summary>
///  <c>clientCredentials</c>: an OAuth token from <c>credentials.tokenPath</c> on the site itself,
///  as the site's clientId with the secret. Tokens are cached per site until shortly before they
///  expire. Umbraco's API users sign in this way.
/// </summary>
public class ClientCredentialsAuthenticator(ILogger<ClientCredentialsAuthenticator> logger) : ISiteAuthenticator
{
    private readonly ConcurrentDictionary<string, (string Token, DateTimeOffset Issued, DateTimeOffset Expires)> _tokens = new();

    // one token request per site at a time: parallel client_credentials requests to the same
    // site can stall (seen on SQLite Umbraco sites), and the others only need to reuse the result.
    private readonly ConcurrentDictionary<string, SemaphoreSlim> _locks = new();

    public string Type => SiteCredentials.ClientCredentials;
    public bool RetryOnUnauthorized => true;

    public async Task<string?> AuthorizeAsync(SiteAuthContext context, HttpRequestMessage request, CancellationToken cancellationToken)
    {
        if (context.SiteUrl(context.Credentials.TokenPath) is not { } tokenUrl) return "credentials.tokenPath must be a path on the site";
        if (string.IsNullOrEmpty(context.Secret)) return SiteAuthContext.NoSecret;

        var token = await GetTokenAsync(context, tokenUrl, cancellationToken);
        if (token is null) return "Could not get an access token for this site";

        request.Headers.Authorization = new AuthenticationHeaderValue("Bearer", token);
        return null;
    }

    private async Task<string?> GetTokenAsync(SiteAuthContext context, Uri tokenUrl, CancellationToken cancellationToken)
    {
        var id = context.Site.Id;
        var asked = DateTimeOffset.UtcNow;
        if (!context.ForceRefresh && Cached(id) is { } token) return token;

        var gate = _locks.GetOrAdd(id, _ => new SemaphoreSlim(1, 1));
        await gate.WaitAsync(cancellationToken);
        try
        {
            // another request may have fetched one while this one waited.
            if (_tokens.TryGetValue(id, out var fresh) && (!context.ForceRefresh || fresh.Issued > asked)
                && fresh.Expires > DateTimeOffset.UtcNow.AddSeconds(30))
            {
                return fresh.Token;
            }

            return await RequestTokenAsync(context, tokenUrl, cancellationToken);
        }
        finally
        {
            gate.Release();
        }
    }

    private string? Cached(string id)
        => _tokens.TryGetValue(id, out var cached) && cached.Expires > DateTimeOffset.UtcNow.AddSeconds(30)
            ? cached.Token
            : null;

    private async Task<string?> RequestTokenAsync(SiteAuthContext context, Uri tokenUrl, CancellationToken cancellationToken)
    {
        var site = context.Site;
        var form = new Dictionary<string, string>
        {
            ["grant_type"] = "client_credentials",
            ["client_id"] = site.ClientId,
            ["client_secret"] = context.Secret!,
        };
        if (!string.IsNullOrWhiteSpace(context.Credentials.Scope)) form["scope"] = context.Credentials.Scope;

        try
        {
            using var response = await context.Client.PostAsync(tokenUrl, new FormUrlEncodedContent(form), cancellationToken);
            if (!response.IsSuccessStatusCode)
            {
                logger.LogWarning("Token request for {site} returned {status}", site.Id, (int)response.StatusCode);
                return null;
            }

            using var doc = JsonDocument.Parse(await response.Content.ReadAsStringAsync(cancellationToken));
            var token = doc.RootElement.GetProperty("access_token").GetString();
            var expiresIn = doc.RootElement.TryGetProperty("expires_in", out var e) ? e.GetInt32() : 300;
            if (token is null) return null;

            _tokens[site.Id] = (token, DateTimeOffset.UtcNow, DateTimeOffset.UtcNow.AddSeconds(expiresIn));
            return token;
        }
        catch (Exception ex) when (ex is HttpRequestException or TaskCanceledException or JsonException or KeyNotFoundException or InvalidOperationException)
        {
            logger.LogWarning(ex, "Token request for {site} failed", site.Id);
            return null;
        }
    }
}
