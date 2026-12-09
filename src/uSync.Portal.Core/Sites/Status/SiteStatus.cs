using System.Text.Json;
using System.Text.Json.Serialization;

using uSync.Portal.Endpoints;

namespace uSync.Portal.Sites.Status;

/// <summary>The states a site can be in, whatever its type.</summary>
public static class SiteState
{
    public const string Up = "up";
    /// <summary>Answering, but not all well: Umbraco not in Run, a health check Degraded.</summary>
    public const string Degraded = "degraded";
    public const string Down = "down";
}

/// <summary>
///  What the site list, the header and the Info view show about a site, the same for every site
///  type: GET /api/sites/{id}/status.
/// </summary>
public record SiteStatus
{
    /// <summary>see <see cref="SiteState"/></summary>
    public required string State { get; init; }

    /// <summary>A word for the status tag, e.g. "Run", "Healthy", "down (503)". Defaults to the state.</summary>
    public string? Label { get; init; }

    /// <summary>The version the site runs, as it reports it (17.8.2+6081291).</summary>
    public string? Version { get; init; }

    /// <summary>What went wrong, when it's down.</summary>
    public string? Error { get; init; }

    /// <summary>How long the status check took to answer, when known.</summary>
    public int? ResponseMs { get; init; }

    /// <summary>More to show in the Info view, from the status provider and contributors.</summary>
    public IReadOnlyList<StatusFact> Facts { get; init; } = [];

    public static SiteStatus Down(string label, string? error = null) => new() { State = SiteState.Down, Label = label, Error = error };
}

/// <summary>One line in the Info view: "Runtime mode: Production", "uSync startup: ...".</summary>
/// <param name="Color">a UUI colour for the value: positive, warning or danger; plain when null</param>
public record StatusFact(string Label, string Value, [property: JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)] string? Color = null);

/// <summary>
///  Reads a site's status, for one site type. With none for a site's type, the portal uses
///  <see cref="HttpStatusProvider"/>. Register from a component:
///  <c>services.AddSingleton&lt;ISiteStatusProvider, MyProvider&gt;()</c>.
/// </summary>
public interface ISiteStatusProvider
{
    /// <summary>The site type it reads, e.g. "umbraco".</summary>
    string Type { get; }

    Task<SiteStatus> GetStatusAsync(SiteConfig site, CancellationToken cancellationToken);
}

/// <summary>
///  Adds facts to any site's status (uSync adds how its startup import went). Asked for every
///  site; return nothing for sites it doesn't apply to. A contributor that fails is left out.
/// </summary>
public interface ISiteStatusContributor
{
    Task<IEnumerable<StatusFact>> GetFactsAsync(SiteConfig site, CancellationToken cancellationToken);
}

/// <summary>
///  Any web site's status. With a <c>status</c> endpoint it calls that (an ASP.NET Core health
///  check works: its Healthy, Degraded or Unhealthy is read); without one, it requests the site's
///  url. A <c>version</c> endpoint, if there is one, gives the version.
/// </summary>
public class HttpStatusProvider(SiteClient client)
{
    public async Task<SiteStatus> GetStatusAsync(SiteConfig site, CancellationToken cancellationToken)
    {
        var version = client.Endpoint(site, SiteEndpoints.Version) is not null
            ? client.GetEndpointAsync(site, SiteEndpoints.Version)
            : null;

        var status = client.Endpoint(site, SiteEndpoints.Status) is not null
            ? await FromStatusEndpoint(site)
            : await FromProbe(site, cancellationToken);

        var versionResult = version is null ? null : await version;
        return versionResult is { IsSuccess: true } ? status with { Version = ReadVersion(versionResult.Body) } : status;
    }

    private async Task<SiteStatus> FromStatusEndpoint(SiteConfig site)
    {
        var timer = System.Diagnostics.Stopwatch.StartNew();
        var response = await client.GetEndpointAsync(site, SiteEndpoints.Status);
        var ms = (int)timer.ElapsedMilliseconds;

        // a health check answers Unhealthy with a 503, and still says so in its body.
        var health = ReadHealth(response.Body);
        return health switch
        {
            "Healthy" => new SiteStatus { State = SiteState.Up, Label = health, ResponseMs = ms },
            "Degraded" => new SiteStatus { State = SiteState.Degraded, Label = health, ResponseMs = ms },
            "Unhealthy" => new SiteStatus { State = SiteState.Down, Label = health, ResponseMs = ms },
            _ when response.IsSuccess => new SiteStatus { State = SiteState.Up, Label = "up", ResponseMs = ms },
            _ => SiteStatus.Down($"down ({response.StatusCode})", PortalResults.Title(response)) with { ResponseMs = ms },
        };
    }

