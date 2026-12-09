using Microsoft.Extensions.Options;

namespace uSync.Portal.Sites;

public class SiteConfig
{
    /// <summary>The site type when sites.json doesn't give one, for files written before there were types.</summary>
    public const string DefaultType = "umbraco";

    public string Id { get; set; } = string.Empty;
    public string Name { get; set; } = string.Empty;
    public string? Group { get; set; }
    public string Url { get; set; } = string.Empty;

    /// <summary>
    ///  What kind of site this is: "umbraco", "http" (any web site), or another a component
    ///  registers (see <see cref="SiteType"/>). Picks how the portal signs in to the site, which
    ///  paths it may call there, how its status is read and which views it gets.
    /// </summary>
    public string Type { get; set; } = DefaultType;

    /// <summary>Umbraco: where the Backoffice link goes, when it isn't {url}/umbraco.</summary>
    public string? BackofficeUrl { get; set; }

    public string ClientId { get; set; } = string.Empty;

    /// <summary>
    ///  configuration key that holds the client secret. Never the secret itself.
    /// </summary>
    public string SecretRef { get; set; } = string.Empty;

    public List<string> Features { get; set; } = [];

    public DeployConfig? Deploy { get; set; }

    /// <summary>
    ///  How the portal signs in to the site. Leave it out to use the site type's own way
    ///  (Umbraco: client credentials at the backoffice token endpoint).
    /// </summary>
    public SiteCredentials? Credentials { get; set; }

    /// <summary>
    ///  Paths on the site for the things the portal asks every site type about, by name:
    ///  <c>status</c>, <c>version</c>, <c>deploymentInfo</c> (see <see cref="SiteEndpoints"/>).
    ///  They add to, or replace, the site type's own. The portal may call these paths.
    /// </summary>
    public Dictionary<string, string>? Endpoints { get; set; }

    /// <summary>More links for the site's header, beside its url and any its type adds.</summary>
    public List<SiteLink>? Links { get; set; }

    public bool Is(string type) => string.Equals(Type, type, StringComparison.OrdinalIgnoreCase);

    public bool Has(string feature) => Features.Contains(feature, StringComparer.OrdinalIgnoreCase);

    /// <summary>
    ///  What's wrong with the site's url for sending it a secret, or null: it must be an absolute
    ///  http(s) url, and https unless the site is on this machine.
    /// </summary>
    public string? UrlProblem()
    {
        if (!Uri.TryCreate(Url, UriKind.Absolute, out var uri) || (uri.Scheme != Uri.UriSchemeHttps && uri.Scheme != Uri.UriSchemeHttp))
            return $"site '{Id}': url '{Url}' isn't an http(s) address";
        if (uri.Scheme == Uri.UriSchemeHttp && !uri.IsLoopback)
            return $"site '{Id}': url '{Url}' is plain HTTP, so its client secret and tokens would cross the network unencrypted";
        return null;
    }
}

/// <summary>
///  How to deploy a site: the provider (Type), and what that provider deploys.
/// </summary>
public class DeployConfig
{
    /// <summary>the deploy provider: "github", or any other a component registers</summary>
    public string Type { get; set; } = "github";

    /// <summary>the repository, in the provider's form (GitHub: owner/name)</summary>
    public string Repo { get; set; } = string.Empty;

    /// <summary>
    ///  what the provider runs to deploy (GitHub: the workflow file, deploy.yml). Leave it out for
    ///  a site that only tracks a branch (a dev copy): the portal shows whether it's in step, with
    ///  no Deploy button.
    /// </summary>
    public string? Workflow { get; set; }

    /// <summary>
    ///  the branch this site tracks and deploys from. Fixed here: the dashboard never takes a ref
    ///  from the browser.
    /// </summary>
    public string Ref { get; set; } = "main";

    /// <summary>
    ///  Optional: the branch this site's branch is promoted from (release/live from main).
    ///  Promoting fast-forwards Ref to that branch's head; it never merges or forces.
    /// </summary>
    public string? PromoteFrom { get; set; }

    /// <summary>inputs or variables passed to the deploy, also fixed in config</summary>
    public Dictionary<string, string>? Inputs { get; set; }

    /// <summary>anything else a provider needs (an Azure DevOps organisation and project, say)</summary>
    public Dictionary<string, string>? Options { get; set; }
}

/// <summary>
///  The shape of sites.json.
/// </summary>
public class SitesOptions
{
    public List<SiteConfig> Sites { get; set; } = [];
}

/// <summary>
///  The sites the dashboard knows about, from sites.json. The file is watched, so
///  editing it takes effect without a restart.
/// </summary>
public class SiteRegistry
{
    private readonly IOptionsMonitor<SitesOptions> _options;
    private readonly IConfiguration _configuration;

    public SiteRegistry(IOptionsMonitor<SitesOptions> options, IConfiguration configuration)
    {
        _options = options;
        _configuration = configuration;
    }

    public IEnumerable<SiteConfig> All => _options.CurrentValue.Sites;

    public SiteConfig? Get(string id)
        => All.FirstOrDefault(s => string.Equals(s.Id, id, StringComparison.OrdinalIgnoreCase));

    /// <summary>
    ///  A component's own block on a site in sites.json (e.g. <c>"iis": { ... }</c>), bound to
    ///  <typeparamref name="T"/>. Lets a component add settings without a change to
    ///  <see cref="SiteConfig"/>. Null when the site or the block isn't there.
    /// </summary>
    public T? GetSection<T>(string id, string name) where T : class
    {
        foreach (var site in _configuration.GetSection("sites").GetChildren())
        {
            if (!string.Equals(site["id"], id, StringComparison.OrdinalIgnoreCase)) continue;
            var section = site.GetSection(name);
            return section.Exists() ? section.Get<T>() : null;
        }
        return null;
    }

    /// <summary>
    ///  secretRef is a configuration key, so the secret can come from user secrets,
    ///  an environment variable (SiteSecrets__source) or Key Vault (SiteSecrets--source).
    /// </summary>
    public string? GetSecret(SiteConfig site)
        => string.IsNullOrWhiteSpace(site.SecretRef) ? null : _configuration[site.SecretRef];
}
