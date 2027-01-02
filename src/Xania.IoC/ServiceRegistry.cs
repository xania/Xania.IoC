using System;
using System.Collections.Generic;
using System.Linq;

namespace Xania.IoC
{
    /// <summary>An immutable hierarchy of factory registrations keyed by service key identity.</summary>
    public sealed class ServiceRegistry
    {
        private readonly object key;
        private readonly object factory;
        private readonly IReadOnlyList<ServiceKey> dependencies;

        private ServiceRegistry() { }

        private ServiceRegistry(ServiceRegistry parent, object key, object factory,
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
            RequireStandaloneKey(factory.Key);
            if (FindRegistration(factory.Key) != null)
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
            RequireStandaloneKey(key);
            if (FindRegistration(key) == null)
                throw new InvalidOperationException("The service key must be registered before it can be overridden.");

            return new ServiceRegistry(this, key, factory, factory.Dependencies);
        }

        /// <summary>Registers a template that takes the service's generic arguments in the same order.</summary>
        public ServiceRegistry Register(OpenGenericKey<Scoped> key, Type template) => RegisterOpen(key, template);

        public ServiceRegistry Register(OpenGenericKey<Transient> key, Type template) => RegisterOpen(key, template);

        private ServiceRegistry RegisterOpen<TLifetime>(OpenGenericKey<TLifetime> key, Type template)
            where TLifetime : Transient
        {
            CheckTemplate(key, template);
            if (FindLayer(key) != null)
                throw new InvalidOperationException("The open generic key is already registered. Use Override to replace its template.");
            return new ServiceRegistry(this, key, template, null);
        }

        /// <summary>Replaces an open generic template in a child layer.</summary>
        public ServiceRegistry Override(OpenGenericKey<Scoped> key, Type template) => OverrideOpen(key, template);

        public ServiceRegistry Override(OpenGenericKey<Transient> key, Type template) => OverrideOpen(key, template);

        private ServiceRegistry OverrideOpen<TLifetime>(OpenGenericKey<TLifetime> key, Type template)
            where TLifetime : Transient
        {
            CheckTemplate(key, template);
            if (FindLayer(key) == null)
                throw new InvalidOperationException("The open generic key must be registered before it can be overridden.");
            return new ServiceRegistry(this, key, template, null);
        }

        private static void CheckTemplate<TLifetime>(OpenGenericKey<TLifetime> key, Type template)
            where TLifetime : Transient
        {
            if (key == null) throw new ArgumentNullException(nameof(key));
            if (template == null) throw new ArgumentNullException(nameof(template));
            if (typeof(TLifetime) == typeof(Singleton))
                throw new ArgumentException("Open generic registrations cannot be singletons. Register an explicitly closed singleton instead.", nameof(key));
            if (!template.IsGenericTypeDefinition || !template.IsClass || template.IsAbstract ||
                template.GetGenericArguments().Length != key.ServiceDefinition.GetGenericArguments().Length ||
                template.GetConstructor(Type.EmptyTypes) == null)
                throw new ArgumentException(
                    $"Specify a concrete open generic class with a public parameterless constructor and the same arity as {key.ServiceDefinition}.",
                    nameof(template));
        }

        private static void RequireStandaloneKey(ServiceKey key)
        {
            if (key.LookupType != null)
                throw new ArgumentException("A type lookup key cannot be used to register a factory.", nameof(key));
            if (!ReferenceEquals(key.Identity, key))
                throw new ArgumentException("Register or override the open generic template using its family key.", nameof(key));
        }

        /// <summary>Inspects a by-type or collection request without activating factories.</summary>
        public ServiceResolution Inspect(ServiceKey lookup)
        {
            if (lookup == null) throw new ArgumentNullException(nameof(lookup));
            if (lookup.LookupType == null)
                throw new ArgumentException("Specify a by-type or collection key.", nameof(lookup));

            var requestedType = lookup.LookupType;
            var visible = new HashSet<object>();
            var matches = new List<ServiceCandidate>();
            for (var layer = this; layer.key != null; layer = layer.Parent)
            {
                if (!visible.Add(layer.key))
                    continue;

                var candidates = layer.CompatibleKeys(lookup)
                    .Select(candidate => new ServiceCandidate(layer, candidate)).ToArray();
                if (lookup.IsCollection)
                {
                    matches.AddRange(candidates);
                    continue;
                }

                var exact = candidates.FirstOrDefault(candidate => candidate.ServiceType == requestedType);
                if (exact != null)
                    return new ServiceResolution(requestedType, ServiceResolutionKind.Resolved, new[] { exact });
                if (matches.Count == 0)
                    matches.AddRange(candidates);
            }

            if (lookup.IsCollection)
                return new ServiceResolution(requestedType, ServiceResolutionKind.Resolved, matches);
            if (matches.Count == 0)
                return new ServiceResolution(requestedType, ServiceResolutionKind.NotFound, matches);

            var best = matches.Where(candidate => !matches.Any(other =>
                candidate.ServiceType.IsAssignableFrom(other.ServiceType) &&
                !other.ServiceType.IsAssignableFrom(candidate.ServiceType))).ToArray();
            return new ServiceResolution(requestedType, best.Length == 1
                ? ServiceResolutionKind.Resolved : ServiceResolutionKind.Ambiguous, best);
        }

