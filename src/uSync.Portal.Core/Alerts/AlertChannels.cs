using System.Net;
using System.Net.Mail;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json;

using Microsoft.Extensions.Options;

namespace uSync.Portal.Alerts;

/// <summary>POSTs each alert as JSON to Alerts:Webhook:Url, signed when there's a secret.</summary>
public class WebhookAlertChannel(IHttpClientFactory http, IOptionsMonitor<AlertOptions> options) : IAlertChannel
{
    public const string HttpClientName = "alerts";
    public const string SignatureHeader = "X-Portal-Signature";

    public string Name => "webhook";

    /// <summary>
    ///  The client the webhook is sent with. A Slack or Teams webhook url is itself the secret,
    ///  so the client writes no log lines (they carry the url), and it follows no redirect, so the
    ///  alert and its signature only go where Alerts:Webhook:Url says.
    /// </summary>
    public static IHttpClientBuilder AddClient(IServiceCollection services)
        => services.AddHttpClient(HttpClientName, client => client.Timeout = TimeSpan.FromSeconds(15))
            .RemoveAllLoggers()
            .ConfigurePrimaryHttpMessageHandler(() => new HttpClientHandler { AllowAutoRedirect = false });

    public bool Enabled => Uri.TryCreate(options.CurrentValue.Webhook.Url, UriKind.Absolute, out var uri)
        && (uri.Scheme == Uri.UriSchemeHttps || uri.Scheme == Uri.UriSchemeHttp);

    public async Task SendAsync(Alert alert, CancellationToken cancellationToken)
    {
        var o = options.CurrentValue;
        var body = Body(alert, o.PortalUrl);

        using var request = new HttpRequestMessage(HttpMethod.Post, o.Webhook.Url)
        {
            Content = new StringContent(body, Encoding.UTF8, "application/json"),
        };
        if (!string.IsNullOrEmpty(o.Webhook.Secret)) request.Headers.Add(SignatureHeader, Sign(body, o.Webhook.Secret));

        using var response = await http.CreateClient(HttpClientName).SendAsync(request, cancellationToken);
        response.EnsureSuccessStatusCode();
    }

    private static readonly JsonSerializerOptions Json = new(JsonSerializerDefaults.Web);

    /// <summary>
    ///  The JSON sent: the event, the site, the condition, and a plain <c>text</c> line, which is
    ///  what Slack and Teams incoming webhooks show.
    /// </summary>
    public static string Body(Alert alert, string? portalUrl) => JsonSerializer.Serialize(new
    {
        @event = alert.Event,
        text = $"{(alert.Event == AlertEvent.Resolved ? "✅" : alert.Condition.Severity == AlertSeverity.Danger ? "🔴" : "🟠")} {alert.Summary}",
        at = alert.At,
        site = alert.Site,
        key = alert.Condition.Key,
        severity = alert.Condition.Severity,
        title = alert.Condition.Title,
        detail = alert.Condition.Detail,
        link = SiteLink(alert, portalUrl),
    }, Json);

    public static string Sign(string body, string secret)
        => "sha256=" + Convert.ToHexStringLower(HMACSHA256.HashData(Encoding.UTF8.GetBytes(secret), Encoding.UTF8.GetBytes(body)));

    public static string? SiteLink(Alert alert, string? portalUrl)
        => string.IsNullOrWhiteSpace(portalUrl) ? null : $"{portalUrl.TrimEnd('/')}/#/site/{Uri.EscapeDataString(alert.Site.Id)}";
}

/// <summary>Emails each alert over SMTP (Alerts:Email), one message to everyone in To.</summary>
public class EmailAlertChannel(IOptionsMonitor<AlertOptions> options) : IAlertChannel
{
    public string Name => "email";

    public bool Enabled => options.CurrentValue.Email is { Host.Length: > 0, From.Length: > 0, To.Count: > 0 };

    public async Task SendAsync(Alert alert, CancellationToken cancellationToken)
    {
        var o = options.CurrentValue;
        var e = o.Email;

        using var message = Message(alert, e, o.PortalUrl);
        using var smtp = new SmtpClient(e.Host, e.Port) { EnableSsl = e.EnableSsl };
        if (!string.IsNullOrEmpty(e.Username)) smtp.Credentials = new NetworkCredential(e.Username, e.Password);
        await smtp.SendMailAsync(message, cancellationToken);
    }

    public static MailMessage Message(Alert alert, EmailOptions e, string? portalUrl)
    {
        var message = new MailMessage { From = new MailAddress(e.From!), Subject = $"[uSync.Portal] {alert.Summary}" };
        foreach (var to in e.To) message.To.Add(to);

        var body = new StringBuilder()
            .AppendLine(alert.Event == AlertEvent.Resolved ? $"Resolved: {alert.Condition.Title}" : alert.Condition.Title)
            .AppendLine()
            .AppendLine($"Site: {alert.Site.Name} ({alert.Site.Url})")
            .AppendLine($"When: {alert.At:yyyy-MM-dd HH:mm} UTC");
        if (!string.IsNullOrWhiteSpace(alert.Condition.Detail)) body.AppendLine().AppendLine(alert.Condition.Detail);
        if (WebhookAlertChannel.SiteLink(alert, portalUrl) is { } link) body.AppendLine().AppendLine(link);
        message.Body = body.ToString();
        return message;
    }
}
