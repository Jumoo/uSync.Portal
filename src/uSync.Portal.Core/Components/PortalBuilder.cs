namespace uSync.Portal.Components;

/// <summary>Chooses the portal's components. Passed to <c>AddUSyncPortal</c>.</summary>
public class PortalBuilder
{
    private readonly List<IPortalComponent> _added = [];
    private readonly HashSet<Type> _removed = [];

    /// <summary>Find components automatically (the default). See <see cref="ComponentDiscovery"/>.</summary>
    public bool Discover { get; set; } = true;

    /// <summary>Add a component by hand, for one discovery doesn't see or when discovery is off.</summary>
    public PortalBuilder AddComponent<T>() where T : IPortalComponent, new() => AddComponent(new T());

    public PortalBuilder AddComponent(IPortalComponent component)
    {
        _added.Add(component);
        return this;
    }

    /// <summary>Leave out a component discovery would find.</summary>
    public PortalBuilder RemoveComponent<T>() where T : IPortalComponent
    {
        _removed.Add(typeof(T));
        return this;
    }

    internal IReadOnlyList<IPortalComponent> Build()
    {
        var components = new List<IPortalComponent>(_added);
        if (Discover)
        {
            foreach (var type in ComponentDiscovery.FindComponentTypes())
            {
                if (components.Any(c => c.GetType() == type)) continue;
                components.Add((IPortalComponent)Activator.CreateInstance(type)!);
            }
        }
        return components.Where(c => !_removed.Contains(c.GetType())).ToList();
    }
}

/// <summary>The components the portal is running with.</summary>
public class PortalComponents(IReadOnlyList<IPortalComponent> all)
{
    public IReadOnlyList<IPortalComponent> All { get; } = all;
}
