using System.Net;
using System.Text;
using System.Text.Json.Nodes;

using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.Logging.Abstractions;

using uSync.Portal.Sites;

namespace uSync.Portal.Deploy.AzureDevOps.Tests;

/// <summary>
///  The provider against a stub Azure DevOps: checks the requests it sends and how it reads
///  the answers. The answer shapes come from the REST API 7.1 docs and a public project's
///  Build API; the ahead/behind direction of Diffs - Get is the docs' sample, not stated.
/// </summary>
public class AzureDevOpsDeployProviderTests
{
    private const string Base = "https://dev.azure.com/jumoo/Sites";
    private const string Repo = Base + "/_apis/git/repositories/my-site";
    private const string Old = "1111111111111111111111111111111111111111";
    private const string New = "2222222222222222222222222222222222222222";

    private static DeployConfig Site(string workflow = "deploy-live", string branch = "release/live") => new()
    {
        Type = "azure-devops",
        Repo = "Sites/my-site",
        Workflow = workflow,
        Ref = branch,
        Inputs = new() { ["target"] = "live" },
        Options = new() { ["organization"] = "jumoo" },
    };

    private static (AzureDevOpsDeployProvider Provider, StubHandler Stub) Create(string? token = "pat", string? allowedHost = null)
    {
        var stub = new StubHandler();
        var config = new ConfigurationBuilder()
            .AddInMemoryCollection(new Dictionary<string, string?>
            {
                ["Deploy:AzureDevOps:Token"] = token,
                ["Deploy:AzureDevOps:AllowedHosts:0"] = allowedHost,
            })
            .Build();
        return (new AzureDevOpsDeployProvider(new StubFactory(stub), config, NullLogger<AzureDevOpsDeployProvider>.Instance), stub);
    }

    private static string Commit(string sha, string message = "Article: describe the title\n\nmore detail") => $$"""
        { "commitId": "{{sha}}", "comment": {{System.Text.Json.JsonSerializer.Serialize(message)}},
          "author": { "name": "Sam Example", "date": "2026-12-08T14:17:34Z" },
          "remoteUrl": "https://dev.azure.com/jumoo/Sites/_git/my-site/commit/{{sha}}" }
        """;

    [Fact]
    public async Task Head_reads_the_newest_commit_on_the_branch()
    {
        var (provider, stub) = Create();
        stub.On("/commits?", $$"""{ "count": 1, "value": [ {{Commit(New)}} ] }""");

        var head = await provider.GetHeadAsync(Site());

        Assert.True(head.IsSuccess);
        Assert.Equal(New, head.Value!.Sha);
        Assert.Equal("Article: describe the title", head.Value.Message);
        Assert.Equal("Sam Example", head.Value.Author);
        Assert.Equal($"https://dev.azure.com/jumoo/Sites/_git/my-site/commit/{New}", head.Value.Url);

        var request = stub.Requests.Single();
        Assert.StartsWith($"{Repo}/commits?searchCriteria.itemVersion.version=release%2Flive&searchCriteria.itemVersion.versionType=branch", request.Url);
        Assert.Equal($"Basic {Convert.ToBase64String(Encoding.ASCII.GetBytes(":pat"))}", request.Authorization);
    }

    [Fact]
    public async Task Commit_urls_escape_spaces_in_project_and_repo_names()
    {
        var (provider, stub) = Create();
        stub.On("/commits?", $$"""{ "count": 1, "value": [ {{Commit(New)}} ] }""");
        var site = Site();
        site.Repo = "portal test site/portal test site";

        var head = await provider.GetHeadAsync(site);

        Assert.Equal($"https://dev.azure.com/jumoo/portal%20test%20site/_git/portal%20test%20site/commit/{New}", head.Value!.Url);
        Assert.StartsWith("https://dev.azure.com/jumoo/portal%20test%20site/_apis/git/repositories/portal%20test%20site/commits?", stub.Requests.Single().Url);
    }

