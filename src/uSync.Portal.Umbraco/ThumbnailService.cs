using System.Collections.Concurrent;
using System.Diagnostics;

namespace uSync.Portal.Umbraco;

using uSync.Portal.Sites;

/// <summary>
///  A screenshot of each site's home page, taken by a headless Edge or Chrome on the dashboard's
///  own machine and kept for a while. A screenshot rather than an iframe, because real sites
///  usually refuse to be framed (X-Frame-Options, frame-ancestors).
/// </summary>
/// <remarks>
///  Thumbnails:Enabled false turns the thumbnail off: no browser is started, and the Info view
///  leaves the picture out. On by default.
///  Thumbnails:BrowserPath picks the browser; otherwise the usual Edge and Chrome install paths
///  are tried. With no browser, there's no thumbnail and the page shows a placeholder.
///  Thumbnails:NoSandbox turns off Chromium's sandbox, which usually can't start inside a
///  container (no user namespaces under Docker's default seccomp profile). The template's
///  Dockerfile sets it; leave it off anywhere else.
/// </remarks>
public class ThumbnailService
{
    public const int Width = 1280;
    public const int Height = 800;

    private static readonly TimeSpan CacheFor = TimeSpan.FromMinutes(10);
    private static readonly TimeSpan Timeout = TimeSpan.FromSeconds(30);

    private readonly ConcurrentDictionary<string, (byte[] Png, DateTimeOffset Taken)> _cache = new();
    private readonly ConcurrentDictionary<string, SemaphoreSlim> _locks = new();
    private readonly IConfiguration _configuration;
    private readonly ILogger<ThumbnailService> _logger;

    public ThumbnailService(IConfiguration configuration, ILogger<ThumbnailService> logger)
    {
        _configuration = configuration;
        _logger = logger;
    }

    /// <summary>Thumbnails:Enabled, read each time so a settings change applies without a restart.</summary>
    public bool Enabled => _configuration.GetValue("Thumbnails:Enabled", true);

    public string? BrowserPath =>
        _configuration["Thumbnails:BrowserPath"] is { Length: > 0 } configured
            ? configured
            : Candidates().FirstOrDefault(File.Exists);

    /// <summary>The cached screenshot, or a new one if it's old or <paramref name="fresh"/> is set. Null if it can't be taken.</summary>
    public async Task<byte[]?> GetAsync(SiteConfig site, bool fresh, CancellationToken cancellationToken)
    {
        if (!Enabled) return null;
        if (!fresh && _cache.TryGetValue(site.Id, out var cached) && cached.Taken > DateTimeOffset.UtcNow - CacheFor)
            return cached.Png;

        // one browser per site at a time; a second request waits and gets the same picture.
        var gate = _locks.GetOrAdd(site.Id, _ => new SemaphoreSlim(1, 1));
        await gate.WaitAsync(cancellationToken);
        try
        {
            if (_cache.TryGetValue(site.Id, out cached) && cached.Taken > DateTimeOffset.UtcNow - TimeSpan.FromSeconds(fresh ? 5 : CacheFor.TotalSeconds))
                return cached.Png;

            var png = await TakeAsync(site.Url);
            if (png is not null) _cache[site.Id] = (png, DateTimeOffset.UtcNow);
            return png;
        }
        finally
        {
            gate.Release();
        }
    }

    private async Task<byte[]?> TakeAsync(string url)
    {
        if (BrowserPath is not { } browser) return null;
        if (!Uri.TryCreate(url, UriKind.Absolute, out var uri) || (uri.Scheme != "http" && uri.Scheme != "https")
            || uri.AbsoluteUri.StartsWith('-')) return null;

        var work = Directory.CreateTempSubdirectory("uds-thumb-");
        var file = Path.Combine(work.FullName, "shot.png");
        try
        {
            var start = new ProcessStartInfo(browser)
            {
                UseShellExecute = false,
                RedirectStandardError = true,
                RedirectStandardOutput = true,
                CreateNoWindow = true,
            };
            foreach (var arg in new[]
            {
                "--headless=new", "--disable-gpu", "--hide-scrollbars", "--mute-audio",
                "--no-first-run", "--no-default-browser-check", "--disable-extensions",
                // only the page itself: no sync, updates, safe-browsing pings or other calls home.
                "--disable-background-networking", "--disable-component-update", "--disable-sync",
                "--disable-default-apps", "--disable-domain-reliability", "--no-pings", "--incognito",
                // started elevated (a portal run as administrator, for the IIS view), Edge and Chrome
                // on Windows relaunch themselves de-elevated and exit at once, so we'd get no picture.
                // Stay in this process instead; the renderer sandbox still applies. Ignored elsewhere.
                "--do-not-de-elevate",
                $"--user-data-dir={work.FullName}", $"--window-size={Width},{Height}",
                $"--screenshot={file}", uri.AbsoluteUri,
            })
            {
                start.ArgumentList.Add(arg);
            }
            if (_configuration.GetValue<bool>("Thumbnails:NoSandbox")) start.ArgumentList.Insert(0, "--no-sandbox");

            using var process = Process.Start(start)!;
            using var timeout = new CancellationTokenSource(Timeout);
            try
            {
                await Task.WhenAll(
                    process.StandardOutput.ReadToEndAsync(timeout.Token),
                    process.StandardError.ReadToEndAsync(timeout.Token),
                    process.WaitForExitAsync(timeout.Token));
            }
            catch (OperationCanceledException)
            {
                process.Kill(entireProcessTree: true);
                _logger.LogWarning("Thumbnail of {url} timed out after {seconds}s", url, Timeout.TotalSeconds);
                return null;
            }

            if (!File.Exists(file))
            {
                _logger.LogWarning("Thumbnail of {url} failed: the browser exited with {code} and no picture", url, process.ExitCode);
                return null;
            }
            return await File.ReadAllBytesAsync(file);
        }
        catch (Exception ex) when (ex is IOException or System.ComponentModel.Win32Exception or InvalidOperationException)
        {
            _logger.LogWarning(ex, "Thumbnail of {url} failed", url);
            return null;
        }
        finally
        {
            // the browser can hold its profile files for a moment after exit.
            for (var i = 0; i < 5; i++)
            {
                try { work.Delete(recursive: true); break; }
                catch (IOException) { await Task.Delay(500); }
                catch (UnauthorizedAccessException) { await Task.Delay(500); }
            }
        }
    }

    private static IEnumerable<string> Candidates()
    {
        foreach (var root in new[]
        {
            Environment.GetEnvironmentVariable("ProgramFiles(x86)"),
            Environment.GetEnvironmentVariable("ProgramFiles"),
            Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData),
        }.Where(r => !string.IsNullOrEmpty(r)))
        {
            yield return Path.Combine(root!, "Microsoft", "Edge", "Application", "msedge.exe");
            yield return Path.Combine(root!, "Google", "Chrome", "Application", "chrome.exe");
        }

        yield return "/usr/bin/chromium";
        yield return "/usr/bin/chromium-browser";
        yield return "/usr/bin/google-chrome";
        yield return "/usr/bin/microsoft-edge";
        yield return "/Applications/Google Chrome.app/Contents/MacOS/Google Chrome";
        yield return "/Applications/Microsoft Edge.app/Contents/MacOS/Microsoft Edge";
    }
}
