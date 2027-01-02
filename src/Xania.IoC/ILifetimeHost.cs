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
    /// <remarks>
    /// Use each scope serially through completion of each await. Independent scopes created by
    /// <see cref="ApplicationLifetime"/> can run concurrently. Dispose the application after its scopes finish.
    /// </remarks>
    public interface IScopeLifetime : IDisposable, IAsyncDisposable
    {
        IScopeLifetime CreateScope();

        ValueTask<T> Resolve<T>(ServiceRegistry layer, ServiceKey<T, Scoped> key);

        ValueTask<T> Resolve<T>(ServiceRegistry layer, ServiceKey<T, Singleton> key);

        ValueTask<Owned<T>> ResolveOwned<T>(ServiceRegistry layer, ServiceKey<T, Transient> key);
    }
}