    [Fact]
    public async Task Compare_counts_and_lists_what_the_site_is_missing()
    {
        var (provider, stub) = Create();
        stub.On("/diffs/commits?", """{ "aheadCount": 2, "behindCount": 0 }""");
        stub.On("/commitsbatch?", $$"""{ "count": 2, "value": [ {{Commit(New, "second")}}, {{Commit(Old, "first")}} ] }""");

        var compare = await provider.CompareAsync(Site(), Old, New);

        Assert.True(compare.IsSuccess);
        Assert.Equal(2, compare.Value!.BehindBy);
        Assert.Equal(0, compare.Value.AheadBy);
        Assert.Equal("ahead", compare.Value.Status);
        Assert.Equal(["second", "first"], compare.Value.Commits.Select(c => c.Message));
        Assert.Equal($"{Base}/_git/my-site/branchCompare?baseVersion=GC{Old}&targetVersion=GC{New}", compare.Value.Url);

        Assert.Contains($"baseVersion={Old}&baseVersionType=commit&targetVersion={New}&targetVersionType=commit", stub.Requests[0].Url);
        var batch = JsonNode.Parse(stub.Requests[1].Body!)!;
        Assert.Equal(Old, batch["itemVersion"]!["version"]!.GetValue<string>());
        Assert.Equal(New, batch["compareVersion"]!["version"]!.GetValue<string>());
    }

    [Fact]
    public async Task Compare_of_identical_commits_lists_nothing()
    {
        var (provider, stub) = Create();
        stub.On("/diffs/commits?", """{ "aheadCount": 0, "behindCount": 0 }""");

        var compare = await provider.CompareAsync(Site(), New, New);

        Assert.Equal("identical", compare.Value!.Status);
        Assert.Empty(compare.Value.Commits);
        Assert.Single(stub.Requests);
    }

    [Fact]
    public async Task Compare_with_a_commit_Azure_DevOps_never_saw_is_a_404()
    {
        var (provider, stub) = Create();
        stub.On("/diffs/commits?", """{ "message": "TF401175: The version descriptor <Commit: 1111> could not be resolved." }""", HttpStatusCode.BadRequest);

        var compare = await provider.CompareAsync(Site(), Old, New);

        Assert.Equal(404, compare.StatusCode);
        Assert.Contains("TF401175", compare.Error);
    }

    [Fact]
    public async Task Runs_come_from_the_Build_API_for_the_named_pipeline_and_branch()
    {
        var (provider, stub) = Create();
        stub.On("/_apis/pipelines?", """{ "value": [ { "id": 7, "name": "build" }, { "id": 12, "name": "Deploy-Live" } ] }""");
        stub.On("/_apis/build/builds?", """
            { "value": [
              { "id": 501, "buildNumber": "20261208.3", "status": "completed", "result": "succeeded", "sourceVersion": "2222222abc",
                "queueTime": "2026-12-08T15:00:00Z", "requestedFor": { "displayName": "Sam Example" },
                "_links": { "web": { "href": "https://dev.azure.com/jumoo/Sites/_build/results?buildId=501" } } },
              { "id": 500, "buildNumber": "20261208.2", "status": "inProgress", "result": null, "sourceVersion": "1111111abc",
                "queueTime": "2026-12-08T14:00:00Z", "requestedFor": { "displayName": "Sam Example" }, "_links": {} }
            ] }
            """);

        var runs = await provider.ListRunsAsync(Site(), 5);

        Assert.True(runs.IsSuccess);
        var first = runs.Value![0];
        Assert.Equal(("501", "completed", "success", "2222222", "20261208.3"), (first.Id, first.Status, first.Conclusion, first.Sha, first.Title));
        Assert.Equal("https://dev.azure.com/jumoo/Sites/_build/results?buildId=501", first.Url);
        Assert.Equal(("in_progress", (string?)null), (runs.Value[1].Status, runs.Value[1].Conclusion));

        Assert.Contains("definitions=12&branchName=refs%2Fheads%2Frelease%2Flive&$top=5&queryOrder=queueTimeDescending", stub.Requests[1].Url);

        // the pipeline id is remembered.
        await provider.ListRunsAsync(Site(), 5);
        Assert.Equal(1, stub.Requests.Count(r => r.Url.Contains("/_apis/pipelines?")));
    }

