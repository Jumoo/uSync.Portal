using Microsoft.Extensions.Hosting;
using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Options;

using uSync.Portal.Sites;

namespace uSync.Portal.Alerts;

/// <summary>
///  Checks every site in the background and sends what changed to the alert channels. Runs only
///  when a channel is set up. What's raised is kept in memory, so a restart can send an alert
///  again for something still wrong.
/// </summary>
public class AlertMonitor(
    SiteRegistry registry,
    IEnumerable<IAlertCheck> checks,
    IEnumerable<IAlertChannel> channels,
    IOptionsMonitor<AlertOptions> options,
    TimeProvider time,
    ILogger<AlertMonitor> logger) : BackgroundService
{
    private readonly List<IAlertCheck> _checks = checks.ToList();
    private readonly List<IAlertChannel> _channels = channels.ToList();
    private readonly AlertTracker _tracker = new();

    protected override async Task ExecuteAsync(CancellationToken stoppingToken)
    {
        var enabled = _channels.Where(c => c.Enabled).Select(c => c.Name).ToList();
        if (enabled.Count == 0)
        {
            logger.LogInformation("Alerts are off: no alert channel is set up (Alerts:Webhook:Url or Alerts:Email:Host)");
            return;
        }
        logger.LogInformation("Alerts on: {channels}, every {interval}", string.Join(", ", enabled), Interval);

        // let the portal finish starting before the first round.
        await Task.Delay(TimeSpan.FromSeconds(15), time, stoppingToken);
        while (!stoppingToken.IsCancellationRequested)
        {
            try { await CheckAllAsync(stoppingToken); }
            catch (Exception ex) when (ex is not OperationCanceledException)
            {
                logger.LogWarning(ex, "Alert checks failed");
            }
            await Task.Delay(Interval, time, stoppingToken);
        }
    }

    private TimeSpan Interval => options.CurrentValue.Interval < TimeSpan.FromSeconds(30) ? TimeSpan.FromSeconds(30) : options.CurrentValue.Interval;

    public async Task CheckAllAsync(CancellationToken cancellationToken)
    {
        var sites = registry.All.ToList();
        var seen = await Task.WhenAll(sites.Select(async s => (site: s, conditions: await CheckAsync(s, cancellationToken))));

        var now = time.GetUtcNow();
        var alerts = _tracker.Update(seen.ToDictionary(x => x.site.Id, x => x.conditions), sites.Select(s => s.Id))
            .Select(change =>
            {
                var site = sites.FirstOrDefault(s => s.Id == change.SiteId);
                return new Alert(change.Event, new AlertSite(change.SiteId, site?.Name ?? change.SiteId, site?.Url ?? string.Empty), change.Condition, now);
            })
            .ToList();

        foreach (var alert in alerts) await SendAsync(alert, cancellationToken);
    }

    private async Task<IReadOnlyList<AlertCondition>> CheckAsync(SiteConfig site, CancellationToken cancellationToken)
    {
        var results = await Task.WhenAll(_checks.Select(async check =>
        {
            try { return await check.CheckAsync(site, cancellationToken); }
            catch (Exception ex) when (ex is not OperationCanceledException)
            {
                logger.LogDebug(ex, "Alert check {check} failed for {site}", check.GetType().Name, site.Id);
                return [];
            }
        }));
        return results.SelectMany(r => r).ToList();
    }

    private async Task SendAsync(Alert alert, CancellationToken cancellationToken)
    {
        logger.LogInformation("ALERT {event} {site}: {title}", alert.Event, alert.Site.Id, alert.Condition.Title);
        foreach (var channel in _channels.Where(c => c.Enabled))
        {
            try { await channel.SendAsync(alert, cancellationToken); }
            catch (Exception ex) when (ex is not OperationCanceledException)
            {
                logger.LogWarning(ex, "Could not send the alert for {site} to {channel}", alert.Site.Id, channel.Name);
            }
        }
    }
}

/// <summary>
///  Turns what each round of checks saw into alerts: raised when a condition is seen twice in a
///  row (so one slow answer isn't an alert), resolved when a raised one is no longer seen.
/// </summary>
public class AlertTracker
{
    public record Change(string Event, string SiteId, AlertCondition Condition);

    /// <summary>conditions seen last round and not yet raised</summary>
    private Dictionary<(string Site, string Key), AlertCondition> _pending = [];
    private readonly Dictionary<(string Site, string Key), AlertCondition> _raised = [];

    public IReadOnlyCollection<AlertCondition> Raised => _raised.Values;

    /// <param name="seen">every site checked this round, and what it found</param>
    /// <param name="sites">the sites there are now: alerts for one taken out of sites.json are dropped quietly</param>
    public List<Change> Update(IReadOnlyDictionary<string, IReadOnlyList<AlertCondition>> seen, IEnumerable<string> sites)
    {
        var changes = new List<Change>();
        var now = seen.SelectMany(s => s.Value.Select(c => (key: (s.Key, c.Key), condition: c)))
            .GroupBy(x => x.key).ToDictionary(g => g.Key, g => g.First().condition);

        foreach (var (key, condition) in now)
        {
            if (_raised.ContainsKey(key)) continue;
            if (_pending.ContainsKey(key))
            {
                _raised[key] = condition;
                changes.Add(new Change(AlertEvent.Raised, key.Item1, condition));
            }
        }

        var current = sites.ToHashSet();
        foreach (var key in _raised.Keys.ToList())
        {
            if (!current.Contains(key.Site)) { _raised.Remove(key); continue; }
            if (!now.ContainsKey(key))
            {
                changes.Add(new Change(AlertEvent.Resolved, key.Site, _raised[key]));
                _raised.Remove(key);
            }
        }

        _pending = now.Where(x => !_raised.ContainsKey(x.Key)).ToDictionary();
        return changes;
    }
}
