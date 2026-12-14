using System.Collections.Concurrent;
using System.Net.Http.Headers;
using System.Net.Http.Json;
using System.Text;
using System.Text.Json;
using System.Text.Json.Nodes;

using uSync.Portal.Sites;

namespace uSync.Portal.Deploy.AzureDevOps;

/// <summary>
///  The Azure DevOps deploy provider: Azure Pipelines to deploy, Azure Repos for branches,
///  compares and fast-forwards.
/// </summary>
/// <remarks>
///  In sites.json:
///  <code>
///  "deploy": {
///    "type": "azure-devops",
///    "repo": "MyProject/my-site",              // project/repository
///    "workflow": "deploy-live",                 // the pipeline's name or numeric id
///    "ref": "main",
///    "inputs": { "target": "live" },            // the pipeline's runtime parameters
///    "options": { "organization": "jumoo" }     // or Deploy:AzureDevOps:Organization
///  }
///  </code>
///  Credentials: Deploy:AzureDevOps:Token, a personal access token with Code (read and write)
///  and Build (read and execute). With no token only public projects can be read.
///  options.baseUrl points at Azure DevOps Server instead of dev.azure.com.
/// </remarks>
public class AzureDevOpsDeployProvider : IDeployProvider
{
    public const string HttpClientName = "azure-devops";
    private const string ApiVersion = "api-version=7.1";

    private readonly IHttpClientFactory _httpClientFactory;
    private readonly IConfiguration _configuration;
    private readonly ILogger<AzureDevOpsDeployProvider> _logger;

    // pipeline names don't change often; save looking them up on every deploy and runs list.
    private readonly ConcurrentDictionary<string, int> _pipelineIds = new();

    public AzureDevOpsDeployProvider(IHttpClientFactory httpClientFactory, IConfiguration configuration, ILogger<AzureDevOpsDeployProvider> logger)
    {
        _httpClientFactory = httpClientFactory;
        _configuration = configuration;
        _logger = logger;
    }

    public string Type => "azure-devops";
    public string DisplayName => "Azure DevOps";

    public async Task<DeployResult<CommitInfo>> GetHeadAsync(DeployConfig deploy, string? branch = null, CancellationToken cancellationToken = default)
    {
        if (Locate(deploy) is not { } at) return BadConfig<CommitInfo>(deploy);

        var query = $"searchCriteria.itemVersion.version={Uri.EscapeDataString(branch ?? deploy.Ref)}"
            + "&searchCriteria.itemVersion.versionType=branch&searchCriteria.$top=1";
        var result = await SendAsync(at, HttpMethod.Get, $"{at.Repo}/commits?{query}&{ApiVersion}", null, cancellationToken);
        if (!result.Ok) return result.As<CommitInfo>();

        return result.Json?["value"]?.AsArray().FirstOrDefault() is { } commit
            ? DeployResult<CommitInfo>.Ok(ToCommit(at, commit))
            : DeployResult<CommitInfo>.Fail(404, $"No commits on {branch ?? deploy.Ref}");
    }

