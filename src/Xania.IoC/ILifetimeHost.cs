using System;

namespace Xania.IoC
{
    /// <summary>Host-only capabilities, kept separate from activation resolvers.</summary>
    public interface ILifetimeHost
    {
        IApplicationLifetime CreateApplication();
    }

    public interface IApplicationLifetime : IDisposable
    {
        IScopeLifetime CreateScope();

        Owned<T> ResolveOwned<T>(ServiceRegistry layer, ServiceKey<T, Transient> key);
    }

    /// <summary>Owns scoped instances across the registration layers used for resolution.</summary>
    /// <remarks>The host must serialize calls to this lifetime and its application and nested scopes.</remarks>
    public interface IScopeLifetime : IDisposable
    {
        IScopeLifetime CreateScope();

        T Resolve<T>(ServiceRegistry layer, ServiceKey<T, Scoped> key);

        T Resolve<T>(ServiceRegistry layer, ServiceKey<T, Singleton> key);

        Owned<T> ResolveOwned<T>(ServiceRegistry layer, ServiceKey<T, Transient> key);
    }
}
