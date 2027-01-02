using System.Threading.Tasks;
using System;
using System.Collections.Generic;

namespace Xania.IoC
{
    internal interface IDeclaredFactory
    {
        IReadOnlyList<ServiceKey> Dependencies { get; }
    }

    public sealed class ServiceFactory<T, TLifetime> : IDeclaredFactory where TLifetime : Transient
    {
        private readonly Func<IResolver<TLifetime>, ValueTask<T>> activate;

        internal ServiceFactory(ServiceKey<T, TLifetime> key, Func<IResolver<TLifetime>, ValueTask<T>> activate,
            params ServiceKey[] dependencies)
        {
            Key = key;
            this.activate = activate;
            Dependencies = new DependencyKeys(dependencies);
        }

        public ServiceKey<T, TLifetime> Key { get; }

        /// <summary>Declared dependency keys in factory argument order, without activation.</summary>
        public IReadOnlyList<ServiceKey> Dependencies { get; }

        // The public view exposes only read operations. Unlike
        // ReadOnlyCollection, it does not expose ICollection.SyncRoot.
        private sealed class DependencyKeys : IReadOnlyList<ServiceKey>
        {
            private readonly ServiceKey[] values;

            public DependencyKeys(ServiceKey[] dependencies) =>
                values = (ServiceKey[])dependencies.Clone();

            public int Count => values.Length;
            public ServiceKey this[int index] => values[index];

            public IEnumerator<ServiceKey> GetEnumerator()
            {
                foreach (var value in values)
                    yield return value;
            }

            System.Collections.IEnumerator System.Collections.IEnumerable.GetEnumerator() => GetEnumerator();
        }

        public ValueTask<T> Activate(IResolver<TLifetime> resolver) => activate(resolver);
    }
}
