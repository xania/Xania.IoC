using System;

namespace Xania.IoC
{
    /// <summary>Read-only metadata for a service key, not a resolution capability.</summary>
    public abstract class ServiceKey
    {
        internal ServiceKey(Type serviceType, Type lifetimeType)
        {
            ServiceType = serviceType;
            LifetimeType = lifetimeType;
        }

        public Type ServiceType { get; }
        public Type LifetimeType { get; }
    }

    /// <summary>Identifies one service by reference, even among services of the same type and lifetime.</summary>
    public sealed class ServiceKey<T, TLifetime> : ServiceKey where TLifetime : Transient
    {
        public ServiceKey() : base(typeof(T), typeof(TLifetime)) { }

        public ServiceFactory<T, TLifetime> Bind(Func<T> factory)
        {
            if (factory == null) throw new ArgumentNullException(nameof(factory));

            return new ServiceFactory<T, TLifetime>(this, _ => factory());
        }

        public ServiceFactory<T, TLifetime> Bind<TDependency, TDependencyLifetime>(
            ServiceKey<TDependency, TDependencyLifetime> dependency, Func<TDependency, T> factory)
            where TDependencyLifetime : TLifetime
        {
            if (dependency == null) throw new ArgumentNullException(nameof(dependency));
            if (factory == null) throw new ArgumentNullException(nameof(factory));

            return new ServiceFactory<T, TLifetime>(this, resolver => factory(resolver.Resolve(dependency)), dependency);
        }

        public ServiceFactory<T, TLifetime> Bind<TFirst, TFirstLifetime, TSecond, TSecondLifetime>(
            ServiceKey<TFirst, TFirstLifetime> first, ServiceKey<TSecond, TSecondLifetime> second,
            Func<TFirst, TSecond, T> factory)
            where TFirstLifetime : TLifetime
            where TSecondLifetime : TLifetime
        {
            if (first == null) throw new ArgumentNullException(nameof(first));
            if (second == null) throw new ArgumentNullException(nameof(second));
            if (factory == null) throw new ArgumentNullException(nameof(factory));

            return new ServiceFactory<T, TLifetime>(this,
                resolver => factory(resolver.Resolve(first), resolver.Resolve(second)), first, second);
        }
    }
}
