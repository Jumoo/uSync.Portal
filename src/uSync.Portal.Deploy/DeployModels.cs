namespace uSync.Portal.Deploy;

/// <summary>A provider's answer: a value, or a status code and a message people can read.</summary>
public record DeployResult(int StatusCode, string? Error = null)
{
    public bool IsSuccess => StatusCode is >= 200 and < 300;

    public static DeployResult Ok() => new(200);
    public static DeployResult Fail(int statusCode, string error) => new(statusCode, error);
}

/// <inheritdoc cref="DeployResult"/>
public record DeployResult<T>(int StatusCode, T? Value, string? Error = null) : DeployResult(StatusCode, Error)
{
    public static DeployResult<T> Ok(T value) => new(200, value);
    public static new DeployResult<T> Fail(int statusCode, string error) => new(statusCode, default, error);
}

/// <summary>One commit, as the Deploy tab shows it.</summary>
/// <param name="Message">the first line only</param>
/// <param name="Url">the commit on the provider's site</param>
public record CommitInfo(string Sha, string? Message, string? Author, DateTimeOffset? Date, string? Url);

/// <summary>Two commits compared. See <see cref="IDeployProvider.CompareAsync"/>.</summary>
/// <param name="Status">identical, behind, ahead or diverged, from the base's side</param>
/// <param name="BehindBy">commits in head that base lacks</param>
/// <param name="AheadBy">commits in base that head lacks</param>
/// <param name="Commits">newest first, at most ten: what a deploy or promote brings in</param>
/// <param name="Url">the comparison on the provider's site</param>
public record CompareInfo(string Status, int BehindBy, int AheadBy, IReadOnlyList<CommitInfo> Commits, string? Url);

/// <summary>One deploy run.</summary>
/// <param name="Status">queued, in_progress or completed</param>
/// <param name="Conclusion">once completed: success, failure, cancelled or skipped</param>
/// <param name="Sha">the short sha it built</param>
public record DeployRun(string Id, string? Title, string Status, string? Conclusion, string? Actor, string? Sha, DateTimeOffset CreatedAt, string? Url)
{
    /// <summary>For a run that has been queued a while: why it hasn't started, if the provider can tell.</summary>
    public string? Waiting { get; init; }
}
