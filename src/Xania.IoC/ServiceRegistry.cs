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
        /// Each visible registration is visited once, in argument order. Singleton dependencies use their defining layer.
        /// </summary>
        /// <returns>Dependency diagnostics, or an empty list for a valid registry.</returns>
        public IReadOnlyList<DependencyDiagnostic> Validate()
        {
            var (registrations, positions) = CollectRegistrationChains();
            var diagnostics = new List<DependencyDiagnostic>();
            var completed = new HashSet<ServiceRegistry>();
            for (var layer = this; layer.key != null; layer = layer.Parent)
                diagnostics.AddRange(ValidateFrom(layer.key, registrations, positions, completed));

            return new DiagnosticSnapshot<DependencyDiagnostic>(diagnostics);
        }

        private (Dictionary<ServiceKey, List<ServiceRegistry>> Chains, Dictionary<ServiceRegistry, int> Positions)
            CollectRegistrationChains()
        {
            var registrations = new Dictionary<ServiceKey, List<ServiceRegistry>>();
            var positions = new Dictionary<ServiceRegistry, int>();
            for (var layer = this; layer.key != null; layer = layer.Parent)
            {
                positions.Add(layer, positions.Count);
                if (!registrations.TryGetValue(layer.key, out var chain))
                {
                    chain = new List<ServiceRegistry>();
                    registrations.Add(layer.key, chain);
                }
                chain.Add(layer);
            }
            return (registrations, positions);
        }

        // Registration positions increase towards the root. A dependency can only
        // see registrations at or above the layer from which it resolves.
        private static (List<ServiceRegistry> Chain, int Index) FindVisibleChain(ServiceKey key, int visibleFrom,
            Dictionary<ServiceKey, List<ServiceRegistry>> registrations,
            Dictionary<ServiceRegistry, int> positions)
        {
            if (!registrations.TryGetValue(key, out var chain))
                return (null, 0);
            var index = 0;
            while (index < chain.Count && positions[chain[index]] < visibleFrom)
                index++;
            return (chain, index);
        }

        private static IEnumerable<DependencyDiagnostic> ValidateFrom(ServiceKey root,
            Dictionary<ServiceKey, List<ServiceRegistry>> registrations,
            Dictionary<ServiceRegistry, int> positions,
            HashSet<ServiceRegistry> completed)
        {
            var pending = new Stack<(ServiceKey Key, int VisibleFrom, bool Leaving)>();
            var active = new HashSet<ServiceRegistry>();
            var path = new List<DependencyPathEntry>();
            pending.Push((root, 0, false));
            while (pending.Count != 0)
            {
                var (current, visibleFrom, leaving) = pending.Pop();
                if (leaving)
                {
                    var finished = path[path.Count - 1].RegistrationChain[0];
                    path.RemoveAt(path.Count - 1);
                    active.Remove(finished);
                    completed.Add(finished);
                    continue;
                }

                var (chain, firstVisible) = FindVisibleChain(current, visibleFrom, registrations, positions);
                if (chain == null || firstVisible == chain.Count)
                {
                    var missing = new DependencyPathEntry(current, Array.Empty<ServiceRegistry>());
                    yield return new DependencyDiagnostic(DependencyDiagnosticKind.MissingDependency, path, missing);
                    continue;
                }

                var registration = chain[firstVisible];
                if (completed.Contains(registration))
                    continue;
                var entry = new DependencyPathEntry(current,
                    firstVisible == 0 ? chain : chain.GetRange(firstVisible, chain.Count - firstVisible));
                if (!active.Add(registration))
                {
                    yield return new DependencyDiagnostic(DependencyDiagnosticKind.Cycle, path, entry);
                    continue;
                }

                path.Add(entry);
                pending.Push((current, visibleFrom, true));
                // ApplicationLifetime resolves a singleton's dependencies from its
                // defining registration, not from the newest requesting layer.
                var dependencyVisibility = current.LifetimeType == typeof(Singleton)
                    ? positions[registration] : visibleFrom;
                var declared = registration.dependencies;
                for (var index = declared.Count - 1; index >= 0; index--)
                    pending.Push((declared[index], dependencyVisibility, false));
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
