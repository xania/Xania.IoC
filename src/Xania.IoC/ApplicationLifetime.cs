using System;
using System.Collections.Generic;
using System.Linq;
using System.Threading.Tasks;

namespace Xania.IoC
{
    /// <summary>Owns the singleton instances activated through its registration layers.</summary>
    public sealed class ApplicationLifetime : IApplicationLifetime
    {
        private readonly object activationGate = new object();
        private readonly Dictionary<ServiceRegistry, ActivationAttempt> attempts =
            new Dictionary<ServiceRegistry, ActivationAttempt>();
        // Completed attempts keep these instances alive until disposal takes ownership of them.
        private readonly List<WeakReference<object>> disposables = new List<WeakReference<object>>();
        private bool disposed;

        internal ApplicationLifetime() { }

        /// <summary>Resolves a singleton using the nearest registration visible from the layer.</summary>
        public ValueTask<T> Resolve<T>(ServiceRegistry layer, ServiceKey<T, Singleton> key) => ResolveSingleton(layer, key);

        /// <summary>Activates the selected singleton and its dependencies before first use.</summary>
        public async ValueTask Initialize<T>(ServiceRegistry layer, ServiceKey<T, Singleton> key) =>
            await ResolveSingleton(layer, key).ConfigureAwait(false);

        public ValueTask<Owned<T>> ResolveOwned<T>(ServiceRegistry layer, ServiceKey<T, Transient> key) =>
            ResolveOwned(layer, key, null);

        private async ValueTask<Owned<T>> ResolveOwned<T>(ServiceRegistry layer, ServiceKey<T, Transient> key, ScopeLifetime scope)
        {
            lock (activationGate)
                ThrowIfDisposed();
            if (layer == null) throw new ArgumentNullException(nameof(layer));

            var disposables = new List<object>();
            var resolver = new TransientResolver(this, scope, layer, disposables);
            try
            {
                return new Owned<T>(await resolver.Resolve(key).ConfigureAwait(false), disposables);
            }
            catch (Exception activationError)
            {
                try
                {
                    await OwnedResources.DisposeAsync(disposables).ConfigureAwait(false);
                }
                catch (AggregateException disposalError)
                {
                    throw new AggregateException(activationError, disposalError).Flatten();
                }
                throw;
            }
        }

        private ValueTask<T> ResolveSingleton<T, TLifetime>(ServiceRegistry layer, ServiceKey<T, TLifetime> key,
            ActivationPath ancestry = null)
            where TLifetime : Transient
        {
            if (layer == null) throw new ArgumentNullException(nameof(layer));

            ServiceRegistry registration;
            ServiceFactory<T, TLifetime> factory;
            ActivationAttempt attempt;
            bool ownsAttempt;
            lock (activationGate)
            {
                ThrowIfDisposed();
                registration = layer.FindRegistration(key, out factory);
                if (registration == null)
                    throw new InvalidOperationException($"No singleton registration was found for {key.ServiceType}.");

                ownsAttempt = !attempts.TryGetValue(registration, out attempt);
                if (ownsAttempt)
                {
                    attempt = new ActivationAttempt();
                    attempts.Add(registration, attempt);
                }
                else if (!attempt.Completion.Task.IsCompleted && ancestry != null && ancestry.Contains(registration, key.ServiceType))
                {
                    throw new InvalidOperationException($"A circular singleton dependency was found for {key.ServiceType}.");
                }
            }

            var completion = attempt.Completion.Task;
            if (!ownsAttempt)
                return completion.Status == TaskStatus.RanToCompletion
                    ? new ValueTask<T>((T)completion.Result)
                    : AwaitAttempt<T>(completion);

            return ActivateSingleton(factory, registration, attempt, new ActivationPath(registration, key.ServiceType, ancestry));
        }

        private static async ValueTask<T> AwaitAttempt<T>(Task<object> completion) =>
            (T)await completion.ConfigureAwait(false);

