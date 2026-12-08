using System.Reflection;

using Microsoft.Extensions.DependencyModel;

namespace uSync.Portal.Components;

/// <summary>
///  Finds components in the app's own assembly and in every library it depends on that
///  references uSync.Portal.Core, so adding a component package is all it takes.
/// </summary>
/// <remarks>
///  Goes by the app's dependency list (the .deps.json), not by scanning the bin folder, so only
///  assemblies the app was built with are loaded.
/// </remarks>
public static class ComponentDiscovery
{
    private static readonly string CoreName = typeof(IPortalComponent).Assembly.GetName().Name!;

    public static IEnumerable<Type> FindComponentTypes(Assembly? entryAssembly = null)
    {
        var assemblies = new List<Assembly>();
        if ((entryAssembly ?? Assembly.GetEntryAssembly()) is { } entry) assemblies.Add(entry);

        foreach (var name in PortalLibraries(DependencyContext.Default?.RuntimeLibraries ?? []))
        {
            try { assemblies.Add(Assembly.Load(new AssemblyName(name))); }
            catch (Exception ex) when (ex is FileNotFoundException or BadImageFormatException or FileLoadException) { }
        }

        return assemblies
            .Distinct()
            .SelectMany(LoadableTypes)
            .Where(t => t is { IsClass: true, IsAbstract: false, IsPublic: true }
                && typeof(IPortalComponent).IsAssignableFrom(t)
                && t.GetConstructor(Type.EmptyTypes) is not null)
            .OrderBy(t => t.FullName, StringComparer.Ordinal);
    }

    /// <summary>
    ///  Libraries that reference the core, directly or through another portal library (a deploy
    ///  provider references uSync.Portal.Deploy, which references the core).
    /// </summary>
    private static HashSet<string> PortalLibraries(IReadOnlyList<RuntimeLibrary> libraries)
    {
        var portal = new HashSet<string>(StringComparer.OrdinalIgnoreCase) { CoreName };
        bool added;
        do
        {
            added = false;
            foreach (var library in libraries)
            {
                if (!portal.Contains(library.Name) && library.Dependencies.Any(d => portal.Contains(d.Name)))
                    added = portal.Add(library.Name);
            }
        } while (added);

        portal.Remove(CoreName);
        return portal;
    }

    private static IEnumerable<Type> LoadableTypes(Assembly assembly)
    {
        try { return assembly.GetExportedTypes(); }
        catch (ReflectionTypeLoadException ex) { return ex.Types.OfType<Type>(); }
    }
}
