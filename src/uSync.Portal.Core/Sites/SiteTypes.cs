namespace uSync.Portal.Sites;

/// <summary>
///  A kind of site the portal can manage: Umbraco, any web site ("http"), or one a component
///  adds. A site picks its type with <c>type</c> in sites.json.
/// </summary>
/// <remarks>
///  Register one from a component: <c>services.AddSiteType(new SiteType { Type = "my-cms", ... })</c>.
///  The type says how to sign in to the site, which paths the portal may call on it and where
///  its well-known endpoints are. How its status is read is a separate
///  <see cref="Status.ISiteStatusProvider"/>; with none, the portal requests the site's url.
/// </remarks>
public class SiteType
{
    /// <summary>The name sites.json uses, e.g. "umbraco".</summary>
    public required string Type { get; init; }

    /// <summary>Shown to people, e.g. "Umbraco".</summary>
    public string? DisplayName { get; init; }

    /// <summary>
    ///  Paths on the site the portal may call, as prefixes (Umbraco: <c>/umbraco/</c>). The site's
    ///  endpoints are always allowed too. Anything else is refused before it leaves the portal.
    /// </summary>
    public IReadOnlyList<string> PathPrefixes { get; init; } = [];

    /// <summary>The type's own endpoints by name (see <see cref="SiteEndpoints"/>); a site's own win.</summary>
    public IReadOnlyDictionary<string, string> Endpoints { get; init; } = new Dictionary<string, string>();

    /// <summary>How to sign in to a site of this type when the site doesn't say.</summary>
    public SiteCredentials Credentials { get; init; } = new();

    /// <summary>Links for the site's header, beside its url (Umbraco: the backoffice).</summary>
    public Func<SiteConfig, IEnumerable<SiteLink>>? Links { get; init; }
}

/// <summary>The names of the endpoints the portal itself knows about.</summary>
public static class SiteEndpoints
{
    /// <summary>
    ///  Answers whether the site is up. Without one, the portal requests the site's url. An
    ///  ASP.NET Core health check (<c>/health</c>) works: Degraded and Unhealthy are read from it.
    /// </summary>
    public const string Status = "status";

    /// <summary>Answers the site's version: JSON with a <c>version</c> property, or plain text.</summary>
    public const string Version = "version";

    /// <summary>Answers the commit the site runs: JSON with <c>commit</c> (and <c>branch</c>, <c>source</c>).</summary>
    public const string DeploymentInfo = "deploymentInfo";
}

/// <summary>A link in a site's header.</summary>
public class SiteLink
{
    public string Label { get; set; } = string.Empty;
    public string Url { get; set; } = string.Empty;
}

/// <summary>
///  How the portal signs in to a site. The secret is always the site's <c>secretRef</c>, and the
///  client id its <c>clientId</c>. Each type is an <see cref="ISiteAuthenticator"/>.
/// </summary>
public class SiteCredentials
{
    public const string None = "none";
    public const string Bearer = "bearer";
    public const string Header = "header";
    public const string Basic = "basic";
    public const string ClientCredentials = "clientCredentials";

    /// <summary>
    ///  <c>none</c>; <c>bearer</c> (the secret as a bearer token); <c>header</c> (the secret in
    ///  <see cref="HeaderName"/>, an API key); <c>basic</c> (HTTP Basic, <see cref="Username"/>
    ///  and the secret); <c>clientCredentials</c> (an OAuth token from <see cref="TokenPath"/> on
    ///  the site itself); or one a component adds.
    /// </summary>
    public string Type { get; set; } = None;

    /// <summary>For <c>basic</c>: the user name. The site's clientId when it's left out.</summary>
    public string? Username { get; set; }

    /// <summary>For <c>header</c>: the header the secret goes in, e.g. X-Api-Key.</summary>
    public string? HeaderName { get; set; }

    /// <summary>
    ///  For <c>clientCredentials</c>: the token endpoint's path on the site. Always on the site's
    ///  own address, so the secret never goes anywhere else.
    /// </summary>
    public string? TokenPath { get; set; }

