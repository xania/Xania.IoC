using System;
using System.Collections.Generic;

namespace Xania.IoC
{
    /// <summary>An immutable hierarchy of factory registrations keyed by service key identity.</summary>
    public sealed class ServiceRegistry
    {
        private readonly ServiceKey key;
        private readonly object factory;
        private readonly IReadOnlyList<ServiceKey> dependencies;

        private ServiceRegistry() { }

        private ServiceRegistry(ServiceRegistry parent, ServiceKey key, object factory,
            IReadOnlyList<ServiceKey> dependencies)
        {
            Parent = parent;
            this.key = key;
            this.factory = factory;
            this.dependencies = dependencies;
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

            return new ServiceRegistry(this, factory.Key, factory, factory.Dependencies);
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

            return new ServiceRegistry(this, key, factory, factory.Dependencies);
        }

        /// <summary>
        /// Validates effective registrations from newest to oldest without activating factories.
        /// Each effective factory's declared dependencies are visited once, in argument order.
        /// </summary>
        /// <returns>Dependency diagnostics, or an empty list for a valid registry.</returns>
        public IReadOnlyList<DependencyDiagnostic> Validate()
        {
            var registrations = CollectRegistrationChains();
            var diagnostics = new List<DependencyDiagnostic>();
            var completed = new HashSet<ServiceKey>();
            for (var layer = this; layer.key != null; layer = layer.Parent)
                diagnostics.AddRange(ValidateFrom(layer.key, registrations, completed));

            return new DiagnosticSnapshot<DependencyDiagnostic>(diagnostics);
        }

        private Dictionary<ServiceKey, List<ServiceRegistry>> CollectRegistrationChains()
        {
            var registrations = new Dictionary<ServiceKey, List<ServiceRegistry>>();
            for (var layer = this; layer.key != null; layer = layer.Parent)
            {
                if (!registrations.TryGetValue(layer.key, out var chain))
                {
                    chain = new List<ServiceRegistry>();
                    registrations.Add(layer.key, chain);
                }

                chain.Add(layer);
            }

            return registrations;
        }

        private static IEnumerable<DependencyDiagnostic> ValidateFrom(ServiceKey root,
            Dictionary<ServiceKey, List<ServiceRegistry>> registrations,
            HashSet<ServiceKey> completed)
        {
            if (completed.Contains(root))
                yield break;

            var pending = new Stack<(ServiceKey Key, bool Leaving)>();
            var active = new HashSet<ServiceKey>();
            var path = new List<DependencyPathEntry>();
            pending.Push((root, false));
            while (pending.Count != 0)
            {
                var (current, leaving) = pending.Pop();
                if (leaving)
                {
                    path.RemoveAt(path.Count - 1);
                    active.Remove(current);
                    completed.Add(current);
                    continue;
                }

                if (completed.Contains(current))
                    continue;

                if (!registrations.TryGetValue(current, out var chain))
                {
                    yield return new DependencyDiagnostic(DependencyDiagnosticKind.MissingDependency,
                        path, new DependencyPathEntry(current, Array.Empty<ServiceRegistry>()));
                    continue;
                }

                var entry = new DependencyPathEntry(current, chain);
                if (!active.Add(current))
                {
                    yield return new DependencyDiagnostic(DependencyDiagnosticKind.Cycle, path, entry);
                    continue;
                }

                path.Add(entry);
                pending.Push((current, true));
                var declared = chain[0].dependencies;
                for (var index = declared.Count - 1; index >= 0; index--)
                    pending.Push((declared[index], false));
            }
        }

        /// <summary>Looks up the nearest factory for the key without activating it.</summary>
        public bool TryGetFactory<T, TLifetime>(ServiceKey<T, TLifetime> key, out ServiceFactory<T, TLifetime> factory)
            where TLifetime : Transient
        {
            return FindRegistration(key, out factory) != null;
        }

        internal ServiceRegistry FindRegistration<T, TLifetime>(ServiceKey<T, TLifetime> key,
            out ServiceFactory<T, TLifetime> factory) where TLifetime : Transient
        {
            if (key == null) throw new ArgumentNullException(nameof(key));
            for (var layer = this; layer != null; layer = layer.Parent)
            {
                if (ReferenceEquals(layer.key, key))
                {
                    factory = (ServiceFactory<T, TLifetime>)layer.factory;
                    return layer;
                }
            }

            factory = null;
            return null;
        }
    }
}
