using uSync.Portal.Components;

namespace uSync.Portal.Deploy.AzureDevOps;

/// <summary>Adds Azure DevOps as a deploy provider: sites with <c>"deploy": { "type": "azure-devops" }</c>.</summary>
public class AzureDevOpsDeployComponent : IPortalComponent
{
    public void ConfigureServices(IServiceCollection services, IConfiguration configuration)
    {
        services.AddHttpClient(AzureDevOpsDeployProvider.HttpClientName, client => client.Timeout = TimeSpan.FromSeconds(20))
            // a sign-in redirect means "no or bad credentials"; don't follow it to an HTML page.
            .ConfigurePrimaryHttpMessageHandler(() => new HttpClientHandler { AllowAutoRedirect = false });
        services.AddSingleton<IDeployProvider, AzureDevOpsDeployProvider>();
    }

    // the deploy endpoints are the deploy component's; a provider adds none of its own.
    public void MapEndpoints(PortalEndpoints endpoints) { }
}
