using System.Net;
using System.Net.Sockets;
using System.Runtime.InteropServices;
using System.Security.Cryptography;
using System.Security.Cryptography.X509Certificates;
using System.Text.RegularExpressions;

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
    long SiteId,
    string SiteState,
    string? PhysicalPath,
    bool AutoStart,
    IisPoolInfo? Pool,
    IEnumerable<IisBindingInfo> Bindings);

public record IisPoolInfo(
    string Name,
    string State,
    /// <summary>other IIS sites use the same pool, so stopping leaves the pool running.</summary>
    bool Shared,
    /// <summary>empty when the pool runs no managed code (the usual for .NET Core and later).</summary>
    string RuntimeVersion,
    string PipelineMode,
    string Identity,
    string StartMode);

public record IisBindingInfo(
    /// <summary>What add and remove name the binding by: protocol and IIS's ip:port:host.</summary>
    string Key,
    string Protocol,
    string Address,
    int? Port,
    string Host,
    string? Thumbprint,
    string? CertificateStore,
    bool Sni);

/// <summary>A binding to add, from the browser. Everything is checked before IIS sees it.</summary>
public record IisBindingRequest(string Protocol, string? Address, int Port, string? Host, string? Thumbprint, string? CertificateStore);

/// <summary>Add a binding, or with <see cref="Replace"/> (a binding's key) change one.</summary>
public record IisBindingChange(IisBindingRequest Binding, string? Replace);

public record IisBindingRemove(string Key);

public record IisCertificate(string Thumbprint, string Subject, string? FriendlyName, IEnumerable<string> DnsNames, DateTime NotAfter, string Store);

public record IisResult(IisState? State, string? Error = null, int StatusCode = 200)
{
    public static IisResult Fail(string error, int statusCode) => new(null, error, statusCode);
}

/// <summary>Reads and changes IIS through Microsoft.Web.Administration.</summary>
public partial class IisSites(ILogger<IisSites> logger)
{
    private const int AccessDenied = unchecked((int)0x80070005);
    private const string NoAccess = "The portal can't manage IIS: it needs to run as an administrator, or as an identity given rights to IIS";

    /// <summary>The certificate stores IIS binds from: Personal, and Web Hosting.</summary>
    private static readonly string[] CertificateStores = ["My", "WebHosting"];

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

    /// <summary>Adds a binding, or replaces the one named by <c>Replace</c>, in one commit.</summary>
    public IisResult SetBinding(IisSiteConfig config, IisBindingChange change) => Use(config, (manager, site, pool) =>
    {
        var (b, error) = Validate(change.Binding);
        if (b is null) return IisResult.Fail(error!, 400);

        Binding? replacing = null;
        if (change.Replace is { Length: > 0 } key && (replacing = Find(site, key)) is null)
            return IisResult.Fail("That binding isn't on the site any more. Refresh and try again.", 409);

        // IIS takes a clash without complaint, then one of the two sites won't start.
        var clash = manager.Sites
            .SelectMany(s => s.Bindings.Select(x => (site: s, binding: x)))
            .FirstOrDefault(x => x.binding != replacing && IsWeb(x.binding.Protocol)
                && string.Equals(x.binding.BindingInformation, b.Information, StringComparison.OrdinalIgnoreCase));
        if (clash.binding is not null)
            return IisResult.Fail(clash.site.Id == site.Id
                ? $"The site already has a binding on {b.Information}"
                : $"The IIS site '{clash.site.Name}' already uses {b.Information}", 409);

        if (b.Protocol == "https" && !HasCertificate(b.Thumbprint!, b.Store!))
            return IisResult.Fail($"There's no certificate {b.Thumbprint} with a private key in the {b.Store} store", 400);

        if (replacing is not null) site.Bindings.Remove(replacing);
        if (b.Protocol == "https")
            site.Bindings.Add(b.Information, Convert.FromHexString(b.Thumbprint!), b.Store!, b.Host.Length > 0 ? SslFlags.Sni : SslFlags.None);
        else
            site.Bindings.Add(b.Information, b.Protocol);

        manager.CommitChanges();
        return Reload(config);
    });