    [Fact]
    public async Task Deploy_runs_the_pipeline_on_the_branch_with_the_inputs_as_parameters()
    {
        var (provider, stub) = Create();
        stub.On("/_apis/pipelines/12/runs?", """{ "id": 99, "state": "inProgress" }""");

        var result = await provider.StartDeployAsync(Site(workflow: "12"));

        Assert.True(result.IsSuccess);
        var request = stub.Requests.Single();
        Assert.Equal("POST", request.Method);
        var body = JsonNode.Parse(request.Body!)!;
        Assert.Equal("refs/heads/release/live", body["resources"]!["repositories"]!["self"]!["refName"]!.GetValue<string>());
        Assert.Equal("live", body["templateParameters"]!["target"]!.GetValue<string>());
    }

    [Fact]
    public async Task Cancel_patches_the_build_to_cancelling()
    {
        var (provider, stub) = Create();
        stub.On("/_apis/build/builds/501?", """{ "id": 501, "status": "cancelling" }""");

        var result = await provider.CancelRunAsync(Site(), "501");

        Assert.True(result.IsSuccess);
        var request = stub.Requests.Single();
        Assert.Equal(("PATCH", $"{Base}/_apis/build/builds/501?api-version=7.1"), (request.Method, request.Url));
        Assert.Equal("cancelling", JsonNode.Parse(request.Body!)!["status"]!.GetValue<string>());
    }

    [Fact]
    public async Task Cancel_needs_a_numeric_build_id()
    {
        var (provider, stub) = Create();

        var result = await provider.CancelRunAsync(Site(), "../501");

        Assert.Equal(400, result.StatusCode);
        Assert.Empty(stub.Requests);
    }

    [Fact]
    public async Task Unknown_pipeline_name_says_so()
    {
        var (provider, stub) = Create();
        stub.On("/_apis/pipelines?", """{ "value": [ { "id": 7, "name": "build" } ] }""");

        var result = await provider.StartDeployAsync(Site());

        Assert.Equal(404, result.StatusCode);
        Assert.Equal("No pipeline called 'deploy-live' in Sites", result.Error);
    }

    [Fact]
    public async Task Fast_forward_moves_the_branch_with_the_head_it_checked()
    {
        var (provider, stub) = Create();
        stub.On("/commits?", $$"""{ "value": [ {{Commit(Old)}} ] }""");
        stub.On("/diffs/commits?", """{ "aheadCount": 3, "behindCount": 0 }""");
        stub.On("/refs?", $$"""{ "count": 1, "value": [ { "name": "refs/heads/release/live", "newObjectId": "{{New}}", "success": true, "updateStatus": "succeeded" } ] }""");

        var result = await provider.FastForwardAsync(Site(), New);

        Assert.True(result.IsSuccess, result.Error);
        var update = JsonNode.Parse(stub.Requests.Last().Body!)!.AsArray().Single()!;
        Assert.Equal("refs/heads/release/live", update["name"]!.GetValue<string>());
        Assert.Equal(Old, update["oldObjectId"]!.GetValue<string>());
        Assert.Equal(New, update["newObjectId"]!.GetValue<string>());
    }

    [Fact]
    public async Task Fast_forward_refuses_when_the_branch_has_its_own_commits()
    {
        var (provider, stub) = Create();
        stub.On("/commits?", $$"""{ "value": [ {{Commit(Old)}} ] }""");
        stub.On("/diffs/commits?", """{ "aheadCount": 3, "behindCount": 1 }""");

        var result = await provider.FastForwardAsync(Site(), New);

        Assert.Equal(409, result.StatusCode);
        Assert.DoesNotContain(stub.Requests, r => r.Url.Contains("/refs?"));
    }

