using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.Logging.Abstractions;

using uSync.Portal.Activity;

namespace uSync.Portal.Core.Tests;

public sealed class ActivityLogTests : IDisposable
{
    private readonly string _root = Directory.CreateTempSubdirectory("portal-activity-").FullName;

    public void Dispose() => Directory.Delete(_root, recursive: true);

    private ActivityLog Log(long maxBytes = ActivityLog.MaxBytes, string? folder = null)
        => new(folder ?? _root, NullLogger<ActivityLog>.Instance, maxBytes);

    private static ActivityEntry Entry(string site, string action, int minute = 0)
        => new(new DateTimeOffset(2026, 12, 14, 15, minute, 0, TimeSpan.Zero), "Sam", "github", site, action);

    [Fact]
    public void Newest_comes_first_and_filters_by_site()
    {
        var log = Log();
        log.Add(Entry("live", "deploy", 1));
        log.Add(Entry("stage", "deploy", 2));
        log.Add(Entry("live", "promote", 3));

        Assert.Equal(["promote", "deploy", "deploy"], log.Recent().Select(e => e.Action));
        Assert.Equal(["promote", "deploy"], log.Recent("LIVE").Select(e => e.Action));
        Assert.Single(log.Recent(take: 1));
    }

    [Fact]
    public void History_survives_a_restart()
    {
        var first = Log();
        first.Add(Entry("live", "deploy", 1));
        first.Add(Entry("live", "cancel deploy run 42", 2));

        var second = Log();

        Assert.Equal([Entry("live", "cancel deploy run 42", 2), Entry("live", "deploy", 1)], second.Recent());
    }

    [Fact]
    public void A_full_file_rolls_over_and_both_are_read_back()
    {
        var log = Log(maxBytes: 200);
        for (var i = 0; i < 6; i++) log.Add(Entry("live", $"action {i}", i));

        Assert.True(File.Exists(Path.Combine(_root, ActivityLog.PreviousFileName)));
        Assert.True(new FileInfo(Path.Combine(_root, ActivityLog.FileName)).Length < 400);

        // the newest are all there after a restart; the oldest may have gone with an older file.
        var reloaded = Log(maxBytes: 200).Recent().Select(e => e.Action).ToList();
        Assert.Equal("action 5", reloaded[0]);
        Assert.Equal(reloaded.OrderByDescending(a => a), reloaded);
    }

    [Fact]
    public void A_damaged_line_is_skipped()
    {
        File.WriteAllText(Path.Combine(_root, ActivityLog.FileName),
            """{"at":"2026-12-14T15:01:00+00:00","user":"Sam","provider":"github","site":"live","action":"deploy"}""" + "\n" +
            """{"at":"2026-12-14T15:02:00+00:00","user":"Sam","prov""" + "\n");

        Assert.Equal(["deploy"], Log().Recent().Select(e => e.Action));
    }

    [Fact]
    public void An_unwritable_folder_keeps_the_history_in_memory()
    {
        // a file where the folder should be: creating the folder fails.
        var blocked = Path.Combine(_root, "blocked");
        File.WriteAllText(blocked, "not a folder");
        var log = Log(folder: blocked);

        log.Add(Entry("live", "deploy"));

        Assert.Single(log.Recent());
    }

    [Theory]
    [InlineData(null, "App_Data")]
    [InlineData("/data", "/data")]
    [InlineData("history", "history")]
    public void Data_folder_is_DataPath_or_App_Data(string? setting, string expected)
    {
        var config = new ConfigurationBuilder()
            .AddInMemoryCollection(new Dictionary<string, string?> { [PortalDataFolder.DataPathKey] = setting })
            .Build();

        Assert.Equal(Path.GetFullPath(expected, _root), PortalDataFolder.From(config, _root).Path);
    }
}