        private async ValueTask<T> ActivateSingleton<T, TLifetime>(ServiceFactory<T, TLifetime> factory,
            ServiceRegistry registration, ActivationAttempt attempt, ActivationPath ancestry)
            where TLifetime : Transient
        {
            try
            {
                var instance = await factory.Activate(new SingletonResolver<TLifetime>(this, registration, ancestry))
                    .ConfigureAwait(false);
                object completedInstance = instance;
                lock (activationGate)
                {
                    if (OwnedResources.IsDisposable(completedInstance) &&
                        !disposables.Exists(reference => reference.TryGetTarget(out var value) && ReferenceEquals(value, completedInstance)))
                        disposables.Add(new WeakReference<object>(completedInstance));
                    attempt.Completion.SetResult(completedInstance);
                }
                return instance;
            }
            catch (Exception error)
            {
                lock (activationGate)
                {
                    attempt.Completion.SetException(error);
                    // The activating caller can be the only consumer of a failed attempt.
                    _ = attempt.Completion.Task.Exception;
                    attempts.Remove(registration);
                }
                throw;
            }
        }

        public IScopeLifetime CreateScope()
        {
            lock (activationGate)
            {
                ThrowIfDisposed();
                return new ScopeLifetime(this);
            }
        }

        public void Dispose()
        {
            var resources = ClaimResources(synchronous: true);
            if (resources != null) OwnedResources.Dispose(resources);
        }

        public ValueTask DisposeAsync()
        {
            var resources = ClaimResources(synchronous: false);
            return resources == null ? default : OwnedResources.DisposeAsync(resources);
        }

        private List<object> ClaimResources(bool synchronous)
        {
            lock (activationGate)
            {
                if (disposed) return null;
                foreach (var attempt in attempts.Values)
                {
                    if (!attempt.Completion.Task.IsCompleted)
                        throw new InvalidOperationException("The application cannot be disposed during singleton activation.");
                }

                var resources = new List<object>();
                foreach (var reference in disposables)
                {
                    if (reference.TryGetTarget(out var resource))
                        resources.Add(resource);
                }

                if (synchronous) OwnedResources.RequireSynchronous(resources);
                disposed = true;
                // Retain weak identities for transient activations that overlap disposal.
                attempts.Clear();
                return resources;
            }
        }

        private void ThrowIfDisposed()
        {
            if (disposed) throw new ObjectDisposedException(nameof(ApplicationLifetime));
        }

        private sealed class ActivationAttempt
        {
            public TaskCompletionSource<object> Completion { get; } =
                new TaskCompletionSource<object>(TaskCreationOptions.RunContinuationsAsynchronously);
        }

        private bool OwnsDisposable(object instance)
        {
            var owned = OwnsDisposable(instance, out var applicationDisposed);
            if (applicationDisposed)
                throw new ObjectDisposedException(nameof(ApplicationLifetime));
            return owned;
        }

        private bool OwnsDisposable(object instance, out bool applicationDisposed)
        {
            lock (activationGate)
            {
                // A factory that overlaps disposal still needs to recognize borrowed aliases.
                applicationDisposed = disposed;
                return disposables.Exists(reference => reference.TryGetTarget(out var value) && ReferenceEquals(value, instance));
            }
        }

        private sealed class SingletonResolver<TLifetime> : IResolver<TLifetime> where TLifetime : Transient
        {
            private readonly ApplicationLifetime application;
            private readonly ServiceRegistry layer;

            private readonly ActivationPath ancestry;

            public SingletonResolver(ApplicationLifetime application, ServiceRegistry layer, ActivationPath ancestry)
            {
                this.application = application;
                this.layer = layer;
                this.ancestry = ancestry;
            }

            public ValueTask<T> Resolve<T, TDependencyLifetime>(ServiceKey<T, TDependencyLifetime> key) where TDependencyLifetime : TLifetime =>
                application.ResolveSingleton(layer, key, ancestry);
        }

        private sealed class ActivationPath
        {
            private readonly ServiceRegistry registration;
            private readonly Type serviceType;
            private readonly ActivationPath parent;

            public ActivationPath(ServiceRegistry registration, Type serviceType, ActivationPath parent)
            {
                this.registration = registration;
                this.serviceType = serviceType;
                this.parent = parent;
            }

