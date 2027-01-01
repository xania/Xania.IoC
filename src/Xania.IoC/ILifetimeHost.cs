using System.Threading.Tasks;
using System;

namespace Xania.IoC
{
    /// <summary>Host-only capabilities, kept separate from activation resolvers.</summary>
    public interface ILifetimeHost
    {
        IApplicationLifetime CreateApplication();
    }

    public interface IApplicationLifetime : IDisposable, IAsyncDisposable
    {
        IScopeLifetime CreateScope();

        ValueTask<Owned<T>> ResolveOwned<T>(ServiceRegistry layer, ServiceKey<T, Transient> key);
    }

    /// <summary>Owns scoped instances across the registration layers used for resolution.</summary>
    /// <remarks>The host must serialize calls to this lifetime and its application and nested scopes through completion of each await.</remarks>
    public interface IScopeLifetime : IDisposable, IAsyncDisposable
    {
        IScopeLifetime CreateScope();

        ValueTask<T> Resolve<T>(ServiceRegistry layer, ServiceKey<T, Scoped> key);

        ValueTask<T> Resolve<T>(ServiceRegistry layer, ServiceKey<T, Singleton> key);

        ValueTask<Owned<T>> ResolveOwned<T>(ServiceRegistry layer, ServiceKey<T, Transient> key);
    }
}