    /// <summary>
    ///  Diffs - Get gives the counts: aheadCount is the commits in target (head) that base lacks,
    ///  which is how far base is behind. commitsbatch gives the commits themselves.
    /// </summary>
    public async Task<DeployResult<CompareInfo>> CompareAsync(DeployConfig deploy, string baseSha, string headSha, CancellationToken cancellationToken = default)
    {
        if (Locate(deploy) is not { } at) return BadConfig<CompareInfo>(deploy);

        var diff = await DiffAsync(at, baseSha, headSha, cancellationToken);
        if (!diff.Ok)
        {
            // a commit Azure DevOps hasn't seen (a local build of unpushed work) comes back as a 400 or 404.
            return diff.Status is 400 or 404
                ? DeployResult<CompareInfo>.Fail(404, diff.Error ?? "Unknown commit")
                : diff.As<CompareInfo>();
        }

        var behindBy = diff.Json?["aheadCount"]?.GetValue<int>() ?? 0;
        var aheadBy = diff.Json?["behindCount"]?.GetValue<int>() ?? 0;

        IReadOnlyList<CommitInfo> commits = [];
        if (behindBy > 0)
        {
            // the commits head has that base doesn't, newest first. itemVersion is the base and
            // compareVersion the head: the other way round returns nothing (checked on a real repo).
            var batch = await SendAsync(at, HttpMethod.Post, $"{at.Repo}/commitsbatch?$top=10&{ApiVersion}", new
            {
                itemVersion = new { version = baseSha, versionType = "commit" },
                compareVersion = new { version = headSha, versionType = "commit" },
            }, cancellationToken);
            if (batch.Ok) commits = (batch.Json?["value"]?.AsArray() ?? []).Select(c => ToCommit(at, c!)).ToList();
        }

        var status = (behindBy, aheadBy) switch
        {
            (0, 0) => "identical",
            (_, 0) => "ahead",
            (0, _) => "behind",
            _ => "diverged",
        };
        var url = $"{at.Web}/_git/{at.RepoName}/branchCompare?baseVersion=GC{baseSha}&targetVersion=GC{headSha}";
        return DeployResult<CompareInfo>.Ok(new CompareInfo(status, behindBy, aheadBy, commits, url));
    }

    public async Task<DeployResult<IReadOnlyList<DeployRun>>> ListRunsAsync(DeployConfig deploy, int count, CancellationToken cancellationToken = default)
    {
        if (Locate(deploy) is not { } at) return BadConfig<IReadOnlyList<DeployRun>>(deploy);
        var pipeline = await PipelineIdAsync(at, deploy, cancellationToken);
        if (pipeline.Value is not { } id) return DeployResult<IReadOnlyList<DeployRun>>.Fail(pipeline.StatusCode, pipeline.Error ?? "No pipeline");

        // the Build API, not Pipelines: it filters by branch and says which commit each run built.
        var query = $"definitions={id}&branchName={Uri.EscapeDataString(BranchRef(deploy.Ref))}&$top={count}&queryOrder=queueTimeDescending";
        var result = await SendAsync(at, HttpMethod.Get, $"{at.Project}/_apis/build/builds?{query}&{ApiVersion}", null, cancellationToken);
        if (!result.Ok) return result.As<IReadOnlyList<DeployRun>>();

        var runs = (result.Json?["value"]?.AsArray() ?? []).Select(b => new DeployRun(
            Id: b?["id"]?.ToString() ?? string.Empty,
            Title: b?["buildNumber"]?.GetValue<string>(),
            Status: b?["status"]?.GetValue<string>() switch
            {
                "completed" => "completed",
                "inProgress" or "cancelling" => "in_progress",
                _ => "queued",
            },
            Conclusion: b?["result"]?.GetValue<string>() switch
            {
                null => null,
                "succeeded" => "success",
                "partiallySucceeded" => "partially_succeeded",
                "failed" => "failure",
                "canceled" => "cancelled",
                var other => other,
            },
            Actor: b?["requestedFor"]?["displayName"]?.GetValue<string>(),
            Sha: b?["sourceVersion"]?.GetValue<string>() is { Length: >= 7 } sha ? sha[..7] : null,
            CreatedAt: DateTimeOffset.TryParse(b?["queueTime"]?.GetValue<string>(), out var queued) ? queued : DateTimeOffset.UtcNow,
            Url: b?["_links"]?["web"]?["href"]?.GetValue<string>())).ToList();

        return DeployResult<IReadOnlyList<DeployRun>>.Ok(runs);
    }

    /// <summary>Runs the pipeline on the site's branch, with deploy.inputs as its runtime parameters.</summary>
    public async Task<DeployResult> StartDeployAsync(DeployConfig deploy, CancellationToken cancellationToken = default)
    {
        if (Locate(deploy) is not { } at) return BadConfig<object>(deploy);
        var pipeline = await PipelineIdAsync(at, deploy, cancellationToken);
        if (pipeline.Value is not { } id) return pipeline;

        var result = await SendAsync(at, HttpMethod.Post, $"{at.Project}/_apis/pipelines/{id}/runs?{ApiVersion}", new
        {
            resources = new { repositories = new { self = new { refName = BranchRef(deploy.Ref) } } },
            templateParameters = deploy.Inputs ?? [],
        }, cancellationToken);
        return result.Ok ? DeployResult.Ok() : result.As<object>();
    }

