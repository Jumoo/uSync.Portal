using System.Text.Json;

namespace uSync.Portal.Activity;

/// <summary>One thing someone did to a site from the portal.</summary>
/// <param name="Action">what <c>SiteActions.Audit</c> was told: "deploy jumoo/site deploy.yml@main (github)"</param>
public record ActivityEntry(DateTimeOffset At, string? User, string? Provider, string Site, string Action);

/// <summary>
///  The portal's activity history: every audited action (deploys, promotes, cancels, uSync and
///  IIS changes), for the Activity page. Kept as JSON lines in <c>activity.jsonl</c> in the
///  data folder, so it survives restarts with no database, and the newest
///  <see cref="MemoryCount"/> in memory for reading.
/// </summary>
/// <remarks>
///  When the file passes <see cref="MaxBytes"/> it becomes <c>activity.1.jsonl</c> (replacing
///  any older one) and a new file starts, so the history on disk stays between one and two
///  times that size. If the folder can't be written, the entries are still kept in memory and
///  the problem is logged once.
/// </remarks>
public class ActivityLog
{
    public const string FileName = "activity.jsonl";
    public const string PreviousFileName = "activity.1.jsonl";
    public const int MemoryCount = 1000;
    public const long MaxBytes = 5 * 1024 * 1024;

    private static readonly JsonSerializerOptions Json = new(JsonSerializerDefaults.Web);

    private readonly Lock _lock = new();
    private readonly LinkedList<ActivityEntry> _recent = new();
    private readonly ILogger<ActivityLog> _logger;
    private readonly long _maxBytes;
    private bool _writeFailed;

    public ActivityLog(PortalDataFolder folder, ILogger<ActivityLog> logger) : this(folder.Path, logger, MaxBytes) { }

    internal ActivityLog(string folder, ILogger<ActivityLog> logger, long maxBytes)
    {
        Folder = folder;
        _logger = logger;
        _maxBytes = maxBytes;
        Load();
    }

    /// <summary>Where activity.jsonl lives.</summary>
    public string Folder { get; }

    private string FilePath => Path.Combine(Folder, FileName);
    private string PreviousPath => Path.Combine(Folder, PreviousFileName);

    public void Add(ActivityEntry entry)
    {
        lock (_lock)
        {
            _recent.AddFirst(entry);
            if (_recent.Count > MemoryCount) _recent.RemoveLast();
            Write(entry);
        }
    }

    /// <summary>The newest entries first, for one site or all of them.</summary>
    public IReadOnlyList<ActivityEntry> Recent(string? site = null, int take = 200)
    {
        lock (_lock)
        {
            return _recent
                .Where(e => site is null || string.Equals(e.Site, site, StringComparison.OrdinalIgnoreCase))
                .Take(Math.Clamp(take, 1, MemoryCount))
                .ToList();
        }
    }

    private void Write(ActivityEntry entry)
    {
        try
        {
            Directory.CreateDirectory(Folder);
            if (File.Exists(FilePath) && new FileInfo(FilePath).Length >= _maxBytes)
                File.Move(FilePath, PreviousPath, overwrite: true);
            File.AppendAllText(FilePath, JsonSerializer.Serialize(entry, Json) + "\n");
            _writeFailed = false;
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            // keep going in memory; say so once, not on every action.
            if (!_writeFailed)
                _logger.LogWarning(ex, "Can't write the activity history to {path}: it's kept in memory until the portal restarts. Set Portal:DataPath to a folder the portal can write.", FilePath);
            _writeFailed = true;
        }
    }

    /// <summary>The newest entries from disk, so the Activity page has history after a restart.</summary>
    private void Load()
    {
        var lines = new List<string>();
        try
        {
            foreach (var path in new[] { PreviousPath, FilePath })
            {
                if (File.Exists(path)) lines.AddRange(File.ReadLines(path));
            }
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            _logger.LogWarning(ex, "Can't read the activity history in {folder}", Folder);
            return;
        }

        // oldest first in the files; newest first in memory.
        foreach (var line in lines.TakeLast(MemoryCount * 2).Reverse())
        {
            if (_recent.Count >= MemoryCount) break;
            if (string.IsNullOrWhiteSpace(line)) continue;
            try
            {
                if (JsonSerializer.Deserialize<ActivityEntry>(line, Json) is { Site: not null, Action: not null } entry)
                    _recent.AddLast(entry);
            }
            catch (JsonException)
            {
                // a line cut short by a crash: skip it.
            }
        }
    }
}

/// <summary>
///  The folder the portal keeps its own data in (the activity history): Portal:DataPath, or
///  App_Data in the app's folder. The container image sets it to its /data volume.
/// </summary>
public class PortalDataFolder(string path)
{
    public const string DataPathKey = "Portal:DataPath";

    public string Path { get; } = path;

    public static PortalDataFolder From(IConfiguration configuration, string contentRoot)
        => new(System.IO.Path.GetFullPath(configuration[DataPathKey] is { Length: > 0 } configured ? configured : "App_Data", contentRoot));
}
