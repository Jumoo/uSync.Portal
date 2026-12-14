using uSync.Portal.Sites;

namespace uSync.Portal.Deploy;

/// <summary>
///  Where a site's code lives and how it gets deployed: GitHub, Azure DevOps, and so on.
///  The deploy component does the rest (what the site runs, the Deploy tab, promote, audit),
///  so a provider only answers questions about branches and runs.
/// </summary>
/// <remarks>
///  A site picks its provider with <c>deploy.type</c> in sites.json. Register a provider from
///  a component: <c>services.AddSingleton&lt;IDeployProvider, MyProvider&gt;()</c>.
///  Every call gets the site's <see cref="DeployConfig"/>; nothing comes from the browser
///  except the sha a promote was shown.
/// </remarks>
public interface IDeployProvider
{
    /// <summary>Matches <c>deploy.type</c> in sites.json, e.g. "github".</summary>
    string Type { get; }

    /// <summary>Shown to people: "compare on GitHub", "not on GitHub".</summary>
    string DisplayName { get; }

    /// <summary>The newest commit on a branch (the site's own when <paramref name="branch"/> is null).</summary>
    Task<DeployResult<CommitInfo>> GetHeadAsync(DeployConfig deploy, string? branch = null, CancellationToken cancellationToken = default);

    /// <summary>
    ///  How far apart two commits are. <see cref="CompareInfo.BehindBy"/> counts commits in
    ///  <paramref name="headSha"/> that <paramref name="baseSha"/> lacks: with base = what the site
    ///  runs and head = its branch, how far the site is behind. A commit the provider has never
    ///  seen (a local build of unpushed work) is a 404.
    /// </summary>
    Task<DeployResult<CompareInfo>> CompareAsync(DeployConfig deploy, string baseSha, string headSha, CancellationToken cancellationToken = default);

    /// <summary>The site's last few deploy runs, newest first.</summary>
    Task<DeployResult<IReadOnlyList<DeployRun>>> ListRunsAsync(DeployConfig deploy, int count, CancellationToken cancellationToken = default);

    /// <summary>
    ///  Starts the site's deploy (<see cref="DeployConfig.Workflow"/> on <see cref="DeployConfig.Ref"/>,
    ///  with <see cref="DeployConfig.Inputs"/>). Only called when Workflow is set.
    /// </summary>
    Task<DeployResult> StartDeployAsync(DeployConfig deploy, CancellationToken cancellationToken = default);

    /// <summary>
    ///  Moves the site's branch to <paramref name="sha"/>, only if that's a fast-forward. Answer
    ///  409 when it isn't, 403 when the credentials can't write the branch. Never merge or force.
    /// </summary>
    Task<DeployResult> FastForwardAsync(DeployConfig deploy, string sha, CancellationToken cancellationToken = default);

    /// <summary>
    ///  Stops one of the site's runs that hasn't finished. The deploy component has already
    ///  checked <paramref name="runId"/> is one of the site's runs. A provider that can't cancel
    ///  keeps this default, a 501.
    /// </summary>
    Task<DeployResult> CancelRunAsync(DeployConfig deploy, string runId, CancellationToken cancellationToken = default)
        => Task.FromResult(DeployResult.Fail(501, $"{DisplayName} runs can't be cancelled from the portal."));

    /// <summary>
    ///  Why a queued run hasn't started, in a sentence people can act on: "the runner with these
    ///  labels is offline", say. Null when the provider can't tell, or nothing looks wrong. Only
    ///  asked about a run that has been queued for a while.
    /// </summary>
    Task<string?> ExplainQueuedAsync(DeployConfig deploy, string runId, CancellationToken cancellationToken = default)
        => Task.FromResult<string?>(null);
}
