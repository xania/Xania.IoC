using System;
using System.Collections.Generic;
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
        private readonly List<IDisposable> disposables = new List<IDisposable>();
        private bool disposed;

        internal ApplicationLifetime() { }

        /// <summary>Resolves a singleton using the nearest registration visible from the layer.</summary>
        public T Resolve<T>(ServiceRegistry layer, ServiceKey<T, Singleton> key) => ResolveSingleton(layer, key);

        /// <summary>Activates the selected singleton and its dependencies before first use.</summary>
        public void Initialize<T>(ServiceRegistry layer, ServiceKey<T, Singleton> key) => ResolveSingleton(layer, key);

        private T ResolveSingleton<T, TLifetime>(ServiceRegistry layer, ServiceKey<T, TLifetime> key)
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
                else if (!attempt.Completion.Task.IsCompleted && attempt.OwnerThreadId == Thread.CurrentThread.ManagedThreadId)
                {
                    throw new InvalidOperationException($"A circular singleton dependency was found for {key.ServiceType}.");
                }
            }

            if (!ownsAttempt)
                return (T)attempt.Completion.Task.GetAwaiter().GetResult();

            try
            {
                var instance = factory.Activate(new SingletonResolver<TLifetime>(this, registration));
                lock (activationGate)
                {
                    if (instance is IDisposable disposable && !disposables.Exists(value => ReferenceEquals(value, disposable)))
                        disposables.Add(disposable);
                    attempt.Completion.SetResult(instance);
                }
                return instance;
            }
            catch (Exception error)
            {
                lock (activationGate)
                {
                    attempt.Completion.SetException(error);
                    attempts.Remove(registration);
                }
                // Observe the task even when the failed attempt has no waiting callers.
                return (T)attempt.Completion.Task.GetAwaiter().GetResult();
            }
        }

        public IScopeLifetime CreateScope()
        {
            lock (activationGate)
            {
                ThrowIfDisposed();
                return new ScopeLifetime();
            }
        }

        public void Dispose()
        {
            lock (activationGate)
            {
                if (disposed) return;
                foreach (var attempt in attempts.Values)
                {
                    if (!attempt.Completion.Task.IsCompleted)
                        throw new InvalidOperationException("The application cannot be disposed during singleton activation.");
                }

                disposed = true;
                attempts.Clear();
            }

            // Once disposed, only this call can access the disposal list.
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

        private sealed class ActivationAttempt
        {
            public int OwnerThreadId { get; } = Thread.CurrentThread.ManagedThreadId;
            public TaskCompletionSource<object> Completion { get; } =
                new TaskCompletionSource<object>(TaskCreationOptions.RunContinuationsAsynchronously);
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
