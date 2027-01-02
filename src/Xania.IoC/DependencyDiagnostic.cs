using System.Collections;
using System.Collections.Generic;

namespace Xania.IoC
{
    public enum DependencyDiagnosticKind
    {
        MissingDependency,
        Cycle,
        AmbiguousDependency
    }

    /// <summary>An invalid path through the effective dependency graph.</summary>
    public sealed class DependencyDiagnostic
    {
        internal DependencyDiagnostic(DependencyDiagnosticKind kind,
            IEnumerable<DependencyPathEntry> prefix, DependencyPathEntry endpoint, ServiceResolution resolution = null)
        {
            Kind = kind;
            Resolution = resolution;
            var path = new List<DependencyPathEntry>(prefix) { endpoint };
            Path = new DiagnosticSnapshot<DependencyPathEntry>(path);
        }

        public DependencyDiagnosticKind Kind { get; }

        /// <summary>The type lookup result, when the endpoint is a type lookup.</summary>
        public ServiceResolution Resolution { get; }

        /// <summary>Starts at a registered service and ends at the missing or repeated key.</summary>
        public IReadOnlyList<DependencyPathEntry> Path { get; }
    }

    /// <summary>A dependency key and the registry layers that registered it.</summary>
    public sealed class DependencyPathEntry
    {
        internal DependencyPathEntry(ServiceKey key, IEnumerable<ServiceRegistry> registrationChain)
        {
            Key = key;
            RegistrationChain = new DiagnosticSnapshot<ServiceRegistry>(registrationChain);
        }

        /// <summary>The exact key, including its service type and lifetime type.</summary>
        public ServiceKey Key { get; }

        /// <summary>
        /// Registration layers from the effective factory back to the original registration.
        /// Empty when the endpoint has no resolved registration.
        /// </summary>
        public IReadOnlyList<ServiceRegistry> RegistrationChain { get; }
    }

    internal sealed class DiagnosticSnapshot<T> : IReadOnlyList<T>
    {
        private readonly T[] values;

        internal DiagnosticSnapshot(IEnumerable<T> values) =>
            this.values = new List<T>(values).ToArray();

        public int Count => values.Length;

        public T this[int index] => values[index];

        public IEnumerator<T> GetEnumerator()
        {
            foreach (var value in values)
                yield return value;
        }

        IEnumerator IEnumerable.GetEnumerator() => GetEnumerator();
    }
}
