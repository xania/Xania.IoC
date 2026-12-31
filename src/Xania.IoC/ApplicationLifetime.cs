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
            return new ScopeLifetime();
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

        private sealed class ScopeLifetime : IScopeLifetime
        {
            public void Dispose() { }
        }
    }
}