    public IisResult RemoveBinding(IisSiteConfig config, string key) => Use(config, (manager, site, pool) =>
    {
        if (Find(site, key) is not { } binding)
            return IisResult.Fail("That binding isn't on the site any more. Refresh and try again.", 409);
        if (site.Bindings.Count(x => IsWeb(x.Protocol)) == 1 && IsWeb(binding.Protocol))
            return IisResult.Fail("That's the site's only binding: add another before removing it", 409);

        site.Bindings.Remove(binding);
        manager.CommitChanges();
        return Reload(config);
    });

    /// <summary>Server certificates IIS could bind: in the machine's Personal or Web Hosting store, with a private key.</summary>
    public (IEnumerable<IisCertificate>? Certificates, string? Error, int StatusCode) Certificates()
    {
        if (!OperatingSystem.IsWindows()) return (null, "IIS is only on Windows; the portal isn't running on Windows", 501);
        try
        {
            var list = new List<IisCertificate>();
            foreach (var storeName in CertificateStores)
            {
                using var store = new X509Store(storeName, StoreLocation.LocalMachine);
                try { store.Open(OpenFlags.ReadOnly | OpenFlags.OpenExistingOnly); }
                catch (CryptographicException) { continue; } // no Web Hosting store on this machine
                foreach (var cert in store.Certificates)
                {
                    using (cert)
                    {
                        if (!cert.HasPrivateKey || !IsServerCertificate(cert)) continue;
                        list.Add(new IisCertificate(cert.Thumbprint, cert.GetNameInfo(X509NameType.SimpleName, false), NullIfEmpty(cert.FriendlyName),
                            DnsNames(cert), cert.NotAfter.ToUniversalTime(), storeName));
                    }
                }
            }
            return (list.OrderByDescending(c => c.NotAfter).ToList(), null, 200);
        }
        catch (Exception ex) when (ex is UnauthorizedAccessException or CryptographicException)
        {
            logger.LogWarning(ex, "Couldn't read the machine's certificates");
            return (null, NoAccess, 503);
        }
    }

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
            return IisResult.Fail(NoAccess, 503);
        }
        catch (Exception ex) when (ex is COMException or FileNotFoundException or DllNotFoundException)
        {
            logger.LogWarning(ex, "IIS call failed for {site}", config.Site);
            return IisResult.Fail($"IIS isn't available here: {ex.Message}", 503);
        }
    }

    /// <summary>After a commit: a fresh ServerManager, so the state is what IIS now has.</summary>
    private IisResult Reload(IisSiteConfig config) => State(config);

    private record ValidBinding(string Protocol, string Information, string Host, string? Thumbprint, string? Store);

    private static (ValidBinding? Binding, string? Error) Validate(IisBindingRequest r)
    {
        var protocol = r.Protocol?.Trim().ToLowerInvariant();
        if (protocol is not ("http" or "https")) return (null, "The protocol must be http or https");
        if (r.Port is < 1 or > 65535) return (null, "The port must be between 1 and 65535");

        var host = r.Host?.Trim().ToLowerInvariant() ?? string.Empty;
        if (host.Length > 0 && !HostName().IsMatch(host)) return (null, $"'{r.Host}' isn't a valid host name");

        var address = r.Address?.Trim() ?? string.Empty;
        if (address is "" or "*") address = "*";
        else if (!IPAddress.TryParse(address, out var ip)) return (null, $"'{r.Address}' isn't an IP address");
        else address = ip.AddressFamily == AddressFamily.InterNetworkV6 ? $"[{ip}]" : ip.ToString();

        string? thumbprint = null, store = null;
        if (protocol == "https")
        {
            thumbprint = r.Thumbprint?.Replace(" ", "").ToUpperInvariant();
            if (thumbprint is null || !Thumbprint().IsMatch(thumbprint)) return (null, "An https binding needs a certificate");
            store = CertificateStores.FirstOrDefault(s => string.Equals(s, r.CertificateStore, StringComparison.OrdinalIgnoreCase));
            if (store is null) return (null, "The certificate store must be My or WebHosting");
        }

        return (new ValidBinding(protocol, $"{address}:{r.Port}:{host}", host, thumbprint, store), null);
    }

    private static Binding? Find(Site site, string key)
        => site.Bindings.FirstOrDefault(b => string.Equals(KeyOf(b), key, StringComparison.OrdinalIgnoreCase));

    private static string KeyOf(Binding b) => $"{b.Protocol} {b.BindingInformation}";

    private static bool IsWeb(string protocol) => protocol is "http" or "https";

    private static bool HasCertificate(string thumbprint, string storeName)
    {
        using var store = new X509Store(storeName, StoreLocation.LocalMachine);
        store.Open(OpenFlags.ReadOnly | OpenFlags.OpenExistingOnly);
        var found = store.Certificates.Find(X509FindType.FindByThumbprint, thumbprint, validOnly: false);
        var has = found.Any(c => c.HasPrivateKey);
        foreach (var c in found) c.Dispose();
        return has;
    }

    /// <summary>No EKU means any use; otherwise it must allow server authentication.</summary>
    private static bool IsServerCertificate(X509Certificate2 cert)
        => cert.Extensions.OfType<X509EnhancedKeyUsageExtension>().FirstOrDefault() is not { } eku
            || eku.EnhancedKeyUsages.Cast<Oid>().Any(o => o.Value == "1.3.6.1.5.5.7.3.1");

    private static List<string> DnsNames(X509Certificate2 cert)
        => cert.Extensions.OfType<X509SubjectAlternativeNameExtension>().FirstOrDefault()?.EnumerateDnsNames().ToList() ?? [];

    private static string? NullIfEmpty(string? s) => string.IsNullOrWhiteSpace(s) ? null : s;

    private static string? PoolName(Site site, IisSiteConfig config)
        => !string.IsNullOrWhiteSpace(config.AppPool) ? config.AppPool : site.Applications["/"]?.ApplicationPoolName;

    private static bool IsShared(ServerManager manager, Site site, string poolName)
        => manager.Sites.Where(s => s.Id != site.Id)
            .SelectMany(s => s.Applications)
            .Any(a => string.Equals(a.ApplicationPoolName, poolName, StringComparison.OrdinalIgnoreCase));

    private static IisResult Snapshot(ServerManager manager, Site site, ApplicationPool? pool)
        => new(new IisState(
            site.Name,
            site.Id,
            ReadState(() => site.State),
            site.Applications["/"]?.VirtualDirectories["/"]?.PhysicalPath,
            site.ServerAutoStart,
            pool is null ? null : new IisPoolInfo(
                pool.Name,
                ReadState(() => pool.State),
                IsShared(manager, site, pool.Name),
                pool.ManagedRuntimeVersion ?? string.Empty,
                pool.ManagedPipelineMode.ToString(),
                pool.ProcessModel.IdentityType == ProcessModelIdentityType.SpecificUser ? pool.ProcessModel.UserName : pool.ProcessModel.IdentityType.ToString(),
                pool.StartMode.ToString()),
            site.Bindings.Select(ToInfo).ToList()));

    private static IisBindingInfo ToInfo(Binding b)
    {
        // IIS keeps ip:port:host; the ip may be an [IPv6] in brackets.
        var info = b.BindingInformation ?? string.Empty;
        var hostSep = info.LastIndexOf(':');
        var portSep = hostSep > 0 ? info.LastIndexOf(':', hostSep - 1) : -1;
        var address = portSep > 0 ? info[..portSep] : info;
        int? port = portSep >= 0 && int.TryParse(info[(portSep + 1)..hostSep], out var p) ? p : null;
        var host = hostSep >= 0 ? info[(hostSep + 1)..] : string.Empty;

        var https = b.Protocol == "https";
        return new IisBindingInfo(
            KeyOf(b), b.Protocol, address.Length == 0 ? "*" : address, port, host,
            https && b.CertificateHash is { Length: > 0 } hash ? Convert.ToHexString(hash) : null,
            https ? NullIfEmpty(b.CertificateStoreName) : null,
            https && b.SslFlags.HasFlag(SslFlags.Sni));
    }

    /// <summary>State throws when W3SVC/WAS isn't running; show that instead of failing.</summary>
    private static string ReadState(Func<ObjectState> read)
    {
        try { return read().ToString(); }
        catch (COMException) { return "Unknown"; }
    }

    /// <summary>A DNS name, or a wildcard one (*.example.com), which IIS 10 allows.</summary>
    [GeneratedRegex(@"^(?=.{1,253}$)(\*\.)?([a-z0-9]([a-z0-9-]{0,61}[a-z0-9])?\.)*[a-z0-9]([a-z0-9-]{0,61}[a-z0-9])?$")]
    private static partial Regex HostName();

    [GeneratedRegex("^[0-9A-F]{40}$")]
    private static partial Regex Thumbprint();
}
