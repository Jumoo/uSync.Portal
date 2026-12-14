using System.Text.Json.Nodes;

using uSync.Portal.Components;
using uSync.Portal.Endpoints;
using uSync.Portal.Sites;

namespace uSync.Portal.Deploy;

/// <summary>
///  Git deploys, for any provider: is a site running the head of its branch, start its deploy,
///  list its runs, promote one branch to another. The repo, branch, workflow and inputs all come
///  from sites.json, never from the browser; the provider comes from <c>deploy.type</c>.
/// </summary>
public class DeployComponent : IPortalComponent
{
    public void ConfigureServices(IServiceCollection services, IConfiguration configuration)
    {
        services.AddSingleton<DeployProviders>();
        services.AddSingleton<uSync.Portal.Alerts.IAlertCheck, DeployAlertCheck>();
    }

    public void MapEndpoints(PortalEndpoints endpoints)
    {
        var deploy = endpoints.Sites.MapGroup("{id}/deploy");

        deploy.MapGet("state", State);

        deploy.MapGet("runs", Runs);
        deploy.MapPost("runs/{runId}/cancel", Cancel);

        deploy.MapPost("", async (string id, DeployProviders providers, SiteActions actions, CancellationToken ct) =>
        {
            if (providers.For(id, needsWorkflow: true) is not { } d) return providers.NotFound(id);

            // one deploy at a time: a second would queue behind the first, or race it on the server.
            // if the runs can't be read, let the deploy go ahead rather than block it.
            var runs = await d.Provider.ListRunsAsync(d.Config, 5, ct);
            if (runs.Value?.FirstOrDefault(r => r.Status != "completed") is { } active)
                return Results.Conflict(new
                {
                    title = $"A deploy is already {(active.Status == "in_progress" ? "running" : "queued")} ({active.Title ?? $"#{active.Id}"}). Wait for it to finish.",
                });

            actions.Audit(id, $"deploy {d.Config.Repo} {d.Config.Workflow}@{d.Config.Ref} ({d.Provider.Type})");

            var result = await d.Provider.StartDeployAsync(d.Config, ct);
            return result.IsSuccess
                ? Results.Json(new { started = true, d.Config.Repo, d.Config.Workflow, d.Config.Ref }, statusCode: 202)
                : Problem(result);
        });

        deploy.MapPost("promote", Promote);
    }

    /// <summary>
    ///  Fast-forwards the site's branch to the head of its promoteFrom branch. The browser sends
    ///  the sha it showed the user; if the branch has moved since, nothing happens (409), so a
    ///  promote never takes in commits nobody looked at.
    /// </summary>
    private static async Task<IResult> Promote(string id, PromoteRequest request, DeployProviders providers, SiteActions actions, CancellationToken ct)
    {
        if (providers.For(id, needsWorkflow: false) is not { } d) return providers.NotFound(id);
        if (d.Config.PromoteFrom is not { Length: > 0 } from)
            return Results.NotFound(new { title = "This site has no branch to promote from" });

        var head = await d.Provider.GetHeadAsync(d.Config, from, ct);
        if (head.Value is not { } fromHead) return Problem(head);
        if (!string.Equals(fromHead.Sha, request.Sha, StringComparison.OrdinalIgnoreCase))
            return Results.Conflict(new { title = $"{from} has moved since you looked. Reload and check what's waiting." });

        actions.Audit(id, $"promote {d.Config.Repo} {from}@{fromHead.Sha[..7]} -> {d.Config.Ref} ({d.Provider.Type})");

        var result = await d.Provider.FastForwardAsync(d.Config, fromHead.Sha, ct);
        return result.IsSuccess
            ? Results.Json(new { promoted = true, from, to = d.Config.Ref, sha = fromHead.Sha })
            : Problem(result);
    }

    public record PromoteRequest(string Sha);

    /// <summary>How long a run can sit queued before the Deploy tab asks the provider why.</summary>
    internal static readonly TimeSpan QueuedTooLong = TimeSpan.FromMinutes(1);

    /// <summary>The site's last few runs, newest first, with why a long-queued one hasn't started.</summary>
    private static async Task<IResult> Runs(string id, DeployProviders providers, CancellationToken ct)
    {
        if (providers.For(id, needsWorkflow: true) is not { } d) return providers.NotFound(id);
        var result = await d.Provider.ListRunsAsync(d.Config, 5, ct);
        if (result.Value is not { } runs) return Problem(result);

        // only the run that's holding things up, and only once it has waited a while.
        var stuck = runs.FirstOrDefault(r => r.Status == "queued" && DateTimeOffset.UtcNow - r.CreatedAt > QueuedTooLong);
        if (stuck is not null && await d.Provider.ExplainQueuedAsync(d.Config, stuck.Id, ct) is { } why)
            runs = runs.Select(r => r == stuck ? r with { Waiting = why } : r).ToList();

        return Results.Json(new { runs });
    }

