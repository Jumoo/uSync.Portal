using System.Text.Json.Nodes;

using Asp.Versioning;

using Microsoft.AspNetCore.Mvc;

using Umbraco.Cms.Api.Management.Controllers;
using Umbraco.Cms.Api.Management.Routing;

using uSync.Portal.Agent;

namespace uSync.Portal.Umbraco.Agent;

/// <summary>
///  <c>GET /umbraco/management/api/v1/deployment/info</c>: the commit this site runs, so the portal
///  can say whether it is in step with its branch. Backoffice auth (the portal's API user).
///  Set <c>uSyncPortal:Agent:DeploymentInfo</c> to false to turn it off.
/// </summary>
[ApiVersion("1.0")]
[VersionedApiBackOfficeRoute("deployment")]
[ApiExplorerSettings(GroupName = "Deployment")]
public class DeploymentInfoController(IHostEnvironment environment, IConfiguration configuration) : ManagementApiControllerBase
{
    public const string EnabledKey = "uSyncPortal:Agent:DeploymentInfo";

    [HttpGet("info")]
    [ProducesResponseType(typeof(JsonObject), StatusCodes.Status200OK)]
    [ProducesResponseType(StatusCodes.Status404NotFound)]
    public IActionResult Info()
    {
        if (!configuration.GetValue(EnabledKey, true)) return NotFound();

        return Ok(DeploymentInfo.Read(
            environment.ContentRootPath,
            DeploymentInfo.SiteAssembly(environment.ApplicationName),
            environment.EnvironmentName));
    }
}