        private IEnumerable<ServiceKey> CompatibleKeys(ServiceKey lookup)
        {
            if (key is ServiceKey closed)
            {
                if (lookup.LifetimeType.IsAssignableFrom(closed.LifetimeType) &&
                    lookup.LookupType.IsAssignableFrom(closed.ServiceType))
                    yield return closed;
            }
            else if (key is IOpenGenericKey open && lookup.LifetimeType.IsAssignableFrom(open.LifetimeType))
            {
                foreach (var candidate in open.CompatibleKeys(lookup.LookupType, (Type)factory))
                    yield return candidate;
            }
        }

        /// <summary>
        /// Validates effective registrations from newest to oldest without activating factories.
        /// Each visible registration is visited once, in argument order. Singleton dependencies use their defining layer.
        /// Open templates are inspected at the closed types reached through declared dependencies.
        /// </summary>
        /// <returns>Dependency diagnostics, or an empty list for a valid registry.</returns>
        /// <exception cref="InvalidOperationException">A reachable open template cannot be closed.</exception>
        public IReadOnlyList<DependencyDiagnostic> Validate()
        {
            var (registrations, positions) = CollectRegistrationChains();
            var diagnostics = new List<DependencyDiagnostic>();
            var completed = new HashSet<(ServiceRegistry Registration, Type ServiceType)>();
            for (var layer = this; layer.key != null; layer = layer.Parent)
                if (layer.key is ServiceKey closedKey)
                    diagnostics.AddRange(ValidateFrom(closedKey, registrations, positions, completed));

            return new DiagnosticSnapshot<DependencyDiagnostic>(diagnostics);
        }

        internal bool HasSingletonCycle(ServiceKey root)
        {
            var (registrations, positions) = CollectRegistrationChains();
            var completed = new HashSet<(ServiceRegistry Registration, Type ServiceType)>();
            return ValidateFrom(root, registrations, positions, completed)
                .Any(diagnostic => diagnostic.Kind == DependencyDiagnosticKind.Cycle);
        }

        private (Dictionary<object, List<ServiceRegistry>> Chains, Dictionary<ServiceRegistry, int> Positions)
            CollectRegistrationChains()
        {
            var registrations = new Dictionary<object, List<ServiceRegistry>>();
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
            Dictionary<object, List<ServiceRegistry>> registrations,
            Dictionary<ServiceRegistry, int> positions)
        {
            if (!registrations.TryGetValue(key.Identity, out var chain))
                return (null, 0);
            var index = 0;
            while (index < chain.Count && positions[chain[index]] < visibleFrom)
                index++;
            return (chain, index);
        }

