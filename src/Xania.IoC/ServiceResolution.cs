using System;
using System.Collections.Generic;

namespace Xania.IoC
{
    public enum ServiceResolutionKind
    {
        Resolved,
        NotFound,
        Ambiguous
    }

    /// <summary>A type lookup result produced without activating services or binding templates.</summary>
    public sealed class ServiceResolution
    {
        internal ServiceResolution(Type requestedType, ServiceResolutionKind kind,
            IEnumerable<ServiceCandidate> candidates)
        {
            RequestedType = requestedType;
            Kind = kind;
            Candidates = new DiagnosticSnapshot<ServiceCandidate>(candidates);
        }

        public Type RequestedType { get; }
        public ServiceResolutionKind Kind { get; }
        public IReadOnlyList<ServiceCandidate> Candidates { get; }
    }

    public sealed class ServiceCandidate
    {
        internal ServiceCandidate(ServiceRegistry registration, ServiceKey key)
        {
            Registration = registration;
            Key = key;
        }

        public ServiceRegistry Registration { get; }
        public object RegistrationIdentity => Key.Identity;
        public Type ServiceType => Key.ServiceType;
        public Type LifetimeType => Key.LifetimeType;
        internal ServiceKey Key { get; }
    }
}
