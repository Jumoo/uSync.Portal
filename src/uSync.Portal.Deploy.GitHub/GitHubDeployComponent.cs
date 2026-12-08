using uSync.Portal.Components;

namespace uSync.Portal.Deploy.GitHub;

/// <summary>Adds GitHub as a deploy provider: sites with <c>"deploy": { "type": "github" }</c>.</summary>
public class GitHubDeployComponent : IPortalComponent
{
    public void ConfigureServices(IServiceCollection services, IConfiguration configuration)
    {
        services.AddHttpClient(GitHubDeployProvider.HttpClientName, client => client.Timeout = TimeSpan.FromSeconds(20));
        services.AddSingleton<IDeployProvider, GitHubDeployProvider>();
    }

    // the deploy endpoints are the deploy component's; a provider adds none of its own.
    public void MapEndpoints(PortalEndpoints endpoints) { }
}
