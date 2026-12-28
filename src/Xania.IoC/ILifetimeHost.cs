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
    }

    public interface IScopeLifetime : IDisposable { }
}
