using System;
using System.Collections.Generic;

namespace Xania.IoC
{
    /// <summary>Owns the singleton instances activated through its registration layers.</summary>
    /// <remarks>The host must serialize calls to this lifetime.</remarks>
    public sealed class ApplicationLifetime : IApplicationLifetime
    {
        private readonly Dictionary<ServiceRegistry, object> instances = new Dictionary<ServiceRegistry, object>();
        private readonly HashSet<ServiceRegistry> activating = new HashSet<ServiceRegistry>();
        private readonly List<IDisposable> disposables = new List<IDisposable>();
        private bool disposed;

        internal ApplicationLifetime() { }

        /// <summary>Resolves a singleton using the nearest registration visible from the layer.</summary>
        public T Resolve<T>(ServiceRegistry layer, ServiceKey<T, Singleton> key) => ResolveSingleton(layer, key);

        public Owned<T> ResolveOwned<T>(ServiceRegistry layer, ServiceKey<T, Transient> key) =>
            ResolveOwned(layer, key, null);

        private Owned<T> ResolveOwned<T>(ServiceRegistry layer, ServiceKey<T, Transient> key, ScopeLifetime scope)
        {
            ThrowIfDisposed();
            if (layer == null) throw new ArgumentNullException(nameof(layer));

            var disposables = new List<IDisposable>();
            var resolver = new TransientResolver(this, scope, layer, disposables);
            try
            {
                return new Owned<T>(resolver.Resolve(key), disposables);
            }
            catch (Exception activationError)
            {
                try
                {
                    Owned<T>.DisposeResources(disposables);
                }
                catch (AggregateException disposalError)
                {
                    throw new AggregateException(activationError, disposalError).Flatten();
                }
                throw;
            }
        }

        private T ResolveSingleton<T, TLifetime>(ServiceRegistry layer, ServiceKey<T, TLifetime> key)
            where TLifetime : Transient
        {
            ThrowIfDisposed();
            if (layer == null) throw new ArgumentNullException(nameof(layer));

            var registration = layer.FindRegistration(key, out var factory);
            if (registration == null)
                throw new InvalidOperationException($"No singleton registration was found for {key.ServiceType}.");

            if (instances.TryGetValue(registration, out var cached))
                return (T)cached;

            if (!activating.Add(registration))
                throw new InvalidOperationException($"A circular singleton dependency was found for {key.ServiceType}.");

            try
            {
                object instance = factory.Activate(new SingletonResolver<TLifetime>(this, registration));
                instances.Add(registration, instance);
                if (instance is IDisposable disposable && !disposables.Exists(value => ReferenceEquals(value, disposable)))
                    disposables.Add(disposable);
                return (T)instance;
            }
            finally
            {
                activating.Remove(registration);
            }
        }

        public IScopeLifetime CreateScope()
        {
            ThrowIfDisposed();
            return new ScopeLifetime(this);
        }

        public void Dispose()
        {
            if (disposed) return;
            if (activating.Count != 0)
                throw new InvalidOperationException("The application cannot be disposed during singleton activation.");

            disposed = true;
            instances.Clear();
            List<Exception> errors = null;
            for (var index = disposables.Count - 1; index >= 0; index--)
            {
                try
                {
                    disposables[index].Dispose();
                }
                catch (Exception error)
                {
                    if (errors == null) errors = new List<Exception>();
                    errors.Add(error);
                }
            }

            disposables.Clear();
            if (errors != null) throw new AggregateException(errors);
        }

        private void ThrowIfDisposed()
        {
            if (disposed) throw new ObjectDisposedException(nameof(ApplicationLifetime));
        }

        private bool OwnsDisposable(IDisposable instance) =>
            disposables.Exists(value => ReferenceEquals(value, instance));

        private sealed class SingletonResolver<TLifetime> : IResolver<TLifetime> where TLifetime : Transient
        {
            private readonly ApplicationLifetime application;
            private readonly ServiceRegistry layer;

            public SingletonResolver(ApplicationLifetime application, ServiceRegistry layer)
            {
                this.application = application;
                this.layer = layer;
            }

            public T Resolve<T, TDependencyLifetime>(ServiceKey<T, TDependencyLifetime> key) where TDependencyLifetime : TLifetime =>
                application.ResolveSingleton(layer, key);
        }

        private sealed class TransientResolver : IResolver<Transient>
        {
            private readonly ApplicationLifetime application;
            private readonly ScopeLifetime scope;
            private readonly ServiceRegistry layer;
            private readonly List<IDisposable> disposables;
            private readonly HashSet<ServiceRegistry> activating = new HashSet<ServiceRegistry>();

            public TransientResolver(ApplicationLifetime application, ScopeLifetime scope, ServiceRegistry layer,
                List<IDisposable> disposables)
            {
                this.application = application;
                this.scope = scope;
                this.layer = layer;
                this.disposables = disposables;
            }

