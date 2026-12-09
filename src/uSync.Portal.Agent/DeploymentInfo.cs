using System.Reflection;
using System.Text.Json;
using System.Text.Json.Nodes;

namespace uSync.Portal.Agent;

/// <summary>
///  What a site is running, as the portal reads it (its <c>deploymentInfo</c> endpoint).
///  The portal needs <c>commit</c>; the rest is shown when it's there.
/// </summary>
/// <remarks>
///  Three sources, first found wins:
///  <list type="number">
///   <item><c>deploy-info.json</c> in the content root, written by a deploy (<c>source: "deploy"</c>).
///   Optional: for a pipeline that builds once and deploys the same build to several servers,
///   where only the deploy knows the run and time.</item>
///   <item>The build stamp: <c>[AssemblyMetadata("uSyncPortal:...")]</c> that the package's build
///   file adds on GitHub Actions or Azure Pipelines (<c>source: "deploy"</c>).</item>
///   <item>The commit the .NET SDK puts in the informational version (<c>1.0.0+sha</c>), for a
///   local build (<c>source: "build"</c>).</item>
///  </list>
/// </remarks>
public static class DeploymentInfo
{
    public const string FileName = "deploy-info.json";
    public const string MetadataPrefix = "uSyncPortal:";

    /// <param name="contentRoot">the site's content root, where a deploy puts deploy-info.json.</param>
    /// <param name="assembly">the site's own assembly, where the build stamp is.</param>
    /// <param name="environmentName">the hosting environment, added to every answer.</param>
    public static JsonObject Read(string contentRoot, Assembly? assembly, string? environmentName)
    {
        var info = FromFile(Path.Combine(contentRoot, FileName))
            ?? FromStamp(assembly)
            ?? FromInformationalVersion(assembly);

        if (environmentName is not null && !info.ContainsKey("environment"))
            info["environment"] = environmentName;
        return info;
    }

    /// <summary>The site's own assembly: the host's application name, else the entry assembly.</summary>
    public static Assembly? SiteAssembly(string? applicationName)
    {
        if (!string.IsNullOrEmpty(applicationName))
        {
            try { return Assembly.Load(new AssemblyName(applicationName)); }
            catch (Exception ex) when (ex is FileNotFoundException or FileLoadException or BadImageFormatException) { }
        }
        return Assembly.GetEntryAssembly();
    }

    internal static JsonObject? FromFile(string path)
    {
        if (!File.Exists(path)) return null;
        try
        {
            if (JsonNode.Parse(File.ReadAllText(path)) is not JsonObject info) return null;
            info["source"] = "deploy";
            return info;
        }
        catch (Exception ex) when (ex is JsonException or IOException or UnauthorizedAccessException)
        {
            return null;
        }
    }

    internal static JsonObject? FromStamp(Assembly? assembly)
    {
        if (assembly is null) return null;

        var info = new JsonObject();
        foreach (var attribute in assembly.GetCustomAttributes<AssemblyMetadataAttribute>())
        {
            if (attribute.Key.StartsWith(MetadataPrefix, StringComparison.Ordinal) && !string.IsNullOrEmpty(attribute.Value))
                info[attribute.Key[MetadataPrefix.Length..]] = attribute.Value;
        }
        if (!info.ContainsKey("commit")) return null;

        info["source"] = "deploy";
        return info;
    }

    internal static JsonObject FromInformationalVersion(Assembly? assembly)
    {
        var version = assembly?.GetCustomAttribute<AssemblyInformationalVersionAttribute>()?.InformationalVersion;
        var plus = version?.IndexOf('+') ?? -1;
        return new JsonObject
        {
            ["source"] = "build",
            ["commit"] = plus >= 0 ? version![(plus + 1)..] : null,
        };
    }
}