    /// <summary>Cancels a build: a PATCH that sets its status to cancelling. Needs Build (read and execute).</summary>
    public async Task<DeployResult> CancelRunAsync(DeployConfig deploy, string runId, CancellationToken cancellationToken = default)
    {
        if (Locate(deploy) is not { } at) return BadConfig<object>(deploy);
        if (!int.TryParse(runId, out var id)) return DeployResult.Fail(400, $"'{runId}' isn't an Azure DevOps build id.");

        var result = await SendAsync(at, HttpMethod.Patch, $"{at.Project}/_apis/build/builds/{id}?{ApiVersion}", new { status = "cancelling" }, cancellationToken);
        return result.Ok ? DeployResult.Ok()
            : result.Status is 403 ? DeployResult.Fail(403, $"Azure DevOps refused to cancel build {id}. The token needs Build (read and execute).")
            : result.As<object>();
    }

    /// <summary>
    ///  Azure Repos has no fast-forward call: a ref update moves a branch anywhere. So check
    ///  first that the branch has nothing sha lacks, then update with the head we checked as the
    ///  old value, so a push in between makes the update fail rather than lose commits.
    /// </summary>
    public async Task<DeployResult> FastForwardAsync(DeployConfig deploy, string sha, CancellationToken cancellationToken = default)
    {
        if (Locate(deploy) is not { } at) return BadConfig<object>(deploy);

        var head = await GetHeadAsync(deploy, null, cancellationToken);
        if (head.Value is not { } current) return head;
        if (string.Equals(current.Sha, sha, StringComparison.OrdinalIgnoreCase)) return DeployResult.Ok();

        var diff = await DiffAsync(at, current.Sha, sha, cancellationToken);
        if (!diff.Ok) return diff.As<object>();
        if ((diff.Json?["behindCount"]?.GetValue<int>() ?? 0) > 0)
            return DeployResult.Fail(409, $"{deploy.Ref} has commits the other branch doesn't, so it can't be fast-forwarded. Merge them by hand.");

        var update = await SendAsync(at, HttpMethod.Post, $"{at.Repo}/refs?{ApiVersion}", new[]
        {
            new { name = BranchRef(deploy.Ref), oldObjectId = current.Sha, newObjectId = sha },
        }, cancellationToken);
        if (!update.Ok)
            return update.Status is 401 or 403
                ? DeployResult.Fail(403, $"Azure DevOps refused to move {deploy.Ref}. The token needs Code (read and write) on {at.RepoName}.")
                : update.As<object>();

        // the answer is a list of results, one per ref, wrapped in { value: [...] }.
        var refResult = (update.Json?["value"] ?? update.Json)?.AsArray().FirstOrDefault();
        if (refResult?["success"]?.GetValue<bool>() == true) return DeployResult.Ok();

        var why = refResult?["updateStatus"]?.GetValue<string>() ?? "unknown";
        var message = refResult?["customMessage"]?.GetValue<string>();
        return why switch
        {
            "staleOldObjectId" => DeployResult.Fail(409, $"{deploy.Ref} moved while promoting. Reload and try again."),
            "writePermissionRequired" or "forcePushRequired" =>
                DeployResult.Fail(403, $"Azure DevOps refused to move {deploy.Ref} ({why}). The token needs Code (read and write) on {at.RepoName}."),
            "rejectedByPolicy" =>
                DeployResult.Fail(403, $"A branch policy on {deploy.Ref} stops direct updates{(message is null ? "" : $": {message}")}. Promote with a pull request instead."),
            _ => DeployResult.Fail(409, $"Azure DevOps didn't move {deploy.Ref} ({why}){(message is null ? "" : $": {message}")}"),
        };
    }

    // --- helpers ------------------------------------------------------------------------

