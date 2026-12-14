using Microsoft.AspNetCore.DataProtection;
using Microsoft.Extensions.Configuration.EnvironmentVariables;
using Microsoft.Extensions.Configuration.Json;
using Microsoft.Extensions.FileProviders;

namespace uSync.Portal.Hosting;

/// <summary>
///  Where the portal keeps the files that belong to one install rather than to the app: its
///  config (sites.json and an optional appsettings.json) and its sign-in keys. By default the
///  config is in the app's folder and the keys are wherever ASP.NET Core puts them. The
///  ready-made container image points both at volumes, so an upgrade replaces the app and
///  keeps them.
/// </summary>
internal static class PortalStorage
{
    public const string ConfigPathKey = "Portal:ConfigPath";
    public const string KeysPathKey = "Portal:KeysPath";

    public const string SitesFile = "sites.json";
    public const string SettingsFile = "appsettings.json";

    /// <summary>
    ///  Adds sites.json, from <see cref="ConfigPathKey"/>'s folder when it's set or the app's
    ///  folder when not. With a config folder, its appsettings.json (optional) goes in below the
    ///  environment variables and command line, so they still win, as they do over the app's
    ///  own appsettings.json.
    /// </summary>
    public static void AddConfigFiles(IConfigurationBuilder configuration, IConfiguration current, string contentRoot)
    {
        var configPath = current[ConfigPathKey];
        if (string.IsNullOrWhiteSpace(configPath))
        {
            configuration.AddJsonFile(SitesFile, optional: false, reloadOnChange: true);
            return;
        }

        var folder = Path.GetFullPath(configPath, contentRoot);
        if (!Directory.Exists(folder))
            throw new InvalidOperationException(
                $"{ConfigPathKey} is '{configPath}', but there's no folder at {folder}. It should hold sites.json.");

        var files = new PhysicalFileProvider(folder);
        var settings = new JsonConfigurationSource { FileProvider = files, Path = SettingsFile, Optional = true, ReloadOnChange = true };
        configuration.Sources.Insert(OverridesIndex(configuration.Sources), settings);
        configuration.AddJsonFile(files, SitesFile, optional: false, reloadOnChange: true);
    }

    /// <summary>Keeps the sign-in keys in <see cref="KeysPathKey"/>'s folder, when it's set.</summary>
    public static void AddKeys(IServiceCollection services, IConfiguration configuration, string contentRoot)
    {
        var keysPath = configuration[KeysPathKey];
        if (string.IsNullOrWhiteSpace(keysPath))
            return;

        services.AddDataProtection()
            .PersistKeysToFileSystem(new DirectoryInfo(Path.GetFullPath(keysPath, contentRoot)));
    }

    /// <summary>
    ///  Refuses to start when the config, keys or data folder is the web root or inside it: the
    ///  static files there are served without sign-in, so sites.json, an appsettings.json with
    ///  secrets in it, or the sign-in keys (which can forge a session) would be anyone's.
    /// </summary>
    public static void CheckNotServed(IConfiguration configuration, string contentRoot, string webRoot)
    {
        foreach (var key in new[] { ConfigPathKey, KeysPathKey, Activity.PortalDataFolder.DataPathKey })
        {
            if (configuration[key] is not { Length: > 0 } value) continue;
            var folder = Path.GetFullPath(value, contentRoot);
            if (IsInside(folder, webRoot))
                throw new InvalidOperationException(
                    $"{key} is '{value}', which is inside the web root ({webRoot}). Files there are served to anyone without signing in: use a folder outside it.");
        }
    }

    /// <summary>The folder is <paramref name="root"/> or below it.</summary>
    internal static bool IsInside(string folder, string root)
    {
        var relative = Path.GetRelativePath(Path.GetFullPath(root), Path.GetFullPath(folder));
        return relative == "." || (!Path.IsPathRooted(relative) && relative != ".." && !relative.StartsWith(".." + Path.DirectorySeparatorChar)
            && !relative.StartsWith(".." + Path.AltDirectorySeparatorChar));
    }

    /// <summary>
    ///  Where the settings that override appsettings.json start: the unprefixed environment
    ///  variables (the DOTNET_ and ASPNETCORE_ ones are host settings, added first).
    /// </summary>
    private static int OverridesIndex(IList<IConfigurationSource> sources)
    {
        for (var i = 0; i < sources.Count; i++)
        {
            if (sources[i] is EnvironmentVariablesConfigurationSource { Prefix: null or "" })
                return i;
        }
        return sources.Count;
    }
}
