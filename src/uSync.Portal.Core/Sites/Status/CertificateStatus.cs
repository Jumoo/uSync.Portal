using System.Collections.Concurrent;
using System.Net.Security;
using System.Net.Sockets;
using System.Security.Cryptography.X509Certificates;

using Microsoft.Extensions.Logging;

namespace uSync.Portal.Sites.Status;

/// <summary>
///  The certificate an https site serves, as a fact in the Info view and the sites table: when it
///  expires, amber from <see cref="WarnDays"/> days before, red from a week before or once it has.
///  The handshake runs from the portal's server and is cached per host for an hour, since status
///  is asked for on every page load and a certificate changes rarely.
/// </summary>
public class CertificateStatus(TimeProvider time, ILogger<CertificateStatus> logger) : ISiteStatusContributor
{
    public const string Label = "Certificate";
    public const int WarnDays = 30;
    public const int DangerDays = 7;

    private static readonly TimeSpan CacheFor = TimeSpan.FromHours(1);
    private static readonly TimeSpan Timeout = TimeSpan.FromSeconds(5);

    private readonly ConcurrentDictionary<string, (DateTimeOffset At, CertificateInfo? Info)> _cache = new();

    public async Task<IEnumerable<StatusFact>> GetFactsAsync(SiteConfig site, CancellationToken cancellationToken)
    {
        if (!Uri.TryCreate(site.Url, UriKind.Absolute, out var uri) || uri.Scheme != Uri.UriSchemeHttps) return [];

        var info = await GetAsync(uri, cancellationToken);
        return info is null ? [] : [Describe(info, time.GetUtcNow())];
    }

    /// <summary>The site's certificate, or null when it couldn't be read (the site being down says enough).</summary>
    public async Task<CertificateInfo?> GetAsync(Uri uri, CancellationToken cancellationToken)
    {
        var key = $"{uri.IdnHost}:{uri.Port}";
        if (_cache.TryGetValue(key, out var cached) && time.GetUtcNow() - cached.At < CacheFor) return cached.Info;

        var info = await ReadAsync(uri, cancellationToken);
        _cache[key] = (time.GetUtcNow(), info);
        return info;
    }

    private async Task<CertificateInfo?> ReadAsync(Uri uri, CancellationToken cancellationToken)
    {
        using var timeout = CancellationTokenSource.CreateLinkedTokenSource(cancellationToken);
        timeout.CancelAfter(Timeout);
        try
        {
            using var tcp = new TcpClient();
            await tcp.ConnectAsync(uri.IdnHost, uri.Port, timeout.Token);

            var errors = SslPolicyErrors.None;
            await using var ssl = new SslStream(tcp.GetStream(), false, (_, _, _, e) =>
            {
                // read it whatever its state: an untrusted or wrong-name certificate is worth showing.
                errors = e;
                return true;
            });
            await ssl.AuthenticateAsClientAsync(new SslClientAuthenticationOptions { TargetHost = uri.IdnHost }, timeout.Token);

            if (ssl.RemoteCertificate is not { } remote) return null;
            using var cert = new X509Certificate2(remote);
            return new CertificateInfo(new DateTimeOffset(cert.NotAfter.ToUniversalTime()), cert.GetNameInfo(X509NameType.SimpleName, false), errors);
        }
        catch (Exception ex) when (ex is not OperationCanceledException || !cancellationToken.IsCancellationRequested)
        {
            logger.LogDebug(ex, "Could not read the certificate for {host}", uri.Authority);
            return null;
        }
    }

    public static StatusFact Describe(CertificateInfo info, DateTimeOffset now)
    {
        var days = (int)Math.Floor((info.NotAfter - now).TotalDays);
        var when = info.NotAfter.UtcDateTime.ToString("yyyy-MM-dd");
        var value = days < 0 ? $"expired {when}"
            : days == 0 ? $"expires today ({when})"
            : $"expires {when} (in {days} day{(days == 1 ? "" : "s")})";

        // a certificate the portal's server doesn't trust is worth knowing, but browsers may differ.
        var problem = info.Errors.HasFlag(SslPolicyErrors.RemoteCertificateNameMismatch) ? "doesn't match the host"
            : info.Errors.HasFlag(SslPolicyErrors.RemoteCertificateChainErrors) ? "not trusted here"
            : null;
        if (problem is not null) value += $", {problem}";

        var color = days < DangerDays ? "danger" : days < WarnDays || problem is not null ? "warning" : "positive";
        return new StatusFact(Label, value, color);
    }
}

public record CertificateInfo(DateTimeOffset NotAfter, string Subject, SslPolicyErrors Errors);
