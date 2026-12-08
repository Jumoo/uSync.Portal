using System.Runtime.InteropServices;

using Microsoft.Web.Administration;

namespace uSync.Portal.Iis;

/// <summary>A site's <c>iis</c> block in sites.json.</summary>
public class IisSiteConfig
{
    /// <summary>The site's name in IIS Manager.</summary>
    public string Site { get; set; } = string.Empty;

    /// <summary>Optional: the app pool. Defaults to the pool of the site's root application.</summary>
    public string? AppPool { get; set; }
}

public enum IisAction { Start, Stop, Recycle }

public record IisState(
    string Site,
    string SiteState,
    string? AppPool,
    string? PoolState,
    /// <summary>other IIS sites use the same pool, so stopping leaves the pool running.</summary>
    bool PoolShared,
    IEnumerable<string> Bindings);

public record IisResult(IisState? State, string? Error = null, int StatusCode = 200)
{
    public static IisResult Fail(string error, int statusCode) => new(null, error, statusCode);
}

/// <summary>Reads and changes IIS through Microsoft.Web.Administration.</summary>
public class IisSites(ILogger<IisSites> logger)
{
    private const int AccessDenied = unchecked((int)0x80070005);

    public IisResult State(IisSiteConfig config) => Use(config, Snapshot);

    public IisResult Run(IisSiteConfig config, IisAction action) => Use(config, (manager, site, pool) =>
    {
        switch (action)
        {
            case IisAction.Start:
                // the pool first, or the site's first request fails with 503.
                if (pool is not null && pool.State is ObjectState.Stopped) pool.Start();
                if (site.State is ObjectState.Stopped) site.Start();
                break;

            case IisAction.Stop:
                if (site.State is ObjectState.Started) site.Stop();
                // a pool other sites use keeps running: stopping it would take them down too.
                if (pool is not null && !IsShared(manager, site, pool.Name) && pool.State is ObjectState.Started) pool.Stop();
                break;

            case IisAction.Recycle:
                if (pool is null) return IisResult.Fail("The site has no app pool to recycle", 409);
                if (pool.State is not ObjectState.Started) return IisResult.Fail($"The app pool is {pool.State}, not running", 409);
                pool.Recycle();
                break;
        }
        return Snapshot(manager, site, pool);
    });

    private IisResult Use(IisSiteConfig config, Func<ServerManager, Site, ApplicationPool?, IisResult> work)
    {
        if (!OperatingSystem.IsWindows())
            return IisResult.Fail("IIS is only on Windows; the portal isn't running on Windows", 501);

        try
        {
            using var manager = new ServerManager();
            if (manager.Sites[config.Site] is not { } site)
                return IisResult.Fail($"There's no IIS site called '{config.Site}' on this server", 404);

            var poolName = PoolName(site, config);
            var pool = poolName is null ? null : manager.ApplicationPools[poolName];
            if (poolName is not null && pool is null)
                return IisResult.Fail($"There's no IIS app pool called '{poolName}' on this server", 404);

            return work(manager, site, pool);
        }
        catch (Exception ex) when (ex is UnauthorizedAccessException || ex is COMException { HResult: AccessDenied })
        {
            logger.LogWarning(ex, "No access to IIS for {site}", config.Site);
            return IisResult.Fail("The portal can't manage IIS: it needs to run as an administrator, or as an identity given rights to IIS", 503);
        }
        catch (Exception ex) when (ex is COMException or FileNotFoundException or DllNotFoundException)
        {
            logger.LogWarning(ex, "IIS call failed for {site}", config.Site);
            return IisResult.Fail($"IIS isn't available here: {ex.Message}", 503);
        }
    }

    private static string? PoolName(Site site, IisSiteConfig config)
        => !string.IsNullOrWhiteSpace(config.AppPool) ? config.AppPool : site.Applications["/"]?.ApplicationPoolName;

    private static bool IsShared(ServerManager manager, Site site, string poolName)
        => manager.Sites.Where(s => s.Id != site.Id)
            .SelectMany(s => s.Applications)
            .Any(a => string.Equals(a.ApplicationPoolName, poolName, StringComparison.OrdinalIgnoreCase));

    private static IisResult Snapshot(ServerManager manager, Site site, ApplicationPool? pool)
        => new(new IisState(
            site.Name,
            ReadState(() => site.State),
            pool?.Name,
            pool is null ? null : ReadState(() => pool.State),
            pool is not null && IsShared(manager, site, pool.Name),
            site.Bindings.Select(b => $"{b.Protocol}://{(b.Host is { Length: > 0 } h ? h : "*")}:{b.EndPoint?.Port}").ToList()));

    /// <summary>State throws when W3SVC/WAS isn't running; show that instead of failing.</summary>
    private static string ReadState(Func<ObjectState> read)
    {
        try { return read().ToString(); }
        catch (COMException) { return "Unknown"; }
    }
}