    /// <summary>Where a site's repo lives: API paths and the web address.</summary>
    internal record Location(string Api, string Web, string Project, string Repo, string RepoName);

    internal Location? Locate(DeployConfig deploy)
    {
        var parts = deploy.Repo.Split('/', 2, StringSplitOptions.TrimEntries | StringSplitOptions.RemoveEmptyEntries);
        var organization = Option(deploy, "organization") ?? _configuration["Deploy:AzureDevOps:Organization"];
        var baseUrl = (Option(deploy, "baseUrl") ?? (organization is { Length: > 0 } ? $"https://dev.azure.com/{Uri.EscapeDataString(organization)}" : null))?.TrimEnd('/');
        if (parts.Length != 2 || baseUrl is null || !IsAllowedHost(baseUrl)) return null;

        var project = Uri.EscapeDataString(parts[0]);
        var repo = Uri.EscapeDataString(parts[1]);
        return new Location(
            Api: baseUrl,
            Web: $"{baseUrl}/{project}",
            Project: project,
            Repo: $"{project}/_apis/git/repositories/{repo}",
            RepoName: repo);
    }

    /// <summary>
    ///  The token goes to every request, so only to https on Azure DevOps itself (dev.azure.com,
    ///  *.visualstudio.com) or an Azure DevOps Server named in Deploy:AzureDevOps:AllowedHosts.
    ///  An edit to a site's deploy.options.baseUrl can't send it anywhere else.
    /// </summary>
    internal bool IsAllowedHost(string baseUrl)
    {
        if (!Uri.TryCreate(baseUrl, UriKind.Absolute, out var uri) || uri.Scheme != Uri.UriSchemeHttps) return false;
        var host = uri.IdnHost;
        if (host.Equals("dev.azure.com", StringComparison.OrdinalIgnoreCase)
            || host.EndsWith(".visualstudio.com", StringComparison.OrdinalIgnoreCase))
            return true;

        var allowed = _configuration.GetSection("Deploy:AzureDevOps:AllowedHosts").Get<string[]>() ?? [];
        return allowed.Any(a => string.Equals(a.Trim(), host, StringComparison.OrdinalIgnoreCase));
    }

    private static string? Option(DeployConfig deploy, string name)
        => deploy.Options?.FirstOrDefault(o => string.Equals(o.Key, name, StringComparison.OrdinalIgnoreCase)).Value is { Length: > 0 } value ? value : null;

    private static DeployResult<T> BadConfig<T>(DeployConfig deploy) => DeployResult<T>.Fail(400,
        $"Azure DevOps needs deploy.repo as project/repository (got '{deploy.Repo}') and an organization (deploy.options.organization or Deploy:AzureDevOps:Organization). " +
        "A deploy.options.baseUrl must be https, on dev.azure.com or a host listed in Deploy:AzureDevOps:AllowedHosts.");

    private static string BranchRef(string branch) => branch.StartsWith("refs/", StringComparison.Ordinal) ? branch : $"refs/heads/{branch}";

    private Task<Response> DiffAsync(Location at, string baseSha, string targetSha, CancellationToken cancellationToken)
        => SendAsync(at, HttpMethod.Get,
            $"{at.Repo}/diffs/commits?baseVersion={Uri.EscapeDataString(baseSha)}&baseVersionType=commit"
            + $"&targetVersion={Uri.EscapeDataString(targetSha)}&targetVersionType=commit&$top=1&{ApiVersion}", null, cancellationToken);