            public T Resolve<T, TLifetime>(ServiceKey<T, TLifetime> key) where TLifetime : Transient
            {
                if (typeof(TLifetime) == typeof(Singleton))
                    return application.ResolveSingleton(layer, key);

                if (typeof(TLifetime) == typeof(Scoped))
                {
                    if (scope == null)
                        throw new InvalidOperationException("Resolving a scoped dependency requires an active scope.");
                    return scope.Resolve(layer, (ServiceKey<T, Scoped>)(object)key);
                }

                var registration = layer.FindRegistration(key, out var factory);
                if (registration == null)
                    throw new InvalidOperationException($"No transient registration was found for {key.ServiceType}.");
                if (!activating.Add(registration))
                    throw new InvalidOperationException($"A circular transient dependency was found for {key.ServiceType}.");

                try
                {
                    // Keys are invariant. The lifetime dispatch above establishes the exact transient type.
                    var transientFactory = (ServiceFactory<T, Transient>)(object)factory;
                    var instance = transientFactory.Activate(this);
                    if (instance is IDisposable disposable &&
                        !application.OwnsDisposable(disposable) &&
                        (scope == null || !scope.OwnsDisposable(disposable)) &&
                        !disposables.Exists(value => ReferenceEquals(value, disposable)))
                        disposables.Add(disposable);
                    return instance;
                }
                finally
                {
                    activating.Remove(registration);
                }
            }
        }

        private sealed class ScopeLifetime : IScopeLifetime
        {
            private readonly ApplicationLifetime application;
            private readonly Dictionary<(ServiceRegistry Registration, ServiceRegistry Layer), object> instances =
                new Dictionary<(ServiceRegistry Registration, ServiceRegistry Layer), object>();
            private readonly HashSet<(ServiceRegistry Registration, ServiceRegistry Layer)> activating =
                new HashSet<(ServiceRegistry Registration, ServiceRegistry Layer)>();
            private readonly List<IDisposable> disposables = new List<IDisposable>();
            private bool disposed;

            public ScopeLifetime(ApplicationLifetime application) => this.application = application;

            public IScopeLifetime CreateScope()
            {
                ThrowIfDisposed();
                return application.CreateScope();
            }

            public T Resolve<T>(ServiceRegistry layer, ServiceKey<T, Scoped> key) => ResolveScoped(layer, key);

            public T Resolve<T>(ServiceRegistry layer, ServiceKey<T, Singleton> key)
            {
                ThrowIfDisposed();
                return application.Resolve(layer, key);
            }

            public Owned<T> ResolveOwned<T>(ServiceRegistry layer, ServiceKey<T, Transient> key)
            {
                ThrowIfDisposed();
                return application.ResolveOwned(layer, key, this);
            }

            private T ResolveScoped<T, TLifetime>(ServiceRegistry layer, ServiceKey<T, TLifetime> key)
                where TLifetime : Scoped
            {
                ThrowIfDisposed();
                application.ThrowIfDisposed();
                if (layer == null) throw new ArgumentNullException(nameof(layer));

                var registration = layer.FindRegistration(key, out var factory);
                if (registration == null)
                    throw new InvalidOperationException($"No scoped registration was found for {key.ServiceType}.");

                var identity = (registration, layer);
                if (instances.TryGetValue(identity, out var cached))
                    return (T)cached;
                if (!activating.Add(identity))
                    throw new InvalidOperationException($"A circular scoped dependency was found for {key.ServiceType}.");

                try
                {
                    object instance = factory.Activate(new ScopeResolver<TLifetime>(this, layer));
                    instances.Add(identity, instance);
                    if (instance is IDisposable disposable &&
                        !application.OwnsDisposable(disposable) &&
                        !disposables.Exists(value => ReferenceEquals(value, disposable)))
                        disposables.Add(disposable);
                    return (T)instance;
                }
                finally
                {
                    activating.Remove(identity);
                }
            }

            public void Dispose()
            {
                if (disposed) return;
                if (activating.Count != 0)
                    throw new InvalidOperationException("The scope cannot be disposed during scoped activation.");
                disposed = true;
                instances.Clear();
                List<Exception> errors = null;
                for (var index = disposables.Count - 1; index >= 0; index--)
                {
                    try
                    {
                        disposables[index].Dispose();
                    }
                    catch (Exception error)
                    {
                        if (errors == null) errors = new List<Exception>();
                        errors.Add(error);
                    }
                }
                disposables.Clear();
                if (errors != null) throw new AggregateException(errors);
            }

            private void ThrowIfDisposed()
            {
                if (disposed) throw new ObjectDisposedException(nameof(ScopeLifetime));
            }

            public bool OwnsDisposable(IDisposable instance) =>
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

                public T Resolve<T, TDependencyLifetime>(ServiceKey<T, TDependencyLifetime> key)
                    where TDependencyLifetime : TLifetime =>
                    typeof(TDependencyLifetime) == typeof(Singleton)
                        ? scope.application.ResolveSingleton(layer, key)
                        : scope.ResolveScoped(layer, key);
            }
        }
    }
}
