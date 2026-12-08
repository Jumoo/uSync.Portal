using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.Logging.Abstractions;

using uSync.Portal.Sites;

namespace uSync.Portal.Deploy.AzureDevOps.Tests;

/// <summary>
///  Against real Azure DevOps. Off unless AZDO_LIVE=1, so the normal run needs no network.
///  dnceng-public's builds are public, so listing runs works with no token.
/// </summary>
public class LiveTests
{
    private static bool Live => Environment.GetEnvironmentVariable("AZDO_LIVE") == "1";

    private class Factory : IHttpClientFactory
    {
        public HttpClient CreateClient(string name) => new(new HttpClientHandler { AllowAutoRedirect = false });
    }

    [Fact]
    public async Task Lists_runs_of_a_public_pipeline_without_a_token()
    {
        if (!Live) return;

        var provider = new AzureDevOpsDeployProvider(new Factory(), new ConfigurationBuilder().Build(), NullLogger<AzureDevOpsDeployProvider>.Instance);
        var site = new DeployConfig
        {
            Type = "azure-devops",
            Repo = "public/unused",          // runs only need the project
            Workflow = "75",                 // msbuild-pr
            Ref = "main",
            Options = new() { ["organization"] = "dnceng-public" },
        };

        var runs = await provider.ListRunsAsync(site, 3);

        Assert.True(runs.IsSuccess, runs.Error);
        Assert.NotEmpty(runs.Value!);
        foreach (var run in runs.Value!)
        {
            Assert.Contains(run.Status, new[] { "queued", "in_progress", "completed" });
            Assert.Matches("^[0-9a-f]{7}$", run.Sha!);
            Assert.StartsWith("https://dev.azure.com/dnceng-public/", run.Url);
            Console.WriteLine($"{run.Id} {run.Title} {run.Status} {run.Conclusion} {run.Sha} {run.Actor} {run.CreatedAt:u}");
        }
    }
}