    /// <summary>deploy.workflow as a pipeline id: a number is used as it is, a name is looked up.</summary>
    private async Task<DeployResult<int?>> PipelineIdAsync(Location at, DeployConfig deploy, CancellationToken cancellationToken)
    {
        var workflow = deploy.Workflow?.Trim() ?? string.Empty;
        if (int.TryParse(workflow, out var id)) return DeployResult<int?>.Ok(id);

        var key = $"{at.Project}|{workflow}";
        if (_pipelineIds.TryGetValue(key, out id)) return DeployResult<int?>.Ok(id);

        var result = await SendAsync(at, HttpMethod.Get, $"{at.Project}/_apis/pipelines?$top=1000&{ApiVersion}", null, cancellationToken);
        if (!result.Ok) return result.As<int?>();

        var match = (result.Json?["value"]?.AsArray() ?? [])
            .FirstOrDefault(p => string.Equals(p?["name"]?.GetValue<string>(), workflow, StringComparison.OrdinalIgnoreCase));
        if (match?["id"]?.GetValue<int>() is not { } found)
            return DeployResult<int?>.Fail(404, $"No pipeline called '{workflow}' in {Uri.UnescapeDataString(at.Project)}");

        _pipelineIds[key] = found;
        return DeployResult<int?>.Ok(found);
    }

    /// <remarks>
    ///  The url is built here, not taken from remoteUrl, which leaves spaces in project and repo
    ///  names unescaped.
    /// </remarks>
    private static CommitInfo ToCommit(Location at, JsonNode commit)
    {
        var sha = commit["commitId"]?.GetValue<string>() ?? string.Empty;
        return new(
            Sha: sha,
            Message: commit["comment"]?.GetValue<string>()?.Split('\n')[0].TrimEnd('\r'),
            Author: commit["author"]?["name"]?.GetValue<string>(),
            Date: DateTimeOffset.TryParse(commit["author"]?["date"]?.GetValue<string>(), out var date) ? date : null,
            Url: sha.Length > 0 ? $"{at.Web}/_git/{at.RepoName}/commit/{sha}" : null);
    }

    /// <summary>An Azure DevOps answer: status, parsed body, and a readable error.</summary>
    internal record Response(int Status, JsonNode? Json, string? Error)
    {
        public bool Ok => Status is >= 200 and < 300;
        public DeployResult<T> As<T>() => DeployResult<T>.Fail(Status, Error ?? $"Azure DevOps: {Status}");
    }

    private async Task<Response> SendAsync(Location at, HttpMethod method, string path, object? body, CancellationToken cancellationToken)
    {
        var client = _httpClientFactory.CreateClient(HttpClientName);
        using var request = new HttpRequestMessage(method, $"{at.Api}/{path}");
        request.Headers.Accept.ParseAdd("application/json");
        request.Headers.UserAgent.ParseAdd("usync-portal");

        var token = _configuration["Deploy:AzureDevOps:Token"];
        if (!string.IsNullOrEmpty(token))
            request.Headers.Authorization = new AuthenticationHeaderValue("Basic", Convert.ToBase64String(Encoding.ASCII.GetBytes($":{token}")));
        if (body is not null)
            request.Content = JsonContent.Create(body);

        try
        {
            using var response = await client.SendAsync(request, cancellationToken);
            var status = (int)response.StatusCode;

            // no or bad credentials: Azure DevOps redirects to its sign-in page (3xx), or answers
            // 203 with that page's HTML, rather than a plain 401.
            if (status is 203 or 401 || status is >= 300 and < 400)
            {
                _logger.LogWarning("Azure DevOps {method} {path} wants a sign-in ({status})", method, path, status);
                return new Response(401, null, string.IsNullOrEmpty(token)
                    ? "Azure DevOps: sign-in needed. Set Deploy:AzureDevOps:Token to a personal access token."
                    : "Azure DevOps: the token was refused. Check it hasn't expired and covers this organization.");
            }

            var content = await response.Content.ReadAsStringAsync(cancellationToken);
            JsonNode? json = null;
            try { json = string.IsNullOrWhiteSpace(content) ? null : JsonNode.Parse(content); }
            catch (JsonException) { }

            if (response.IsSuccessStatusCode) return new Response(status, json, null);

            _logger.LogWarning("Azure DevOps {method} {path} returned {status}", method, path, status);
            var message = (json as JsonObject)?["message"]?.GetValue<string>() ?? response.ReasonPhrase ?? "error";
            return new Response(status, json, $"Azure DevOps: {message}");
        }
        catch (HttpRequestException ex)
        {
            return new Response(502, null, $"Azure DevOps unreachable: {ex.Message}");
        }
    }
}