            public bool Contains(ServiceRegistry candidate, Type type)
            {
                for (var entry = this; entry != null; entry = entry.parent)
                    if (entry.registration == candidate && entry.serviceType == type) return true;
                return false;
            }

            public IEnumerable<ServiceRegistry> Registrations()
            {
                for (var entry = this; entry != null; entry = entry.parent)
                    yield return entry.registration;
            }
        }

        private sealed class TransientResolver : IResolver<Transient>
        {
            private readonly ApplicationLifetime application;
            private readonly ScopeLifetime scope;
            private readonly ServiceRegistry layer;
            private readonly List<object> disposables;
            private readonly ActivationPath ancestry;

            public TransientResolver(ApplicationLifetime application, ScopeLifetime scope, ServiceRegistry layer,
                List<object> disposables, ActivationPath ancestry = null)
            {
                this.application = application;
                this.scope = scope;
                this.layer = layer;
                this.disposables = disposables;
                this.ancestry = ancestry;
            }

            public ValueTask<T> Resolve<T, TLifetime>(ServiceKey<T, TLifetime> key) where TLifetime : Transient
            {
                if (typeof(TLifetime) == typeof(Singleton))
                    return application.ResolveSingleton(layer, key);

                if (typeof(TLifetime) == typeof(Scoped))
                {
                    if (scope == null)
                        throw new InvalidOperationException("Resolving a scoped dependency requires an active scope.");
                    return scope.Resolve(layer, (ServiceKey<T, Scoped>)(object)key);
                }

                return ActivateTransient(key);
            }

            private async ValueTask<T> ActivateTransient<T, TLifetime>(ServiceKey<T, TLifetime> key)
                where TLifetime : Transient
            {
                var registration = layer.FindRegistration(key);
                if (registration == null)
                    throw new InvalidOperationException($"No transient registration was found for {key.ServiceType}.");
                var resultType = Nullable.GetUnderlyingType(typeof(T)) ?? typeof(T);
                if (resultType.IsValueType && (typeof(IDisposable).IsAssignableFrom(resultType) ||
                    typeof(IAsyncDisposable).IsAssignableFrom(resultType)))
                    throw new InvalidOperationException("Disposable transient results must be reference types.");
                if (ancestry != null && ancestry.Contains(registration, key.ServiceType))
                    throw new InvalidOperationException($"A circular transient dependency was found for {key.ServiceType}.");

                var path = new ActivationPath(registration, key.ServiceType, ancestry);
                registration.GuardOpenGenericExpansion(key.ServiceType, path.Registrations());
                // Lifetime dispatch establishes the exact transient type of the invariant key.
                var factory = (ServiceFactory<T, Transient>)(object)registration.GetFactory(key);
                var resolver = new TransientResolver(application, scope, layer, disposables, path);
                var instance = await factory.Activate(resolver).ConfigureAwait(false);
                object resource = instance;
                if (OwnedResources.IsDisposable(resource))
                {
                    // Boxing a copied value cannot establish who owns the underlying resource.
                    if (resource.GetType().IsValueType)
                        throw new InvalidOperationException("Disposable transient results must be reference types.");

                    if (!application.OwnsDisposable(resource, out var applicationDisposed) &&
                        (scope == null || !scope.OwnsDisposable(resource)) &&
                        !disposables.Exists(value => ReferenceEquals(value, resource)))
                        disposables.Add(resource);
                    if (applicationDisposed)
                        throw new ObjectDisposedException(nameof(ApplicationLifetime));
                }
                else
                {
                    // Even a non-disposable wrapper may borrow an already disposed singleton.
                    lock (application.activationGate)
                        application.ThrowIfDisposed();
                }
                return instance;
            }
        }

        private sealed class ScopeLifetime : IScopeLifetime
        {
            private readonly ApplicationLifetime application;
            private readonly Dictionary<(ServiceRegistry Registration, ServiceRegistry Layer, Type ServiceType), object> instances =
                new Dictionary<(ServiceRegistry Registration, ServiceRegistry Layer, Type ServiceType), object>();
            private readonly HashSet<(ServiceRegistry Registration, ServiceRegistry Layer, Type ServiceType)> activating =
                new HashSet<(ServiceRegistry Registration, ServiceRegistry Layer, Type ServiceType)>();
            private readonly List<object> disposables = new List<object>();
            private bool disposed;

