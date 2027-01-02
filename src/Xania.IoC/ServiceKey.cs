using System.Threading.Tasks;
using System;
using System.Collections.Generic;
using System.Linq;

namespace Xania.IoC
{
    /// <summary>Read-only metadata for a service key, not a resolution capability.</summary>
    public abstract class ServiceKey
    {
        internal ServiceKey(Type serviceType, Type lifetimeType, Type lookupType = null, bool isCollection = false)
        {
            ServiceType = serviceType;
            LifetimeType = lifetimeType;
            LookupType = lookupType;
            IsCollection = isCollection;
        }

        public Type ServiceType { get; }
        public Type LifetimeType { get; }

        internal abstract object Identity { get; }

        internal abstract IDeclaredFactory CloseFactory(Type template);

        internal Type LookupType { get; }
        internal bool IsCollection { get; }
        internal abstract ValueTask<object> ResolveOriginal(IOriginalServiceResolver resolver);
    }

    // Projections need the original boxed instance for reference identity and ownership.
    internal interface IOriginalServiceResolver
    {
        ValueTask<object> ResolveOriginal<T, TLifetime>(ServiceKey<T, TLifetime> key) where TLifetime : Transient;
    }

    /// <summary>Identifies one service by reference, even among services of the same type and lifetime.</summary>
    public sealed class ServiceKey<T, TLifetime> : ServiceKey where TLifetime : Transient
    {
        public ServiceKey() : base(typeof(T), typeof(TLifetime)) => Identity = this;

        internal ServiceKey(OpenGenericKey<TLifetime> family) : this() => Identity = family;

        private ServiceKey(Type lookupType, bool isCollection,
            Func<object[], T> project)
            : base(typeof(T), typeof(TLifetime), lookupType, isCollection)
        {
            Identity = this;
            Project = project;
        }

        /// <summary>Requests one service of this type and at least this lifetime.</summary>
        public static ServiceKey<T, TLifetime> ByType() =>
            new ServiceKey<T, TLifetime>(typeof(T), false,
                values => (T)values[0]);

        /// <summary>Requests all compatible services of at least this lifetime.</summary>
        public static ServiceKey<IReadOnlyList<T>, TLifetime> All() =>
            new ServiceKey<IReadOnlyList<T>, TLifetime>(typeof(T), true,
                values => new DiagnosticSnapshot<T>(values.Cast<T>()));

        internal Func<object[], T> Project { get; }

        internal override ValueTask<object> ResolveOriginal(IOriginalServiceResolver resolver) => resolver.ResolveOriginal(this);

        internal override object Identity { get; }

        internal override IDeclaredFactory CloseFactory(Type template)
        {
            Type closedTemplate;
            try
            {
                closedTemplate = template.MakeGenericType(ServiceType.GetGenericArguments());
            }
            catch (ArgumentException error)
            {
                throw new InvalidOperationException(
                    $"Cannot close template {template} for {ServiceType}. Check the template's generic constraints.", error);
            }

            if (!typeof(IOpenGenericFactory<T, TLifetime>).IsAssignableFrom(closedTemplate))
                throw new InvalidOperationException(
                    $"Cannot close template {template} for {ServiceType}. The closed template must implement " +
                    $"{typeof(IOpenGenericFactory<T, TLifetime>)}.");

            var declaration = (IOpenGenericFactory<T, TLifetime>)Activator.CreateInstance(closedTemplate);
            var factory = declaration.Bind(this);
            if (factory == null || !ReferenceEquals(factory.Key, this))
                throw new InvalidOperationException(
                    $"Template {template} must bind the supplied service key for {ServiceType}.");
            return factory;
        }

        public ServiceFactory<T, TLifetime> Bind(Func<T> factory)
        {
            if (factory == null) throw new ArgumentNullException(nameof(factory));

            return BindAsync(() => new ValueTask<T>(factory()));
        }

        public ServiceFactory<T, TLifetime> Bind<TDependency, TDependencyLifetime>(
            ServiceKey<TDependency, TDependencyLifetime> dependency, Func<TDependency, T> factory)
            where TDependencyLifetime : TLifetime
        {
            if (dependency == null) throw new ArgumentNullException(nameof(dependency));
            if (factory == null) throw new ArgumentNullException(nameof(factory));

            return BindAsync(dependency, value => new ValueTask<T>(factory(value)));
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

            return BindAsync(first, second, (one, two) => new ValueTask<T>(factory(one, two)));
        }

        public ServiceFactory<T, TLifetime> BindAsync(Func<ValueTask<T>> factory)
        {
            if (factory == null) throw new ArgumentNullException(nameof(factory));

            return new ServiceFactory<T, TLifetime>(this, _ => factory());
        }

        public ServiceFactory<T, TLifetime> BindAsync<TDependency, TDependencyLifetime>(
            ServiceKey<TDependency, TDependencyLifetime> dependency, Func<TDependency, ValueTask<T>> factory)
            where TDependencyLifetime : TLifetime
        {
            if (dependency == null) throw new ArgumentNullException(nameof(dependency));
            if (factory == null) throw new ArgumentNullException(nameof(factory));

            return new ServiceFactory<T, TLifetime>(this, async resolver =>
                await factory(await resolver.Resolve(dependency).ConfigureAwait(false)).ConfigureAwait(false), dependency);
        }

        public ServiceFactory<T, TLifetime> BindAsync<TFirst, TFirstLifetime, TSecond, TSecondLifetime>(
            ServiceKey<TFirst, TFirstLifetime> first, ServiceKey<TSecond, TSecondLifetime> second,
            Func<TFirst, TSecond, ValueTask<T>> factory)
            where TFirstLifetime : TLifetime
            where TSecondLifetime : TLifetime
        {
            if (first == null) throw new ArgumentNullException(nameof(first));
            if (second == null) throw new ArgumentNullException(nameof(second));
            if (factory == null) throw new ArgumentNullException(nameof(factory));

            return new ServiceFactory<T, TLifetime>(this,
                async resolver =>
                {
                    var one = await resolver.Resolve(first).ConfigureAwait(false);
                    var two = await resolver.Resolve(second).ConfigureAwait(false);
                    return await factory(one, two).ConfigureAwait(false);
                }, first, second);
        }
    }
}
