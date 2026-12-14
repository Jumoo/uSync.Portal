using uSync.Portal.Sites;
using uSync.Portal.Sites.Status;

namespace uSync.Portal.Alerts;

/// <summary>
///  Down and degraded, from the same status the portal shows, and any status fact the portal
///  marks red (such as a certificate about to expire, or uSync's startup import failing).
/// </summary>
public class StatusAlertCheck(SiteStatusService status) : IAlertCheck
{
    public async Task<IEnumerable<AlertCondition>> CheckAsync(SiteConfig site, CancellationToken cancellationToken)
        => Conditions(await status.GetStatusAsync(site, cancellationToken));

    public static IEnumerable<AlertCondition> Conditions(SiteStatus s)
    {
        // the label already reads "down (503)"; one for a down site is enough, its facts all fail with it.
        if (s.State == SiteState.Down)
        {
            yield return new AlertCondition("down", AlertSeverity.Danger, Title(s.Label, "down"), s.Error);
            yield break;
        }
        if (s.State == SiteState.Degraded)
            yield return new AlertCondition("degraded", AlertSeverity.Warning, Title(s.Label, "degraded"), s.Error);

        foreach (var fact in s.Facts)
        {
            if (fact.Color is not (AlertSeverity.Danger or AlertSeverity.Warning)) continue;
            // the certificate warns a month ahead: worth an alert. Other facts only when red.
            var certificate = fact.Label == "Certificate";
            if (!certificate && fact.Color != AlertSeverity.Danger) continue;
            yield return new AlertCondition($"fact:{fact.Label.ToLowerInvariant()}", fact.Color, $"{fact.Label}: {fact.Value}");
        }
    }

    private static string Title(string? label, string state)
        => label is { Length: > 0 } l ? l.StartsWith(state, StringComparison.OrdinalIgnoreCase) ? l : $"{state} ({l})" : state;
}