    /// <summary>For <c>clientCredentials</c>: the scope to ask for, if the server wants one.</summary>
    public string? Scope { get; set; }

    /// <summary>Anything else a component's authenticator needs. Never a secret: those go under secretRef.</summary>
    public Dictionary<string, string>? Options { get; set; }
}

/// <summary>The site types the portal knows, from every component.</summary>
public class SiteTypes
{
    /// <summary>Any web site: no sign-in unless sites.json sets one, and only its own endpoints.</summary>
    public static readonly SiteType Http = new() { Type = "http", DisplayName = "Web site" };

    private readonly Dictionary<string, SiteType> _types;

    public SiteTypes(IEnumerable<SiteType> types)
    {
        _types = new(StringComparer.OrdinalIgnoreCase) { [Http.Type] = Http };
        // a later registration of the same name wins, so a site can replace a built-in type.
        foreach (var type in types) _types[type.Type] = type;
    }

    public IEnumerable<SiteType> All => _types.Values;

    /// <summary>The site's type, or null when no component registered it.</summary>
    public SiteType? For(SiteConfig site) => _types.GetValueOrDefault(site.Type);

    /// <summary>The site's own endpoint, else its type's, or null.</summary>
    public string? Endpoint(SiteConfig site, string name)
    {
        if (site.Endpoints is { } own)
        {
            foreach (var (key, path) in own)
                if (string.Equals(key, name, StringComparison.OrdinalIgnoreCase) && !string.IsNullOrWhiteSpace(path))
                    return path;
        }
        return For(site)?.Endpoints.GetValueOrDefault(name);
    }

    public SiteCredentials Credentials(SiteConfig site) => site.Credentials ?? For(site)?.Credentials ?? new();

    /// <summary>
    ///  May the portal call <paramref name="path"/> on the site: under one of its type's prefixes,
    ///  or one of its endpoints (with or without a query). Always a plain local path.
    /// </summary>
    public bool IsAllowedPath(SiteConfig site, string path)
    {
        if (!IsLocalPath(path)) return false;
        var bare = path.Split('?', 2)[0];

        if (For(site) is { } type && type.PathPrefixes.Any(p => bare.StartsWith(p, StringComparison.OrdinalIgnoreCase)))
            return true;

        var endpoints = (site.Endpoints?.Values ?? Enumerable.Empty<string>())
            .Concat(For(site)?.Endpoints.Values ?? Enumerable.Empty<string>());
        return endpoints.Any(e => string.Equals(e.Split('?', 2)[0], bare, StringComparison.OrdinalIgnoreCase));
    }

    /// <summary>The links for the site's header: its type's, then its own. Only http(s) urls.</summary>
    public IEnumerable<SiteLink> Links(SiteConfig site)
        => (For(site)?.Links?.Invoke(site) ?? [])
            .Concat(site.Links ?? [])
            .Where(l => !string.IsNullOrWhiteSpace(l.Label)
                && Uri.TryCreate(l.Url, UriKind.Absolute, out var u)
                && (u.Scheme == Uri.UriSchemeHttps || u.Scheme == Uri.UriSchemeHttp));

    /// <summary>
    ///  A path that can only mean this site: starts with one slash, no backslashes, no scheme,
    ///  no dot segments. "//elsewhere/x" would otherwise leave the site.
    /// </summary>
    public static bool IsLocalPath(string? path)
        => path is { Length: > 0 } && path[0] == '/'
            && !path.StartsWith("//") && !path.Contains('\\') && !path.Contains("://")
            && !path.Split('?', 2)[0].Split('/').Any(s => s is "." or ".." || s.Contains("%2e", StringComparison.OrdinalIgnoreCase));
}

public static class SiteTypeExtensions
{
    /// <summary>Adds a site type sites.json can use.</summary>
    public static IServiceCollection AddSiteType(this IServiceCollection services, SiteType type)
        => services.AddSingleton(type);
}
