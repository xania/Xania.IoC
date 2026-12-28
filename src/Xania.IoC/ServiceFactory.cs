using System;

namespace Xania.IoC
{
    public sealed class ServiceFactory<T, TLifetime> where TLifetime : Transient
    {
        private readonly Func<IResolver<TLifetime>, T> activate;

        internal ServiceFactory(ServiceKey<T, TLifetime> key, Func<IResolver<TLifetime>, T> activate)
        {
            Key = key;
            this.activate = activate;
        }

        public ServiceKey<T, TLifetime> Key { get; }

        public T Activate(IResolver<TLifetime> resolver) => activate(resolver);
    }
}
