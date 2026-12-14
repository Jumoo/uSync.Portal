using System.Net.Http.Headers;
using System.Net.Http.Json;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using System.Text.Json.Nodes;

using Microsoft.Extensions.Logging;

using uSync.Portal.Endpoints;
using uSync.Portal.Sites;

namespace uSync.Portal.Deploy.GitHub;

/// <summary>
///  The GitHub deploy provider: GitHub Actions workflows (deploy.workflow is the workflow file),
///  branches, compares and fast-forwards on deploy.repo (owner/name).
/// </summary>
/// <remarks>
///  Auth, from the Deploy:GitHub configuration section, first match wins:
///  <list type="bullet">
///   <item>AppId + InstallationId + PrivateKey (PEM): a GitHub App
///   with Actions read and write on the site repos. The better choice: org owned, scoped to the
///   repos it is installed on, tokens last an hour.</item>
///   <item>Token: a fine-grained personal access token with Actions read and write.</item>
///   <item>Neither: anonymous. Listing runs on public repos works, starting one doesn't.</item>
///  </list>
/// </remarks>
public class GitHubDeployProvider : IDeployProvider
{
    public const string HttpClientName = "github";

    private readonly IHttpClientFactory _httpClientFactory;
    private readonly ILogger<GitHubDeployProvider> _logger;
    private readonly SemaphoreSlim _tokenLock = new(1, 1);
    private (string Token, DateTimeOffset Expires)? _appToken;

    private readonly IConfiguration _configuration;

    public GitHubDeployProvider(IHttpClientFactory httpClientFactory, IConfiguration configuration, ILogger<GitHubDeployProvider> logger)
    {
        _httpClientFactory = httpClientFactory;
        _configuration = configuration;
        _logger = logger;
    }

    public string Type => "github";
    public string DisplayName => "GitHub";

    public string AuthMode =>
        HasAppSettings ? "github-app"
        : !string.IsNullOrEmpty(Setting("Token")) ? "token"
        : "anonymous";

    /// <summary>workflow_dispatch. GitHub answers 204 with no run id; the Deploy tab watches the runs list.</summary>
    public async Task<DeployResult> StartDeployAsync(DeployConfig deploy, CancellationToken cancellationToken = default)
    {
        var path = $"/repos/{deploy.Repo}/actions/workflows/{Uri.EscapeDataString(deploy.Workflow ?? string.Empty)}/dispatches";
        var result = await SendAsync(HttpMethod.Post, path, new { @ref = deploy.Ref, inputs = deploy.Inputs ?? [] }, cancellationToken);
        return result.IsSuccess ? DeployResult.Ok() : Fail(result);
    }

    public async Task<DeployResult<IReadOnlyList<DeployRun>>> ListRunsAsync(DeployConfig deploy, int count, CancellationToken cancellationToken = default)
    {
        var path = $"/repos/{deploy.Repo}/actions/workflows/{Uri.EscapeDataString(deploy.Workflow ?? string.Empty)}/runs"
            + $"?per_page={count}&branch={Uri.EscapeDataString(deploy.Ref)}&exclude_pull_requests=true";

        var result = await SendAsync(HttpMethod.Get, path, null, cancellationToken);
        if (!result.IsSuccess) return Fail<IReadOnlyList<DeployRun>>(result);

        var runs = JsonNode.Parse(result.Body)?["workflow_runs"]?.AsArray() ?? [];
        return DeployResult<IReadOnlyList<DeployRun>>.Ok(runs.Select(r => new DeployRun(
            Id: r?["id"]?.ToString() ?? string.Empty,
            Title: r?["display_title"]?.GetValue<string>(),
            Status: r?["status"]?.GetValue<string>() ?? "unknown",
            Conclusion: r?["conclusion"]?.GetValue<string>(),
            Actor: r?["triggering_actor"]?["login"]?.GetValue<string>(),
            Sha: r?["head_sha"]?.GetValue<string>()?[..7],
            CreatedAt: DateTimeOffset.Parse(r?["created_at"]?.GetValue<string>() ?? DateTimeOffset.UtcNow.ToString("o")),
            Url: r?["html_url"]?.GetValue<string>())).ToList());
    }

