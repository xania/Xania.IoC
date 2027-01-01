using System;
using System.Collections.Generic;
using System.Linq;
using System.Threading;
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
        private readonly List<WeakReference<IDisposable>> disposables = new List<WeakReference<IDisposable>>();
        private bool disposed;

        internal ApplicationLifetime() { }

        /// <summary>Resolves a singleton using the nearest registration visible from the layer.</summary>
        public T Resolve<T>(ServiceRegistry layer, ServiceKey<T, Singleton> key) => ResolveSingleton(layer, key);

        /// <summary>Activates the selected singleton and its dependencies before first use.</summary>
        public void Initialize<T>(ServiceRegistry layer, ServiceKey<T, Singleton> key) => ResolveSingleton(layer, key);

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
            where TLifetime : Transient => (T)ResolveSingletonInstance(layer, key);

        private object ResolveSingletonInstance<T, TLifetime>(ServiceRegistry layer, ServiceKey<T, TLifetime> key)
            where TLifetime : Transient
        {
            if (layer == null) throw new ArgumentNullException(nameof(layer));
            if (key?.Project != null)
            {
                lock (activationGate)
                    ThrowIfDisposed();
                return ResolveLookup(layer, key, new TransientResolver(this, null, layer, null));
            }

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
                else if (!attempt.Completion.Task.IsCompleted && attempt.OwnerThreadId == Thread.CurrentThread.ManagedThreadId)
                {
                    throw new InvalidOperationException($"A circular singleton dependency was found for {key.ServiceType}.");
                }
            }

            if (!ownsAttempt)
                return attempt.Completion.Task.GetAwaiter().GetResult();

            try
            {
                object completedInstance = factory.Activate(new SingletonResolver<TLifetime>(this, registration));
                lock (activationGate)
                {
                    if (completedInstance is IDisposable disposable &&
                        !disposables.Exists(reference => reference.TryGetTarget(out var value) && ReferenceEquals(value, disposable)))
                        disposables.Add(new WeakReference<IDisposable>(disposable));
                    attempt.Completion.SetResult(completedInstance);
                }
                return completedInstance;
            }
            catch (Exception error)
            {
                lock (activationGate)
                {
                    attempt.Completion.SetException(error);
                    attempts.Remove(registration);
                }
                // Observe the task even when the failed attempt has no waiting callers.
                return attempt.Completion.Task.GetAwaiter().GetResult();
            }
        }

        private static T ResolveLookup<T, TLifetime>(ServiceRegistry layer, ServiceKey<T, TLifetime> key,
            IOriginalServiceResolver resolver) where TLifetime : Transient
        {
            var selection = layer.Inspect(key);
            switch (selection.Kind)
            {
                case ServiceResolutionKind.NotFound:
                    throw new InvalidOperationException($"No compatible registration was found for {selection.RequestedType}.");
                case ServiceResolutionKind.Ambiguous:
                    throw new InvalidOperationException($"Multiple compatible registrations were found for {selection.RequestedType}.");
                default:
                    var values = selection.Candidates.Select(candidate => candidate.Key.ResolveOriginal(resolver)).ToArray();
                    return key.Project(values);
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
            var resources = new List<IDisposable>();
            lock (activationGate)
            {
                if (disposed) return;
                foreach (var attempt in attempts.Values)
                {
                    if (!attempt.Completion.Task.IsCompleted)
                        throw new InvalidOperationException("The application cannot be disposed during singleton activation.");
                }

                disposed = true;
                foreach (var reference in disposables)
                {
                    if (reference.TryGetTarget(out var resource))
                        resources.Add(resource);
                }
                attempts.Clear();
            }

            List<Exception> errors = null;
            for (var index = resources.Count - 1; index >= 0; index--)
            {
                try
                {
                    resources[index].Dispose();
                }
                catch (Exception error)
                {
                    if (errors == null) errors = new List<Exception>();
                    errors.Add(error);
                }
            }

            if (errors != null) throw new AggregateException(errors);
        }

        private void ThrowIfDisposed()
        {
            if (disposed) throw new ObjectDisposedException(nameof(ApplicationLifetime));
        }

        private sealed class ActivationAttempt
        {
            public int OwnerThreadId { get; } = Thread.CurrentThread.ManagedThreadId;
            public TaskCompletionSource<object> Completion { get; } =
                new TaskCompletionSource<object>(TaskCreationOptions.RunContinuationsAsynchronously);
        }

        private bool OwnsDisposable(IDisposable instance)
        {
            var owned = OwnsDisposable(instance, out var applicationDisposed);
            if (applicationDisposed)
                throw new ObjectDisposedException(nameof(ApplicationLifetime));
            return owned;
        }

        private bool OwnsDisposable(IDisposable instance, out bool applicationDisposed)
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

            public SingletonResolver(ApplicationLifetime application, ServiceRegistry layer)
            {
                this.application = application;
                this.layer = layer;
            }

            public T Resolve<T, TDependencyLifetime>(ServiceKey<T, TDependencyLifetime> key) where TDependencyLifetime : TLifetime =>
                application.ResolveSingleton(layer, key);
        }

        private sealed class TransientResolver : IResolver<Transient>, IOriginalServiceResolver
        {
            private readonly ApplicationLifetime application;
            private readonly ScopeLifetime scope;
            private readonly ServiceRegistry layer;
            private readonly List<IDisposable> disposables;
            private readonly HashSet<(ServiceRegistry Registration, Type ServiceType)> activating =
                new HashSet<(ServiceRegistry Registration, Type ServiceType)>();

            public TransientResolver(ApplicationLifetime application, ScopeLifetime scope, ServiceRegistry layer,
                List<IDisposable> disposables)
            {
                this.application = application;
                this.scope = scope;
                this.layer = layer;
                this.disposables = disposables;
            }

            public T Resolve<T, TLifetime>(ServiceKey<T, TLifetime> key) where TLifetime : Transient =>
                (T)ResolveOriginal(key);

            public object ResolveOriginal<T, TLifetime>(ServiceKey<T, TLifetime> key) where TLifetime : Transient
            {
                if (typeof(TLifetime) == typeof(Singleton))
                    return application.ResolveSingletonInstance(layer, key);

                if (typeof(TLifetime) == typeof(Scoped))
                {
                    if (scope == null)
                        throw new InvalidOperationException("Resolving a scoped dependency requires an active scope.");
                    return scope.ResolveScopedInstance(layer, (ServiceKey<T, Scoped>)(object)key);
                }

                if (key?.Project != null)
                    return ResolveLookup(layer, key, this);

                var registration = layer.FindRegistration(key);
                if (registration == null)
                    throw new InvalidOperationException($"No transient registration was found for {key.ServiceType}.");
                var resultType = Nullable.GetUnderlyingType(typeof(T)) ?? typeof(T);
                if (resultType.IsValueType && typeof(IDisposable).IsAssignableFrom(resultType))
                    throw new InvalidOperationException("Disposable transient results must be reference types.");
                var identity = (registration, key.ServiceType);
                if (!activating.Add(identity))
                    throw new InvalidOperationException($"A circular transient dependency was found for {key.ServiceType}.");

                try
                {
                    // Keys are invariant. The lifetime dispatch above establishes the exact transient type.
                    registration.GuardOpenGenericExpansion(key.ServiceType, activating.Select(value => value.Registration));
                    var transientFactory = (ServiceFactory<T, Transient>)(object)registration.GetFactory(key);
                    object instance = transientFactory.Activate(this);
                    if (instance is IDisposable disposable)
                    {
                        // Boxing a copied value cannot establish who owns the underlying resource.
                        if (disposable.GetType().IsValueType)
                            throw new InvalidOperationException("Disposable transient results must be reference types.");

                        if (!application.OwnsDisposable(disposable, out var applicationDisposed) &&
                            (scope == null || !scope.OwnsDisposable(disposable)) &&
                            !disposables.Exists(value => ReferenceEquals(value, disposable)))
                            disposables.Add(disposable);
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
                finally
                {
                    activating.Remove(identity);
                }
            }
        }

        private sealed class ScopeLifetime : IScopeLifetime
        {
            private readonly ApplicationLifetime application;
            private readonly Dictionary<(ServiceRegistry Registration, ServiceRegistry Layer, Type ServiceType), object> instances =
                new Dictionary<(ServiceRegistry Registration, ServiceRegistry Layer, Type ServiceType), object>();
            private readonly HashSet<(ServiceRegistry Registration, ServiceRegistry Layer, Type ServiceType)> activating =
                new HashSet<(ServiceRegistry Registration, ServiceRegistry Layer, Type ServiceType)>();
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
                where TLifetime : Scoped => (T)ResolveScopedInstance(layer, key);

            public object ResolveScopedInstance<T, TLifetime>(ServiceRegistry layer, ServiceKey<T, TLifetime> key)
                where TLifetime : Scoped
            {
                ThrowIfDisposed();
                application.ThrowIfDisposed();
                if (layer == null) throw new ArgumentNullException(nameof(layer));
                if (key?.Project != null)
                    return ResolveLookup(layer, key, new TransientResolver(application, this, layer, null));

                var registration = layer.FindRegistration(key);
                if (registration == null)
                    throw new InvalidOperationException($"No scoped registration was found for {key.ServiceType}.");

                var identity = (registration, layer, key.ServiceType);
                if (instances.TryGetValue(identity, out var cached))
                    return cached;
                if (!activating.Add(identity))
                    throw new InvalidOperationException($"A circular scoped dependency was found for {key.ServiceType}.");

                try
                {
                    registration.GuardOpenGenericExpansion(key.ServiceType, activating.Select(value => value.Registration));
                    object instance = registration.GetFactory(key).Activate(new ScopeResolver<TLifetime>(this, layer));
                    instances.Add(identity, instance);
                    if (instance is IDisposable disposable &&
                        !application.OwnsDisposable(disposable) &&
                        !disposables.Exists(value => ReferenceEquals(value, disposable)))
                        disposables.Add(disposable);
                    return instance;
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
