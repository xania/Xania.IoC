using System;

namespace Xania.IoC
{
    /// <summary>Identifies a family of closed services with the same lifetime.</summary>
    public sealed class OpenGenericKey<TLifetime> where TLifetime : Transient
    {
        public OpenGenericKey(Type serviceDefinition)
        {
            if (serviceDefinition == null) throw new ArgumentNullException(nameof(serviceDefinition));
            if (!serviceDefinition.IsGenericTypeDefinition)
                throw new ArgumentException("Specify an open generic service type definition.", nameof(serviceDefinition));

            ServiceDefinition = serviceDefinition;
        }

        public Type ServiceDefinition { get; }

        /// <summary>Creates a typed key for one constructed service in this family.</summary>
        public ServiceKey<T, TLifetime> Close<T>()
        {
            var service = typeof(T);
            if (!service.IsGenericType || service.GetGenericTypeDefinition() != ServiceDefinition)
                throw new ArgumentException($"Cannot close {ServiceDefinition} as {service}. Request a constructed type of {ServiceDefinition}.");

            return new ServiceKey<T, TLifetime>(this);
        }
    }

    /// <summary>Declares the typed factory for one closure of an open generic registration.</summary>
    public interface IOpenGenericFactory<T, TLifetime> where TLifetime : Transient
    {
        /// <summary>Binds the supplied key to its declared dependencies without activating the service.</summary>
        ServiceFactory<T, TLifetime> Bind(ServiceKey<T, TLifetime> key);
    }
}
