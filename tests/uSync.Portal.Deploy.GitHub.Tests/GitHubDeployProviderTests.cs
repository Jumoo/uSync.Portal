using System.Net;
using System.Text;

using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.Logging.Abstractions;

using uSync.Portal.Sites;

namespace uSync.Portal.Deploy.GitHub.Tests;

/// <summary>
///  Cancelling a run, and explaining why a queued one hasn't started, against a stub GitHub.
///  The answer shapes follow the REST API docs for workflow jobs and self-hosted runners.
/// </summary>
public class GitHubDeployProviderTests
{
    private const string Api = "https://api.github.com/repos/jumoo/site";

    private static DeployConfig Site() => new()
    {
        Type = "github",
        Repo = "jumoo/site",
        Workflow = "deploy.yml",
        Ref = "release/live",
    };

    private static (GitHubDeployProvider Provider, StubHandler Stub) Create()
    {
        var stub = new StubHandler();
        var config = new ConfigurationBuilder()
            .AddInMemoryCollection(new Dictionary<string, string?> { ["Deploy:GitHub:Token"] = "pat" })
            .Build();
        return (new GitHubDeployProvider(new StubFactory(stub), config, NullLogger<GitHubDeployProvider>.Instance), stub);
    }

    private static string Jobs(string status, params string[] labels) => $$"""
        { "total_count": 1, "jobs": [ { "id": 1, "status": "{{status}}", "labels": [ {{string.Join(", ", labels.Select(l => $"\"{l}\""))}} ] } ] }
        """;

    private static string Runner(string name, string status, bool busy, params string[] labels) => $$"""
        { "id": 2, "name": "{{name}}", "status": "{{status}}", "busy": {{(busy ? "true" : "false")}},
          "labels": [ {{string.Join(", ", labels.Select(l => $"{{ \"name\": \"{l}\" }}"))}} ] }
        """;

    private static readonly string[] DeployLabels = ["self-hosted", "windows", "umbraco-deploy"];
    private static readonly string[] RunnerLabels = ["self-hosted", "Windows", "X64", "umbraco-deploy"];

    [Fact]
    public async Task Cancel_posts_to_the_run()
    {
        var (provider, stub) = Create();
        stub.On("/actions/runs/42/cancel", "{}", HttpStatusCode.Accepted);

        var result = await provider.CancelRunAsync(Site(), "42");

        Assert.True(result.IsSuccess);
        var request = stub.Requests.Single();
        Assert.Equal(("POST", $"{Api}/actions/runs/42/cancel"), (request.Method, request.Url));
        Assert.Equal("Bearer pat", request.Authorization);
    }

    [Fact]
    public async Task Cancel_of_a_finished_run_is_a_409()
    {
        var (provider, stub) = Create();
        stub.On("/actions/runs/42/cancel", """{ "message": "Cannot cancel a workflow run that is completed." }""", HttpStatusCode.Conflict);

        var result = await provider.CancelRunAsync(Site(), "42");

        Assert.Equal(409, result.StatusCode);
    }

    [Fact]
    public async Task Cancel_without_permission_says_what_the_token_needs()
    {
        var (provider, stub) = Create();
        stub.On("/actions/runs/42/cancel", """{ "message": "Resource not accessible by personal access token" }""", HttpStatusCode.Forbidden);

        var result = await provider.CancelRunAsync(Site(), "42");

        Assert.Equal(403, result.StatusCode);
        Assert.Contains("Actions read and write", result.Error);
    }

    [Fact]
    public async Task Queued_on_an_offline_runner_names_it()
    {
        var (provider, stub) = Create();
        stub.On("/actions/runs/42/jobs", Jobs("queued", DeployLabels));
        stub.On("/actions/runners", $$"""{ "total_count": 1, "runners": [ {{Runner("JUMOO-PC", "offline", false, RunnerLabels)}} ] }""");

        var why = await provider.ExplainQueuedAsync(Site(), "42");

        Assert.Equal("The runner with the labels self-hosted, windows, umbraco-deploy (JUMOO-PC) is offline. Start it to run the deploy.", why);
        Assert.Equal($"{Api}/actions/runs/42/jobs?filter=latest", stub.Requests[0].Url);
    }

