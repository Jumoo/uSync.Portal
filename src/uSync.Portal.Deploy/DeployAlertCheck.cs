using uSync.Portal.Alerts;
using uSync.Portal.Sites;

namespace uSync.Portal.Deploy;

/// <summary>The site's latest finished deploy run failed. Each failed run is its own alert, resolved by a later run.</summary>
public class DeployAlertCheck(DeployProviders providers) : IAlertCheck
{
    public async Task<IEnumerable<AlertCondition>> CheckAsync(SiteConfig site, CancellationToken cancellationToken)
    {
        if (providers.For(site.Id, needsWorkflow: true) is not { } d) return [];
        var runs = await d.Provider.ListRunsAsync(d.Config, 5, cancellationToken);
        return runs.Value is { } list ? Conditions(list) : [];
    }

    public static IEnumerable<AlertCondition> Conditions(IEnumerable<DeployRun> runs)
    {
        var latest = runs.Where(r => r.Status == "completed").OrderByDescending(r => r.CreatedAt).FirstOrDefault();
        if (latest?.Conclusion is not "failure") return [];
        var who = latest.Actor is { Length: > 0 } a ? $" (started by {a})" : string.Empty;
        return [new AlertCondition($"deploy-failed:{latest.Id}", AlertSeverity.Danger,
            $"deploy failed: {latest.Title ?? latest.Id}{who}", latest.Url)];
    }
}