    /// <summary>
    ///  Cancels one of the site's runs. The run id comes from the browser, so it has to be one of
    ///  the runs this site's deploy lists (same workflow, same branch), and not finished.
    /// </summary>
    private static async Task<IResult> Cancel(string id, string runId, DeployProviders providers, SiteActions actions, CancellationToken ct)
    {
        if (providers.For(id, needsWorkflow: true) is not { } d) return providers.NotFound(id);

        var runs = await d.Provider.ListRunsAsync(d.Config, 20, ct);
        if (runs.Value is null) return Problem(runs);
        if (runs.Value.FirstOrDefault(r => r.Id == runId) is not { } run)
            return Results.NotFound(new { title = "That isn't one of this site's recent deploy runs." });
        if (run.Status == "completed")
            return Results.Conflict(new { title = "That run has already finished." });

        actions.Audit(id, $"cancel deploy run {run.Id} ({run.Title}) {d.Config.Repo} {d.Config.Workflow}@{d.Config.Ref} ({d.Provider.Type})");

        var result = await d.Provider.CancelRunAsync(d.Config, run.Id, ct);
        return result.IsSuccess ? Results.Json(new { cancelling = true, run.Id }, statusCode: 202) : Problem(result);
    }

    /// <summary>What the site runs, what its branch is at, and the commits in between.</summary>
    private static async Task<IResult> State(string id, DeployProviders providers, SiteClient client, CancellationToken ct)
    {
        if (providers.For(id, needsWorkflow: false) is not { } d) return providers.NotFound(id);
        var (site, config, provider) = d;

        // the site's deploymentInfo endpoint: its type's (Umbraco has one), or endpoints.deploymentInfo in sites.json.
        var infoTask = client.GetEndpointAsync(site, SiteEndpoints.DeploymentInfo);
        var headTask = provider.GetHeadAsync(config, null, ct);
        await Task.WhenAll(infoTask, headTask);

        var info = infoTask.Result;
        var head = headTask.Result;
        var running = info.IsSuccess ? JsonNode.Parse(info.Body) as JsonObject : null;
        var runningSha = running?["commit"]?.GetValue<string>();

        object? compare = null;
        if (runningSha is { Length: > 0 } && head.Value is { } branchHead)
        {
            var result = await provider.CompareAsync(config, runningSha, branchHead.Sha, ct);
            compare = result.Value as object ?? new
            {
                // usually a commit the provider has never seen: a local build of unpushed work.
                status = "unknown",
                error = result.StatusCode == 404 ? $"{provider.DisplayName} doesn't know this commit" : result.Error,
            };
        }

        // what a promote would bring in: the promoteFrom head compared with this branch's head.
        object? promote = null;
        if (config.PromoteFrom is { Length: > 0 } from)
        {
            var fromHead = await provider.GetHeadAsync(config, from, ct);
            CompareInfo? promoteCompare = null;
            var error = fromHead.IsSuccess ? null : fromHead.Error;
            if (head.Value is { } h && fromHead.Value is { } f)
            {
                var result = await provider.CompareAsync(config, h.Sha, f.Sha, ct);
                promoteCompare = result.Value;
                error ??= result.IsSuccess ? null : result.Error;
            }
            promote = new { from, head = fromHead.Value, compare = promoteCompare, error };
        }

        return Results.Json(new
        {
            provider = provider.DisplayName,
            config.Repo,
            branch = config.Ref,
            canDeploy = !string.IsNullOrWhiteSpace(config.Workflow),
            running,
            runningError = info.IsSuccess ? null
                : info.StatusCode == 404 ? "The site doesn't report its commit (no deploymentInfo endpoint)"
                : PortalResults.Title(info),
            head = head.Value,
            headError = head.IsSuccess ? null : head.Error,
            compare,
            promote,
        });
    }

    private static IResult Problem(DeployResult result)
        => Results.Json(new { title = result.Error ?? $"{result.StatusCode}" }, statusCode: result.StatusCode);
}

/// <summary>Finds a site's deploy settings and its provider.</summary>
public class DeployProviders(SiteRegistry registry, IEnumerable<IDeployProvider> providers)
{
    private readonly Dictionary<string, IDeployProvider> _byType =
        providers.ToDictionary(p => p.Type, StringComparer.OrdinalIgnoreCase);

    public IReadOnlyCollection<IDeployProvider> All => _byType.Values;

    public record Match(SiteConfig Site, DeployConfig Config, IDeployProvider Provider);

    /// <summary>
    ///  The site's deploy block and provider, if the site has the deploy feature, a repo and a
    ///  branch, a provider for its type, and (when asked) a workflow.
    /// </summary>
    public Match? For(string id, bool needsWorkflow)
        => registry.Get(id) is { Deploy: { } deploy } site && site.Has("deploy")
            && !string.IsNullOrWhiteSpace(deploy.Repo) && !string.IsNullOrWhiteSpace(deploy.Ref)
            && (!needsWorkflow || !string.IsNullOrWhiteSpace(deploy.Workflow))
            && _byType.TryGetValue(deploy.Type, out var provider)
                ? new Match(site, deploy, provider)
                : null;

    public IResult NotFound(string id)
        => registry.Get(id)?.Deploy is { } deploy && !_byType.ContainsKey(deploy.Type)
            ? Results.NotFound(new { title = $"No deploy provider for '{deploy.Type}'. Installed: {string.Join(", ", _byType.Keys)}" })
            : Results.NotFound(new { title = "No deploy set up for this site" });
}
