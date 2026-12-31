namespace Xania.IoC
{
    /// <summary>Creates independent application lifetimes without modifying registration layers.</summary>
    public sealed class LifetimeHost : ILifetimeHost
    {
        public ApplicationLifetime CreateApplication() => new ApplicationLifetime();

        IApplicationLifetime ILifetimeHost.CreateApplication() => CreateApplication();
    }
}
