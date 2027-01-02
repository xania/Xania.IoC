namespace Xania.IoC.AspNetCore;

/// <summary>Exposes the active branch registrations and middleware-owned scope to downstream request code.</summary>
/// <remarks>Use the scope serially and only within the downstream request pipeline.</remarks>
public sealed class XaniaRequestLifetime
{
    internal XaniaRequestLifetime(ServiceRegistry registrations, IScopeLifetime scope)
    {
        Registrations = registrations;
        Scope = scope;
    }

    public ServiceRegistry Registrations { get; }

    public IScopeLifetime Scope { get; }
}