    [Theory]
    [InlineData("staleOldObjectId", 409)]
    [InlineData("rejectedByPolicy", 403)]
    [InlineData("writePermissionRequired", 403)]
    public async Task Fast_forward_explains_a_refused_update(string status, int expected)
    {
        var (provider, stub) = Create();
        stub.On("/commits?", $$"""{ "value": [ {{Commit(Old)}} ] }""");
        stub.On("/diffs/commits?", """{ "aheadCount": 1, "behindCount": 0 }""");
        stub.On("/refs?", $$"""{ "value": [ { "success": false, "updateStatus": "{{status}}" } ] }""");

        var result = await provider.FastForwardAsync(Site(), New);

        Assert.Equal(expected, result.StatusCode);
    }

    [Theory]
    [InlineData(HttpStatusCode.Redirect)]
    [InlineData(HttpStatusCode.NonAuthoritativeInformation)]
    [InlineData(HttpStatusCode.Unauthorized)]
    public async Task A_sign_in_page_is_a_401(HttpStatusCode status)
    {
        var (provider, stub) = Create(token: null);
        stub.On("/commits?", "<html>sign in</html>", status);

        var head = await provider.GetHeadAsync(Site());

        Assert.Equal(401, head.StatusCode);
        Assert.Contains("Deploy:AzureDevOps:Token", head.Error);
        Assert.Null(stub.Requests.Single().Authorization);
    }

    [Fact]
    public async Task Repo_must_be_project_and_repository()
    {
        var (provider, _) = Create();
        var site = Site();
        site.Repo = "my-site";

        var head = await provider.GetHeadAsync(site);

        Assert.Equal(400, head.StatusCode);
        Assert.Contains("project/repository", head.Error);
    }

    [Fact]
    public async Task Base_url_points_at_Azure_DevOps_Server()
    {
        var (provider, stub) = Create(allowedHost: "tfs.example.com");
        stub.On("/commits?", $$"""{ "value": [ {{Commit(New)}} ] }""");
        var site = Site();
        site.Options = new() { ["baseUrl"] = "https://tfs.example.com/tfs/Default/" };

        await provider.GetHeadAsync(site);

        Assert.StartsWith("https://tfs.example.com/tfs/Default/Sites/_apis/git/repositories/my-site/commits?", stub.Requests.Single().Url);
    }

    [Theory]
    [InlineData("https://evil.example/tfs")]
    [InlineData("http://tfs.example.com/tfs")]
    [InlineData("https://dev.azure.com.evil.example/x")]
    public async Task The_token_only_goes_to_Azure_DevOps_hosts(string baseUrl)
    {
        var (provider, stub) = Create(allowedHost: "tfs.example.com");
        var site = Site();
        site.Options = new() { ["baseUrl"] = baseUrl };

        var head = await provider.GetHeadAsync(site);

        Assert.Equal(400, head.StatusCode);
        Assert.Empty(stub.Requests);
    }

    // --- the stub --------------------------------------------------------------------------

    private record Sent(string Method, string Url, string? Body, string? Authorization);

    private class StubHandler : HttpMessageHandler
    {
        private readonly List<(string Match, string Body, HttpStatusCode Status)> _answers = [];
        public List<Sent> Requests { get; } = [];

        public void On(string urlContains, string body, HttpStatusCode status = HttpStatusCode.OK)
            => _answers.Add((urlContains, body, status));

        protected override async Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken cancellationToken)
        {
            var url = request.RequestUri!.OriginalString;
            Requests.Add(new Sent(request.Method.Method, url,
                request.Content is null ? null : await request.Content.ReadAsStringAsync(cancellationToken),
                request.Headers.Authorization?.ToString()));

            // the longest match wins, so "/diffs/commits?" beats "/commits?".
            var answer = _answers.Where(a => url.Contains(a.Match)).OrderByDescending(a => a.Match.Length).FirstOrDefault();
            if (answer.Match is null) return new HttpResponseMessage(HttpStatusCode.NotFound) { Content = new StringContent($$"""{ "message": "stub: no answer for {{url}}" }""") };
            return new HttpResponseMessage(answer.Status) { Content = new StringContent(answer.Body, Encoding.UTF8, "application/json") };
        }
    }

    private class StubFactory(HttpMessageHandler handler) : IHttpClientFactory
    {
        public HttpClient CreateClient(string name) => new(handler, disposeHandler: false);
    }
}
