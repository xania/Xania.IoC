using System;

namespace Xania.IoC
{
    /// <summary>An immutable hierarchy of factory registrations keyed by service key identity.</summary>
    public sealed class ServiceRegistry
    {
        private readonly ServiceKey key;
        private readonly object factory;

        private ServiceRegistry() { }

        private ServiceRegistry(ServiceRegistry parent, ServiceKey key, object factory)
        {
            Parent = parent;
            this.key = key;
            this.factory = factory;
        }

        public static ServiceRegistry Empty { get; } = new ServiceRegistry();

        /// <summary>The preceding layer, or null for the empty registry.</summary>
        public ServiceRegistry Parent { get; }

        /// <summary>Adds a factory for a key absent from the hierarchy.</summary>
        public ServiceRegistry Register<T, TLifetime>(ServiceFactory<T, TLifetime> factory)
            where TLifetime : Transient
        {
            if (factory == null) throw new ArgumentNullException(nameof(factory));
            if (TryGetFactory(factory.Key, out _))
                throw new InvalidOperationException("The service key is already registered. Use Override to replace its factory.");

            return new ServiceRegistry(this, factory.Key, factory);
        }

        /// <summary>Replaces an existing key's factory in a new child layer.</summary>
        public ServiceRegistry Override<T, TLifetime>(ServiceKey<T, TLifetime> key, ServiceFactory<T, TLifetime> factory)
            where TLifetime : Transient
        {
            if (key == null) throw new ArgumentNullException(nameof(key));
            if (factory == null) throw new ArgumentNullException(nameof(factory));
            if (!ReferenceEquals(key, factory.Key))
                throw new ArgumentException("The replacement factory must be bound to the specified key.", nameof(factory));
            if (!TryGetFactory(key, out _))
                throw new InvalidOperationException("The service key must be registered before it can be overridden.");

            return new ServiceRegistry(this, key, factory);
        }

        /// <summary>Looks up the nearest factory for the key without activating it.</summary>
        public bool TryGetFactory<T, TLifetime>(ServiceKey<T, TLifetime> key, out ServiceFactory<T, TLifetime> factory)
            where TLifetime : Transient
        {
            if (key == null) throw new ArgumentNullException(nameof(key));

            for (var layer = this; layer != null; layer = layer.Parent)
            {
                if (ReferenceEquals(layer.key, key))
                {
                    factory = (ServiceFactory<T, TLifetime>)layer.factory;
                    return true;
                }
            }

            factory = null;
            return false;
        }
    }
}