    public async Task<DeployResult<CommitInfo>> GetHeadAsync(DeployConfig deploy, string? branch = null, CancellationToken cancellationToken = default)
    {
        var result = await SendAsync(HttpMethod.Get, $"/repos/{deploy.Repo}/commits/{EscapeRef(branch ?? deploy.Ref)}", null, cancellationToken);
        return result.IsSuccess ? DeployResult<CommitInfo>.Ok(ToCommit(JsonNode.Parse(result.Body))) : Fail<CommitInfo>(result);
    }

    /// <summary>
    ///  Moves the site's branch to sha, only if that's a fast-forward (GitHub answers 422
    ///  otherwise). Needs Contents write on the repo.
    /// </summary>
    public async Task<DeployResult> FastForwardAsync(DeployConfig deploy, string sha, CancellationToken cancellationToken = default)
    {
        var result = await SendAsync(HttpMethod.Patch, $"/repos/{deploy.Repo}/git/refs/heads/{EscapeRef(deploy.Ref)}", new { sha, force = false }, cancellationToken);
        return result.StatusCode switch
        {
            >= 200 and < 300 => DeployResult.Ok(),
            422 => DeployResult.Fail(409, $"{deploy.Ref} has commits the other branch doesn't, so it can't be fast-forwarded. Merge them by hand."),
            403 or 404 => DeployResult.Fail(403, $"GitHub refused to move {deploy.Ref} ({result.StatusCode}). The token needs Contents read and write on {deploy.Repo}."),
            _ => Fail(result),
        };
    }

    /// <summary>Cancels a run. GitHub answers 202, or 409 when the run has already finished.</summary>
    public async Task<DeployResult> CancelRunAsync(DeployConfig deploy, string runId, CancellationToken cancellationToken = default)
    {
        var result = await SendAsync(HttpMethod.Post, $"/repos/{deploy.Repo}/actions/runs/{Uri.EscapeDataString(runId)}/cancel", null, cancellationToken);
        return result.StatusCode switch
        {
            >= 200 and < 300 => DeployResult.Ok(),
            409 => DeployResult.Fail(409, "GitHub says the run has already finished."),
            403 or 404 => DeployResult.Fail(403, $"GitHub refused to cancel the run ({result.StatusCode}). The token needs Actions read and write on {deploy.Repo}."),
            _ => Fail(result),
        };
    }

    /// <summary>
    ///  A queued run is a job waiting for a runner with its labels. For self-hosted labels,
    ///  check the repo's runners: none with those labels, all offline, or all busy. Listing
    ///  runners needs Administration read; without it, say which labels it waits for.
    ///  Runners shared from an organization aren't in the repo's list, so a self-hosted job
    ///  with no match there only gets the labels.
    /// </summary>
    public async Task<string?> ExplainQueuedAsync(DeployConfig deploy, string runId, CancellationToken cancellationToken = default)
    {
        var jobs = await SendAsync(HttpMethod.Get, $"/repos/{deploy.Repo}/actions/runs/{Uri.EscapeDataString(runId)}/jobs?filter=latest", null, cancellationToken);
        if (!jobs.IsSuccess) return null;

        var job = (JsonNode.Parse(jobs.Body)?["jobs"]?.AsArray() ?? [])
            .FirstOrDefault(j => j?["status"]?.GetValue<string>() is "queued" or "waiting" or "pending");
        var labels = (job?["labels"]?.AsArray() ?? []).Select(l => l?.GetValue<string>()).OfType<string>().ToList();
        if (labels.Count == 0) return null;

        var wanted = string.Join(", ", labels);
        if (!labels.Contains("self-hosted", StringComparer.OrdinalIgnoreCase))
            return $"Waiting for a GitHub-hosted runner ({wanted}). Check the account has Actions minutes left, and githubstatus.com.";

        var list = await SendAsync(HttpMethod.Get, $"/repos/{deploy.Repo}/actions/runners?per_page=100", null, cancellationToken);
        if (!list.IsSuccess)
            return $"Waiting for a self-hosted runner with the labels {wanted}. Check one is online.";

        var runners = (JsonNode.Parse(list.Body)?["runners"]?.AsArray() ?? [])
            .Select(r => new
            {
                Name = r?["name"]?.GetValue<string>() ?? "?",
                Online = r?["status"]?.GetValue<string>() == "online",
                Busy = r?["busy"]?.GetValue<bool>() ?? false,
                Labels = (r?["labels"]?.AsArray() ?? []).Select(l => l?["name"]?.GetValue<string>()).OfType<string>().ToList(),
            })
            .Where(r => labels.All(l => r.Labels.Contains(l, StringComparer.OrdinalIgnoreCase)))
            .ToList();

        static string Names(IEnumerable<string> names) => string.Join(", ", names);
        if (runners.Count == 0)
            return $"No runner on {deploy.Repo} has the labels {wanted}. Register one, or check an organization runner is shared with the repo.";
        if (!runners.Any(r => r.Online))
            return $"The runner{(runners.Count == 1 ? "" : "s")} with the labels {wanted} ({Names(runners.Select(r => r.Name))}) {(runners.Count == 1 ? "is" : "are")} offline. Start {(runners.Count == 1 ? "it" : "one")} to run the deploy.";
        if (runners.Where(r => r.Online).All(r => r.Busy))
            return $"{Names(runners.Where(r => r.Online).Select(r => r.Name))} {(runners.Count(r => r.Online) == 1 ? "is" : "are")} busy with another job. The deploy starts when {(runners.Count(r => r.Online) == 1 ? "it's" : "one is")} free.";
        return null;
    }

