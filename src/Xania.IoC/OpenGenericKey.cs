using System;
using System.Collections.Generic;
using System.Linq;
using System.Reflection;

namespace Xania.IoC
{
    internal interface IOpenGenericKey
    {
        Type LifetimeType { get; }
        IEnumerable<ServiceKey> CompatibleKeys(Type request, Type template);
    }

    /// <summary>Identifies a family of closed services with the same lifetime.</summary>
    public sealed class OpenGenericKey<TLifetime> : IOpenGenericKey where TLifetime : Transient
    {
        public OpenGenericKey(Type serviceDefinition)
        {
            if (serviceDefinition == null) throw new ArgumentNullException(nameof(serviceDefinition));
            if (!serviceDefinition.IsGenericTypeDefinition)
                throw new ArgumentException("Specify an open generic service type definition.", nameof(serviceDefinition));

            ServiceDefinition = serviceDefinition;
        }

        public Type ServiceDefinition { get; }

        Type IOpenGenericKey.LifetimeType => typeof(TLifetime);

        IEnumerable<ServiceKey> IOpenGenericKey.CompatibleKeys(Type request, Type template)
        {
            if (!request.IsGenericType)
                yield break;

            var seen = new HashSet<Type>();
            foreach (var arguments in InferArguments(request))
            {
                Type service;
                try
                {
                    service = ServiceDefinition.MakeGenericType(arguments);
                    if (!request.IsAssignableFrom(service))
                        continue;

                    var contract = typeof(IOpenGenericFactory<,>).MakeGenericType(service, typeof(TLifetime));
                    var declaration = template.MakeGenericType(arguments);
                    if (!contract.IsAssignableFrom(declaration) || !seen.Add(service))
                        continue;
                }
                catch (ArgumentException)
                {
                    continue;
                }

                yield return (ServiceKey)Activator.CreateInstance(
                    typeof(ServiceKey<,>).MakeGenericType(service, typeof(TLifetime)),
                    BindingFlags.Instance | BindingFlags.NonPublic, null, new object[] { this }, null);
            }
        }

        private IEnumerable<Type[]> InferArguments(Type request)
        {
            var parameters = ServiceDefinition.GetGenericArguments();
            var requestedArguments = request.GetGenericArguments();
            if (requestedArguments.Length == parameters.Length)
                yield return requestedArguments;

            var requestedDefinition = request.GetGenericTypeDefinition();
            var interfaces = ServiceDefinition.GetInterfaces();
            foreach (var shape in interfaces.Concat(BaseTypes(ServiceDefinition)))
            {
                if (!shape.IsGenericType || shape.GetGenericTypeDefinition() != requestedDefinition)
                    continue;

                var bindings = new Type[parameters.Length];
                if (BindProjectedArguments(shape, request, parameters, bindings) && bindings.All(type => type != null))
                    yield return bindings;
            }
        }

        private static IEnumerable<Type> BaseTypes(Type type)
        {
            for (var parent = type.BaseType; parent != null; parent = parent.BaseType)
                yield return parent;
        }

        private static bool BindProjectedArguments(Type shape, Type requested, Type[] parameters, Type[] bindings)
        {
            var shapes = shape.GetGenericArguments();
            var arguments = requested.GetGenericArguments();
            var declared = shape.GetGenericTypeDefinition().GetGenericArguments();

            // Invariance determines the exact type argument, irrespective of the
            // order in which the projected generic parameters are declared.
            for (var index = 0; index < shapes.Length; index++)
                if ((declared[index].GenericParameterAttributes & GenericParameterAttributes.VarianceMask)
                    == GenericParameterAttributes.None &&
                    !BindArguments(shapes[index], arguments[index], parameters, bindings, null))
                    return false;

            var anchored = bindings.Select(type => type != null).ToArray();
            // A variant position may infer an otherwise unbound argument, but
            // cannot override an invariant binding. CLR assignability checks
            // the projected variant relationships after closing the service.
            for (var index = 0; index < shapes.Length; index++)
                if ((declared[index].GenericParameterAttributes & GenericParameterAttributes.VarianceMask)
                    != GenericParameterAttributes.None &&
                    !BindArguments(shapes[index], arguments[index], parameters, bindings, anchored))
                    return false;

            return true;
        }

        private static bool BindArguments(Type shape, Type requested, Type[] parameters, Type[] bindings,
            bool[] anchored)
        {
            var parameter = Array.IndexOf(parameters, shape);
            if (parameter >= 0)
            {
                if (anchored != null && anchored[parameter])
                    return true;
                if (bindings[parameter] == null)
                    bindings[parameter] = requested;
                return bindings[parameter] == requested;
            }

            // Fixed arguments contribute no bindings. Check them through CLR assignability
            // after closing the service, when the enclosing parameter's variance applies.
            if (!shape.ContainsGenericParameters || shape == requested)
                return true;
            if (shape.IsArray && requested.IsArray && shape.GetArrayRank() == requested.GetArrayRank())
                return BindArguments(shape.GetElementType(), requested.GetElementType(), parameters, bindings, anchored);
            if (!shape.IsGenericType || !requested.IsGenericType ||
                shape.GetGenericTypeDefinition() != requested.GetGenericTypeDefinition())
                return anchored != null;

            var shapes = shape.GetGenericArguments();
            var arguments = requested.GetGenericArguments();
            for (var index = 0; index < shapes.Length; index++)
                if (!BindArguments(shapes[index], arguments[index], parameters, bindings, anchored))
                    return false;
            return true;
        }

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
