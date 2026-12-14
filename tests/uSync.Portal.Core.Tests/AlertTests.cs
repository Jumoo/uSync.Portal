using System.Text.Json;

using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging;

using uSync.Portal.Alerts;
using uSync.Portal.Deploy;
using uSync.Portal.Sites.Status;
using uSync.Portal.Umbraco;

namespace uSync.Portal.Core.Tests;

public class AlertTests
{
    private static readonly AlertCondition Down = new("down", AlertSeverity.Danger, "down (503)");

    private static Dictionary<string, IReadOnlyList<AlertCondition>> Seen(params (string site, AlertCondition[] conditions)[] s)
        => s.ToDictionary(x => x.site, x => (IReadOnlyList<AlertCondition>)x.conditions);

    [Fact]
    public void Raised_on_the_second_sighting_and_resolved_when_gone()
    {
        var t = new AlertTracker();
        string[] sites = ["a", "b"];

        Assert.Empty(t.Update(Seen(("a", [Down]), ("b", [])), sites));

        var raised = Assert.Single(t.Update(Seen(("a", [Down]), ("b", [])), sites));
        Assert.Equal((AlertEvent.Raised, "a"), (raised.Event, raised.SiteId));

        // still down: nothing new.
        Assert.Empty(t.Update(Seen(("a", [Down]), ("b", [])), sites));

        var resolved = Assert.Single(t.Update(Seen(("a", []), ("b", [])), sites));
        Assert.Equal((AlertEvent.Resolved, "a"), (resolved.Event, resolved.SiteId));
        Assert.Empty(t.Raised);
    }

    [Fact]
    public void A_single_blip_is_not_an_alert()
    {
        var t = new AlertTracker();
        Assert.Empty(t.Update(Seen(("a", [Down])), ["a"]));
        Assert.Empty(t.Update(Seen(("a", [])), ["a"]));
        Assert.Empty(t.Update(Seen(("a", [Down])), ["a"]));
    }

    [Fact]
    public void A_site_taken_out_drops_its_alerts_quietly()
    {
        var t = new AlertTracker();
        t.Update(Seen(("a", [Down])), ["a"]);
        t.Update(Seen(("a", [Down])), ["a"]);
        Assert.Empty(t.Update(Seen(), []));
        Assert.Empty(t.Raised);
    }

    [Fact]
    public void Status_conditions()
    {
        var down = StatusAlertCheck.Conditions(SiteStatus.Down("down (503)", "Service Unavailable")).Single();
        Assert.Equal(("down", AlertSeverity.Danger), (down.Key, down.Severity));
        Assert.Equal("down (503)", down.Title);

        // a down site's red facts fail with it: only the one alert.
        Assert.Single(StatusAlertCheck.Conditions(SiteStatus.Down("down (502)") with { Facts = [new StatusFact("uSync startup", "error 502", "danger")] }));
        Assert.Equal("degraded (Unhealthy check)", StatusAlertCheck.Conditions(new SiteStatus { State = SiteState.Degraded, Label = "Unhealthy check" }).Single().Title);

        var facts = StatusAlertCheck.Conditions(new SiteStatus
        {
            State = SiteState.Up,
            Facts =
            [
                new StatusFact("Certificate", "expires 2027-01-01 (in 18 days)", "warning"),
                new StatusFact("uSync startup", "Failed: 3 errors", "danger"),
                new StatusFact("Something", "amber", "warning"),
                new StatusFact("Fine", "ok", "positive"),
            ],
        }).Select(c => c.Key).ToList();
        Assert.Equal(["fact:certificate", "fact:usync startup"], facts);
    }

    [Theory]
    [InlineData("""{"information":5,"debug":0,"warning":2,"error":7,"fatal":1}""", 8)]
    [InlineData("""{"Error":3,"Fatal":0}""", 3)]
    [InlineData("not json", null)]
    public void Umbraco_error_counts(string body, int? errors) => Assert.Equal(errors, UmbracoErrorAlertCheck.Errors(body));

