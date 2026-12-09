using System.Reflection;
using System.Reflection.Emit;

using uSync.Portal.Agent;

namespace uSync.Portal.Agent.Tests;

public sealed class DeploymentInfoTests : IDisposable
{
    private readonly string _root = Directory.CreateTempSubdirectory("portal-agent-").FullName;

    public void Dispose() => Directory.Delete(_root, recursive: true);

    [Fact]
    public void File_wins_over_the_build_stamp()
    {
        File.WriteAllText(Path.Combine(_root, DeploymentInfo.FileName), """{ "commit": "fromfile", "deployedAt": "2026-12-09T10:00:00Z" }""");

        var info = DeploymentInfo.Read(_root, Stamped(("commit", "fromstamp")), "Production");

        Assert.Equal("fromfile", (string?)info["commit"]);
        Assert.Equal("deploy", (string?)info["source"]);
        Assert.Equal("Production", (string?)info["environment"]);
    }

    [Fact]
    public void Build_stamp_is_read_without_its_prefix()
    {
        var assembly = Stamped(("commit", "abc123"), ("branch", "release/live"), ("runUrl", "https://example/runs/1"), ("other", ""));

        var info = DeploymentInfo.Read(_root, assembly, null);

        Assert.Equal("abc123", (string?)info["commit"]);
        Assert.Equal("release/live", (string?)info["branch"]);
        Assert.Equal("https://example/runs/1", (string?)info["runUrl"]);
        Assert.Equal("deploy", (string?)info["source"]);
        Assert.False(info.ContainsKey("other"));
    }

    [Fact]
    public void Stamp_without_a_commit_falls_back_to_the_informational_version()
    {
        var assembly = Stamped([("branch", "main")], informationalVersion: "1.0.0+deadbeef");

        var info = DeploymentInfo.Read(_root, assembly, null);

        Assert.Equal("deadbeef", (string?)info["commit"]);
        Assert.Equal("build", (string?)info["source"]);
    }

    [Fact]
    public void Broken_file_is_ignored()
    {
        File.WriteAllText(Path.Combine(_root, DeploymentInfo.FileName), "{ not json");

        var info = DeploymentInfo.Read(_root, Stamped(("commit", "abc123")), null);

        Assert.Equal("abc123", (string?)info["commit"]);
    }

    [Fact]
    public void Nothing_known_gives_a_null_commit()
    {
        var info = DeploymentInfo.Read(_root, Stamped([], informationalVersion: "1.0.0"), null);

        Assert.Null(info["commit"]);
        Assert.Equal("build", (string?)info["source"]);
    }

    private static Assembly Stamped(params (string Key, string Value)[] stamp) => Stamped(stamp, null);

    private static Assembly Stamped((string Key, string Value)[] stamp, string? informationalVersion)
    {
        var builder = AssemblyBuilder.DefineDynamicAssembly(new AssemblyName($"Stamped{Guid.NewGuid():N}"), AssemblyBuilderAccess.Run);
        var metadata = typeof(AssemblyMetadataAttribute).GetConstructor([typeof(string), typeof(string)])!;
        foreach (var (key, value) in stamp)
            builder.SetCustomAttribute(new CustomAttributeBuilder(metadata, [DeploymentInfo.MetadataPrefix + key, value]));
        if (informationalVersion is not null)
            builder.SetCustomAttribute(new CustomAttributeBuilder(
                typeof(AssemblyInformationalVersionAttribute).GetConstructor([typeof(string)])!, [informationalVersion]));
        return builder;
    }
}
