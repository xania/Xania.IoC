using System;
using System.Collections.Generic;

namespace Xania.IoC
{
    public sealed class ServiceFactory<T, TLifetime> where TLifetime : Transient
    {
        private readonly Func<IResolver<TLifetime>, T> activate;

        internal ServiceFactory(ServiceKey<T, TLifetime> key, Func<IResolver<TLifetime>, T> activate,
            params ServiceKey[] dependencies)
        {
            Key = key;
            this.activate = activate;
            Dependencies = Array.AsReadOnly((ServiceKey[])dependencies.Clone());
        }

        public ServiceKey<T, TLifetime> Key { get; }

        /// <summary>Declared dependency keys in factory argument order, without activation.</summary>
        public IReadOnlyList<ServiceKey> Dependencies { get; }

        public T Activate(IResolver<TLifetime> resolver) => activate(resolver);
    }
}