    /// <summary>
    ///  GitHub's ahead_by counts commits in head that base lacks; with base = the site and
    ///  head = the branch, that's how far the site is behind.
    /// </summary>
    public async Task<DeployResult<CompareInfo>> CompareAsync(DeployConfig deploy, string baseSha, string headSha, CancellationToken cancellationToken = default)
    {
        var result = await SendAsync(HttpMethod.Get,
            $"/repos/{deploy.Repo}/compare/{Uri.EscapeDataString(baseSha)}...{Uri.EscapeDataString(headSha)}", null, cancellationToken);
        if (!result.IsSuccess) return Fail<CompareInfo>(result);

        var json = JsonNode.Parse(result.Body);
        var commits = json?["commits"]?.AsArray() ?? [];
        return DeployResult<CompareInfo>.Ok(new CompareInfo(
            Status: json?["status"]?.GetValue<string>() ?? "unknown",
            BehindBy: json?["ahead_by"]?.GetValue<int>() ?? 0,
            AheadBy: json?["behind_by"]?.GetValue<int>() ?? 0,
            // newest first, the last ten: what a deploy would bring in.
            Commits: commits.Reverse().Take(10).Select(ToCommit).ToList(),
            Url: json?["html_url"]?.GetValue<string>()));
    }

    private static CommitInfo ToCommit(JsonNode? c) => new(
        Sha: c?["sha"]?.GetValue<string>() ?? string.Empty,
        Message: c?["commit"]?["message"]?.GetValue<string>()?.Split('\n')[0],
        Author: c?["author"]?["login"]?.GetValue<string>() ?? c?["commit"]?["author"]?["name"]?.GetValue<string>(),
        Date: c?["commit"]?["author"]?["date"]?.GetValue<string>() is { } date ? DateTimeOffset.Parse(date) : null,
        Url: c?["html_url"]?.GetValue<string>());

    private static DeployResult Fail(SiteResponse r) => DeployResult.Fail(r.StatusCode, PortalResults.Title(r) ?? $"{r.StatusCode}");
    private static DeployResult<T> Fail<T>(SiteResponse r) => DeployResult<T>.Fail(r.StatusCode, PortalResults.Title(r) ?? $"{r.StatusCode}");

    // branch names can contain slashes (release/live); escape each part, keep the slashes.
    private static string EscapeRef(string gitRef)
        => string.Join('/', gitRef.Split('/').Select(Uri.EscapeDataString));