            public ScopeLifetime(ApplicationLifetime application) => this.application = application;

            public IScopeLifetime CreateScope()
            {
                ThrowIfDisposed();
                return application.CreateScope();
            }

            public ValueTask<T> Resolve<T>(ServiceRegistry layer, ServiceKey<T, Scoped> key) => ResolveScoped(layer, key);

            public ValueTask<T> Resolve<T>(ServiceRegistry layer, ServiceKey<T, Singleton> key)
            {
                ThrowIfDisposed();
                return application.Resolve(layer, key);
            }

            public ValueTask<Owned<T>> ResolveOwned<T>(ServiceRegistry layer, ServiceKey<T, Transient> key)
            {
                ThrowIfDisposed();
                return application.ResolveOwned(layer, key, this);
            }

            private async ValueTask<T> ResolveScoped<T, TLifetime>(ServiceRegistry layer, ServiceKey<T, TLifetime> key)
                where TLifetime : Scoped
            {
                ThrowIfDisposed();
                application.ThrowIfDisposed();
                if (layer == null) throw new ArgumentNullException(nameof(layer));

                var registration = layer.FindRegistration(key);
                if (registration == null)
                    throw new InvalidOperationException($"No scoped registration was found for {key.ServiceType}.");

                var identity = (registration, layer, key.ServiceType);
                if (instances.TryGetValue(identity, out var cached))
                    return (T)cached;
                if (!activating.Add(identity))
                    throw new InvalidOperationException($"A circular scoped dependency was found for {key.ServiceType}.");

                try
                {
                    registration.GuardOpenGenericExpansion(key.ServiceType, activating.Select(value => value.Registration));
                    object instance = await registration.GetFactory(key).Activate(new ScopeResolver<TLifetime>(this, layer))
                        .ConfigureAwait(false);
                    instances.Add(identity, instance);
                    if (OwnedResources.IsDisposable(instance) &&
                        !application.OwnsDisposable(instance) &&
                        !disposables.Exists(value => ReferenceEquals(value, instance)))
                        disposables.Add(instance);
                    return (T)instance;
                }
                finally
                {
                    activating.Remove(identity);
                }
            }

            public void Dispose()
            {
                var resources = ClaimResources(synchronous: true);
                if (resources != null) OwnedResources.Dispose(resources);
            }

            public ValueTask DisposeAsync()
            {
                var resources = ClaimResources(synchronous: false);
                return resources == null ? default : OwnedResources.DisposeAsync(resources);
            }

            private List<object> ClaimResources(bool synchronous)
            {
                if (disposed) return null;
                if (activating.Count != 0)
                    throw new InvalidOperationException("The scope cannot be disposed during scoped activation.");
                if (synchronous) OwnedResources.RequireSynchronous(disposables);

                var resources = new List<object>(disposables);
                disposed = true;
                instances.Clear();
                disposables.Clear();
                return resources;
            }

            private void ThrowIfDisposed()
            {
                if (disposed) throw new ObjectDisposedException(nameof(ScopeLifetime));
            }

            public bool OwnsDisposable(object instance) =>
                disposables.Exists(value => ReferenceEquals(value, instance));

            private sealed class ScopeResolver<TLifetime> : IResolver<TLifetime> where TLifetime : Scoped
            {
                private readonly ScopeLifetime scope;
                private readonly ServiceRegistry layer;

                public ScopeResolver(ScopeLifetime scope, ServiceRegistry layer)
                {
                    this.scope = scope;
                    this.layer = layer;
                }

                public ValueTask<T> Resolve<T, TDependencyLifetime>(ServiceKey<T, TDependencyLifetime> key)
                    where TDependencyLifetime : TLifetime =>
                    typeof(TDependencyLifetime) == typeof(Singleton)
                        ? scope.application.ResolveSingleton(layer, key)
                        : scope.ResolveScoped(layer, key);
            }
        }
    }
}