    [Fact]
    public void Deploy_alerts_on_the_latest_finished_run_failing()
    {
        var at = DateTimeOffset.UtcNow;
        DeployRun Run(string id, string status, string? conclusion, int minutes)
            => new(id, $"Deploy {id}", status, conclusion, "kevin", null, at.AddMinutes(minutes), $"https://x/{id}");

        var failed = DeployAlertCheck.Conditions([Run("2", "completed", "failure", -1), Run("1", "completed", "success", -5)]).Single();
        Assert.Equal("deploy-failed:2", failed.Key);
        Assert.Contains("started by kevin", failed.Title);

        // a later success clears it; a run still going doesn't count yet.
        Assert.Empty(DeployAlertCheck.Conditions([Run("3", "completed", "success", 0), Run("2", "completed", "failure", -1)]));
        Assert.Single(DeployAlertCheck.Conditions([Run("3", "in_progress", null, 0), Run("2", "completed", "failure", -1)]));
    }

    private static readonly Alert Sample = new(AlertEvent.Raised, new AlertSite("live", "Live site", "https://example.com"), Down, new DateTimeOffset(2026, 12, 14, 9, 30, 0, TimeSpan.Zero));

    [Fact]
    public void Webhook_body_and_signature()
    {
        var body = WebhookAlertChannel.Body(Sample, "https://portal.example.com/");
        using var json = JsonDocument.Parse(body);
        var root = json.RootElement;
        Assert.Equal("raised", root.GetProperty("event").GetString());
        Assert.Equal("🔴 Live site: down (503)", root.GetProperty("text").GetString());
        Assert.Equal("live", root.GetProperty("site").GetProperty("id").GetString());
        Assert.Equal("https://portal.example.com/#/site/live", root.GetProperty("link").GetString());

        // the same HMAC a receiver works out: sha256 of the body with the secret.
        Assert.Equal("sha256=" + Convert.ToHexStringLower(System.Security.Cryptography.HMACSHA256.HashData("s3cret"u8.ToArray(), System.Text.Encoding.UTF8.GetBytes(body))),
            WebhookAlertChannel.Sign(body, "s3cret"));
    }

    [Fact]
    public void Email_message()
    {
        using var m = EmailAlertChannel.Message(Sample with { Event = AlertEvent.Resolved },
            new EmailOptions { From = "portal@example.com", To = ["ops@example.com", "kev@example.com"] }, null);
        Assert.Equal("[uSync.Portal] Resolved on Live site: down (503)", m.Subject);
        Assert.Equal(2, m.To.Count);
        Assert.Contains("Site: Live site (https://example.com)", m.Body);
        Assert.Contains("2026-12-14 09:30 UTC", m.Body);
    }

    [Fact]
    public async Task The_webhook_url_is_never_logged()
    {
        // a Slack or Teams webhook url is the secret.
        const string url = "https://hooks.example.com/services/T000/B000/s3cretpart";
        var logged = new LogCapture();
        var services = new Microsoft.Extensions.DependencyInjection.ServiceCollection();
        services.AddLogging(l => l.SetMinimumLevel(LogLevel.Trace).AddProvider(logged));
        WebhookAlertChannel.AddClient(services).ConfigurePrimaryHttpMessageHandler(() => new Answer(System.Net.HttpStatusCode.OK));
        services.Configure<AlertOptions>(o => o.Webhook.Url = url);
        services.AddSingleton<WebhookAlertChannel>();

        using var provider = services.BuildServiceProvider();
        await provider.GetRequiredService<WebhookAlertChannel>().SendAsync(Sample, CancellationToken.None);

        Assert.DoesNotContain(logged.Lines, l => l.Contains("s3cretpart"));
    }

    private sealed class Answer(System.Net.HttpStatusCode status) : HttpMessageHandler
    {
        protected override Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken cancellationToken)
            => Task.FromResult(new HttpResponseMessage(status));
    }

    private sealed class LogCapture : ILoggerProvider
    {
        public System.Collections.Concurrent.ConcurrentQueue<string> Lines { get; } = new();
        public ILogger CreateLogger(string categoryName) => new Logger(this, categoryName);
        public void Dispose() { }

        private sealed class Logger(LogCapture owner, string category) : ILogger
        {
            public IDisposable? BeginScope<TState>(TState state) where TState : notnull => null;
            public bool IsEnabled(LogLevel logLevel) => true;
            public void Log<TState>(LogLevel logLevel, EventId eventId, TState state, Exception? exception, Func<TState, Exception?, string> formatter)
                => owner.Lines.Enqueue($"{category}: {formatter(state, exception)}");
        }
    }
}