    [Fact]
    public async Task Queued_with_no_matching_runner_says_so()
    {
        var (provider, stub) = Create();
        stub.On("/actions/runs/42/jobs", Jobs("queued", DeployLabels));
        stub.On("/actions/runners", $$"""{ "total_count": 1, "runners": [ {{Runner("linux-01", "online", false, "self-hosted", "Linux", "nas")}} ] }""");

        var why = await provider.ExplainQueuedAsync(Site(), "42");

        Assert.StartsWith("No runner on jumoo/site has the labels self-hosted, windows, umbraco-deploy.", why);
    }

    [Fact]
    public async Task Queued_behind_a_busy_runner_says_it_is_busy()
    {
        var (provider, stub) = Create();
        stub.On("/actions/runs/42/jobs", Jobs("queued", DeployLabels));
        stub.On("/actions/runners", $$"""{ "total_count": 1, "runners": [ {{Runner("JUMOO-PC", "online", true, RunnerLabels)}} ] }""");

        var why = await provider.ExplainQueuedAsync(Site(), "42");

        Assert.StartsWith("JUMOO-PC is busy with another job.", why);
    }

    [Fact]
    public async Task Queued_with_an_idle_runner_online_needs_no_explanation()
    {
        var (provider, stub) = Create();
        stub.On("/actions/runs/42/jobs", Jobs("queued", DeployLabels));
        stub.On("/actions/runners", $$"""{ "total_count": 1, "runners": [ {{Runner("JUMOO-PC", "online", false, RunnerLabels)}} ] }""");

        Assert.Null(await provider.ExplainQueuedAsync(Site(), "42"));
    }

    [Fact]
    public async Task Without_access_to_runners_it_names_the_labels()
    {
        var (provider, stub) = Create();
        stub.On("/actions/runs/42/jobs", Jobs("queued", DeployLabels));
        stub.On("/actions/runners", """{ "message": "Resource not accessible by personal access token" }""", HttpStatusCode.Forbidden);

        var why = await provider.ExplainQueuedAsync(Site(), "42");

        Assert.Equal("Waiting for a self-hosted runner with the labels self-hosted, windows, umbraco-deploy. Check one is online.", why);
    }

    [Fact]
    public async Task Queued_on_a_GitHub_hosted_runner_does_not_list_runners()
    {
        var (provider, stub) = Create();
        stub.On("/actions/runs/42/jobs", Jobs("queued", "ubuntu-latest"));

        var why = await provider.ExplainQueuedAsync(Site(), "42");

        Assert.StartsWith("Waiting for a GitHub-hosted runner (ubuntu-latest).", why);
        Assert.DoesNotContain(stub.Requests, r => r.Url.Contains("/actions/runners"));
    }

    [Fact]
    public async Task A_run_with_no_queued_job_needs_no_explanation()
    {
        var (provider, stub) = Create();
        stub.On("/actions/runs/42/jobs", Jobs("in_progress", DeployLabels));

        Assert.Null(await provider.ExplainQueuedAsync(Site(), "42"));
    }

    private record Sent(string Method, string Url, string? Authorization);

    private class StubHandler : HttpMessageHandler
    {
        private readonly List<(string Match, string Body, HttpStatusCode Status)> _answers = [];
        public List<Sent> Requests { get; } = [];

        public void On(string urlContains, string body, HttpStatusCode status = HttpStatusCode.OK)
            => _answers.Add((urlContains, body, status));

        protected override Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken cancellationToken)
        {
            var url = request.RequestUri!.OriginalString;
            Requests.Add(new Sent(request.Method.Method, url, request.Headers.Authorization?.ToString()));

            var answer = _answers.Where(a => url.Contains(a.Match)).OrderByDescending(a => a.Match.Length).FirstOrDefault();
            var response = answer.Match is null
                ? new HttpResponseMessage(HttpStatusCode.NotFound) { Content = new StringContent($$"""{ "message": "stub: no answer for {{url}}" }""") }
                : new HttpResponseMessage(answer.Status) { Content = new StringContent(answer.Body, Encoding.UTF8, "application/json") };
            return Task.FromResult(response);
        }
    }

    private class StubFactory(HttpMessageHandler handler) : IHttpClientFactory
    {
        public HttpClient CreateClient(string name) => new(handler, disposeHandler: false);
    }
}
