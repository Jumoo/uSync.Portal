using uSync.Portal.Sites;

namespace uSync.Portal.Alerts;

public static class AlertSeverity
{
    public const string Warning = "warning";
    public const string Danger = "danger";
}

/// <summary>
///  Something wrong with a site right now. The key names it, so the same problem seen on the next
///  check is the same alert: "down", "certificate", "deploy-failed:1234".
/// </summary>
public record AlertCondition(string Key, string Severity, string Title, string? Detail = null);

/// <summary>
///  Looks at a site and says what's wrong with it now. The portal runs every check on every site
///  in the background (Alerts:Interval) and raises an alert when a condition shows up on two
///  checks in a row, and a resolved one when it goes. Register one with
///  <c>services.AddSingleton&lt;IAlertCheck, MyCheck&gt;()</c>; return nothing for a site it
///  isn't about.
/// </summary>
public interface IAlertCheck
{
    Task<IEnumerable<AlertCondition>> CheckAsync(SiteConfig site, CancellationToken cancellationToken);
}

public static class AlertEvent
{
    public const string Raised = "raised";
    public const string Resolved = "resolved";
}

/// <summary>An alert raised or resolved, as the channels send it.</summary>
public record Alert(string Event, AlertSite Site, AlertCondition Condition, DateTimeOffset At)
{
    public string Summary => Event == AlertEvent.Resolved
        ? $"Resolved on {Site.Name}: {Condition.Title}"
        : $"{Site.Name}: {Condition.Title}";
}

public record AlertSite(string Id, string Name, string Url);

/// <summary>Somewhere alerts go: a webhook, an email. Register with <c>services.AddSingleton&lt;IAlertChannel, MyChannel&gt;()</c>.</summary>
public interface IAlertChannel
{
    string Name { get; }

    /// <summary>Set up in config: a channel that isn't is skipped, and with none the checks don't run.</summary>
    bool Enabled { get; }

    Task SendAsync(Alert alert, CancellationToken cancellationToken);
}

/// <summary>The <c>Alerts</c> section.</summary>
public class AlertOptions
{
    public const string Section = "Alerts";

    /// <summary>How often every site is checked.</summary>
    public TimeSpan Interval { get; set; } = TimeSpan.FromMinutes(2);

    /// <summary>Errors (and fatals) in an Umbraco site's log in the last hour that count as a spike.</summary>
    public int ErrorsPerHour { get; set; } = 10;

    /// <summary>The portal's own address, for links in alerts to the site's page.</summary>
    public string? PortalUrl { get; set; }

    public WebhookOptions Webhook { get; set; } = new();
    public EmailOptions Email { get; set; } = new();
}

public class WebhookOptions
{
    /// <summary>Where to POST each alert as JSON. Unset, no webhook.</summary>
    public string? Url { get; set; }

    /// <summary>Signs each body: an <c>X-Portal-Signature: sha256=&lt;hex HMAC&gt;</c> header.</summary>
    public string? Secret { get; set; }
}

public class EmailOptions
{
    /// <summary>The SMTP server. Unset, no email.</summary>
    public string? Host { get; set; }
    public int Port { get; set; } = 587;
    /// <summary>STARTTLS. The server must offer it; implicit TLS (port 465) isn't supported.</summary>
    public bool EnableSsl { get; set; } = true;
    public string? Username { get; set; }
    public string? Password { get; set; }
    public string? From { get; set; }
    public List<string> To { get; set; } = [];
}