    private async Task<SiteStatus> FromProbe(SiteConfig site, CancellationToken cancellationToken)
    {
        var probe = await client.ProbeAsync(site, cancellationToken);
        var ms = (int)probe.Elapsed.TotalMilliseconds;
        if (probe.Error is { } error) return SiteStatus.Down("down", error) with { ResponseMs = ms };
        return probe.IsUp
            ? new SiteStatus { State = SiteState.Up, Label = "up", ResponseMs = ms }
            : SiteStatus.Down($"down ({probe.StatusCode})") with { ResponseMs = ms };
    }

    /// <summary>The status of an ASP.NET Core health check answer, plain text or JSON.</summary>
    internal static string? ReadHealth(string body)
    {
        var text = body.Trim();
        if (text is "Healthy" or "Degraded" or "Unhealthy") return text;
        try
        {
            using var doc = JsonDocument.Parse(text);
            if (doc.RootElement.ValueKind == JsonValueKind.Object
                && (doc.RootElement.TryGetProperty("status", out var s) || doc.RootElement.TryGetProperty("Status", out s))
                && s.ValueKind == JsonValueKind.String
                && s.GetString() is "Healthy" or "Degraded" or "Unhealthy")
                return s.GetString();
        }
        catch (JsonException) { }
        return null;
    }

    /// <summary>A <c>version</c> (or <c>informationalVersion</c>) in JSON, or a short plain text answer.</summary>
    internal static string? ReadVersion(string body)
    {
        var text = body.Trim();
        try
        {
            using var doc = JsonDocument.Parse(text);
            var root = doc.RootElement;
            if (root.ValueKind == JsonValueKind.String) return Short(root.GetString());
            if (root.ValueKind == JsonValueKind.Object)
            {
                foreach (var name in new[] { "version", "Version", "informationalVersion", "InformationalVersion" })
                    if (root.TryGetProperty(name, out var v) && v.ValueKind == JsonValueKind.String)
                        return Short(v.GetString());
            }
            return null;
        }
        catch (JsonException)
        {
            return Short(text);
        }
    }

    private static string? Short(string? s) => s is { Length: > 0 and <= 64 } && !s.Contains('<') ? s : null;
}

/// <summary>Picks the status provider for a site's type and adds every contributor's facts.</summary>
public class SiteStatusService(
    IEnumerable<ISiteStatusProvider> providers,
    IEnumerable<ISiteStatusContributor> contributors,
    HttpStatusProvider http,
    ILogger<SiteStatusService> logger)
{
    private readonly List<ISiteStatusProvider> _providers = providers.ToList();
    private readonly List<ISiteStatusContributor> _contributors = contributors.ToList();

    public async Task<SiteStatus> GetStatusAsync(SiteConfig site, CancellationToken cancellationToken)
    {
        // the last registered for a type wins, so a site can replace a built-in provider.
        var provider = _providers.LastOrDefault(p => string.Equals(p.Type, site.Type, StringComparison.OrdinalIgnoreCase));

        var statusTask = provider is not null
            ? provider.GetStatusAsync(site, cancellationToken)
            : http.GetStatusAsync(site, cancellationToken);
        var factTasks = _contributors.Select(c => Contribute(c, site, cancellationToken)).ToList();

        var status = await statusTask;
        var facts = (await Task.WhenAll(factTasks)).SelectMany(f => f).ToList();
        return facts.Count == 0 ? status : status with { Facts = [.. status.Facts, .. facts] };
    }

    private async Task<IEnumerable<StatusFact>> Contribute(ISiteStatusContributor contributor, SiteConfig site, CancellationToken cancellationToken)
    {
        try
        {
            return await contributor.GetFactsAsync(site, cancellationToken);
        }
        catch (Exception ex) when (ex is not OperationCanceledException)
        {
            logger.LogWarning(ex, "Status contributor {contributor} failed for {site}", contributor.GetType().Name, site.Id);
            return [];
        }
    }
}