        private IEnumerable<DependencyDiagnostic> ValidateFrom(ServiceKey root,
            Dictionary<object, List<ServiceRegistry>> registrations,
            Dictionary<ServiceRegistry, int> positions,
            HashSet<(ServiceRegistry Registration, Type ServiceType)> completed)
        {
            var pending = new Stack<(ServiceKey Key, ServiceRegistry VisibleFrom, bool Leaving)>();
            var active = new HashSet<(ServiceRegistry Registration, Type ServiceType)>();
            var path = new List<DependencyPathEntry>();
            pending.Push((root, this, false));
            while (pending.Count != 0)
            {
                var (current, visibleFrom, leaving) = pending.Pop();
                if (leaving)
                {
                    var finished = (path[path.Count - 1].RegistrationChain[0], current.ServiceType);
                    path.RemoveAt(path.Count - 1);
                    active.Remove(finished);
                    completed.Add(finished);
                    continue;
                }

                if (current.LookupType != null)
                {
                    var selection = visibleFrom.Inspect(current);
                    if (selection.Kind != ServiceResolutionKind.Resolved)
                    {
                        var kind = selection.Kind == ServiceResolutionKind.Ambiguous
                            ? DependencyDiagnosticKind.AmbiguousDependency
                            : DependencyDiagnosticKind.MissingDependency;
                        var endpoint = new DependencyPathEntry(current, Array.Empty<ServiceRegistry>());
                        yield return new DependencyDiagnostic(kind, path, endpoint, selection);
                    }
                    else
                    {
                        for (var index = selection.Candidates.Count - 1; index >= 0; index--)
                            pending.Push((selection.Candidates[index].Key, visibleFrom, false));
                    }
                    continue;
                }

                var (chain, firstVisible) = FindVisibleChain(current, positions[visibleFrom], registrations, positions);
                if (chain == null || firstVisible == chain.Count)
                {
                    var missing = new DependencyPathEntry(current, Array.Empty<ServiceRegistry>());
                    yield return new DependencyDiagnostic(DependencyDiagnosticKind.MissingDependency, path, missing);
                    continue;
                }

                var registration = chain[firstVisible];
                var identity = (registration, current.ServiceType);
                if (completed.Contains(identity))
                    continue;
                var entry = new DependencyPathEntry(current,
                    firstVisible == 0 ? chain : chain.GetRange(firstVisible, chain.Count - firstVisible));
                if (!active.Add(identity))
                {
                    yield return new DependencyDiagnostic(DependencyDiagnosticKind.Cycle, path, entry);
                    continue;
                }

                registration.GuardOpenGenericExpansion(current.ServiceType, active.Select(value => value.Registration));
                path.Add(entry);
                pending.Push((current, visibleFrom, true));
                // ApplicationLifetime resolves a singleton's dependencies from its
                // defining registration, not from the newest requesting layer.
                var dependencyVisibility = current.LifetimeType == typeof(Singleton)
                    ? registration : visibleFrom;
                var declared = registration.dependencies ?? current.CloseFactory((Type)registration.factory).Dependencies;
                for (var index = declared.Count - 1; index >= 0; index--)
                    pending.Push((declared[index], dependencyVisibility, false));
            }
        }
        // Templates can recursively close ever larger types without repeating an
        // exact service identity. Bound that expansion before creating the next
        // factory, in validation and activation alike. No singleton/cache changes.
        internal void GuardOpenGenericExpansion(Type serviceType, IEnumerable<ServiceRegistry> active)
        {
            if (!(factory is Type template))
                return;

            const int maximumActiveClosures = 32;
            const int maximumTypeNodes = 256;
            var openDepth = 0;
            foreach (var registration in active)
                if (registration.factory is Type && ++openDepth > maximumActiveClosures)
                    throw new InvalidOperationException(
                        $"Open generic dependency expansion exceeded {maximumActiveClosures} active closures for template {template}. Check its declared dependencies.");

            // Bound structural growth too: Node<Pair<T,T>> can double the
            // constructed type's size at each step even on a short path.
            var types = new Stack<Type>();
            types.Push(serviceType);
            var nodes = 0;
            while (types.Count != 0)
            {
                if (++nodes > maximumTypeNodes)
                    throw new InvalidOperationException(
                        $"Open generic dependency expansion exceeded {maximumTypeNodes} type nodes for template {template}. Check its declared dependencies.");
                var type = types.Pop();
                if (type.HasElementType)
                    types.Push(type.GetElementType());
                else if (type.IsGenericType)
                    foreach (var argument in type.GetGenericArguments())
                        types.Push(argument);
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
            var registration = FindRegistration(key);
            factory = registration?.GetFactory(key);
            return registration;
        }

        internal ServiceRegistry FindRegistration(ServiceKey key)
        {
            if (key == null) throw new ArgumentNullException(nameof(key));
            return FindLayer(key.Identity);
        }

        internal ServiceFactory<T, TLifetime> GetFactory<T, TLifetime>(ServiceKey<T, TLifetime> key)
            where TLifetime : Transient =>
            factory is Type template
                ? (ServiceFactory<T, TLifetime>)key.CloseFactory(template)
                : (ServiceFactory<T, TLifetime>)factory;

        private ServiceRegistry FindLayer(object identity)
        {
            for (var layer = this; layer != null; layer = layer.Parent)
                if (ReferenceEquals(layer.key, identity))
                    return layer;
            return null;
        }
    }
}