    private async Task<SiteResponse> SendAsync(HttpMethod method, string path, object? body, CancellationToken cancellationToken)
    {
        var client = _httpClientFactory.CreateClient(HttpClientName);
        using var request = new HttpRequestMessage(method, new Uri(new Uri("https://api.github.com"), path));
        request.Headers.Accept.ParseAdd("application/vnd.github+json");
        request.Headers.Add("X-GitHub-Api-Version", "2022-11-28");
        request.Headers.UserAgent.ParseAdd("usync-portal");

        var token = await GetTokenAsync(client);
        if (token is not null)
            request.Headers.Authorization = new AuthenticationHeaderValue("Bearer", token);

        if (body is not null)
            request.Content = JsonContent.Create(body);

        try
        {
            using var response = await client.SendAsync(request, cancellationToken);
            var content = await response.Content.ReadAsStringAsync(cancellationToken);
            if (!response.IsSuccessStatusCode)
            {
                _logger.LogWarning("GitHub {method} {path} returned {status}", method, path, (int)response.StatusCode);
                var message = TryMessage(content) ?? response.ReasonPhrase ?? "GitHub error";
                if (token is null)
                    message += " (no GitHub credentials configured)";
                return new SiteResponse((int)response.StatusCode, SiteClient.JsonError($"GitHub: {message}"));
            }
            return new SiteResponse((int)response.StatusCode, content);
        }
        catch (HttpRequestException ex)
        {
            return new SiteResponse(502, SiteClient.JsonError($"GitHub unreachable: {ex.Message}"));
        }
    }

    private static string? TryMessage(string content)
    {
        try { return JsonNode.Parse(content)?["message"]?.GetValue<string>(); }
        catch (JsonException) { return null; }
    }

    // --- auth ------------------------------------------------------------------

    private string? Setting(string name) => _configuration[$"Deploy:GitHub:{name}"];

    private bool HasAppSettings =>
        !string.IsNullOrEmpty(Setting("AppId"))
        && !string.IsNullOrEmpty(Setting("InstallationId"))
        && !string.IsNullOrEmpty(Setting("PrivateKey"));

    private async Task<string?> GetTokenAsync(HttpClient client)
    {
        if (!HasAppSettings) return Setting("Token") is { Length: > 0 } pat ? pat : null;

        await _tokenLock.WaitAsync();
        try
        {
            if (_appToken is { } cached && cached.Expires > DateTimeOffset.UtcNow.AddMinutes(5))
                return cached.Token;

            using var request = new HttpRequestMessage(HttpMethod.Post,
                $"https://api.github.com/app/installations/{Setting("InstallationId")}/access_tokens");
            request.Headers.Accept.ParseAdd("application/vnd.github+json");
            request.Headers.UserAgent.ParseAdd("usync-portal");
            request.Headers.Authorization = new AuthenticationHeaderValue("Bearer", CreateAppJwt());

            using var response = await client.SendAsync(request);
            if (!response.IsSuccessStatusCode)
            {
                _logger.LogWarning("GitHub App installation token request returned {status}", (int)response.StatusCode);
                return null;
            }

            var json = JsonNode.Parse(await response.Content.ReadAsStringAsync());
            var token = json?["token"]?.GetValue<string>();
            var expires = DateTimeOffset.Parse(json?["expires_at"]?.GetValue<string>() ?? DateTimeOffset.UtcNow.AddMinutes(50).ToString("o"));
            if (token is null) return null;

            _appToken = (token, expires);
            return token;
        }
        finally
        {
            _tokenLock.Release();
        }
    }

    /// <summary>
    ///  The short-lived RS256 JWT a GitHub App signs to ask for an installation token.
    /// </summary>
    private string CreateAppJwt()
    {
        var now = DateTimeOffset.UtcNow;
        var header = new { alg = "RS256", typ = "JWT" };
        var payload = new
        {
            iat = now.AddSeconds(-60).ToUnixTimeSeconds(),  // allow for clock drift
            exp = now.AddMinutes(9).ToUnixTimeSeconds(),    // GitHub's limit is 10 minutes
            iss = Setting("AppId"),
        };

        var unsigned = $"{Base64Url(JsonSerializer.SerializeToUtf8Bytes(header))}.{Base64Url(JsonSerializer.SerializeToUtf8Bytes(payload))}";

        using var rsa = RSA.Create();
        // env vars and app settings can't hold newlines easily, so accept "\n" escapes too.
        rsa.ImportFromPem(Setting("PrivateKey")!.Replace("\\n", "\n"));
        var signature = rsa.SignData(Encoding.ASCII.GetBytes(unsigned), HashAlgorithmName.SHA256, RSASignaturePadding.Pkcs1);

        return $"{unsigned}.{Base64Url(signature)}";
    }

    private static string Base64Url(byte[] bytes)
        => Convert.ToBase64String(bytes).TrimEnd('=').Replace('+', '-').Replace('/', '_');
}
