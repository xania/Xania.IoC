using System;
using System.Collections.Generic;
using System.Threading.Tasks;

namespace Xania.IoC
{
    /// <summary>Owns the disposable transients created by one resolution.</summary>
    /// <remarks>The caller must serialize access, including through completion of async disposal.</remarks>
    public sealed class Owned<T> : IDisposable, IAsyncDisposable
    {
        private List<object> resources;

        internal Owned(T value, List<object> resources)
        {
            Value = value;
            this.resources = resources;
        }

        public T Value { get; }

        public void Dispose()
        {
            var owned = resources;
            if (owned == null) return;
            OwnedResources.RequireSynchronous(owned);
            resources = null;
            OwnedResources.Dispose(owned);
        }

        public ValueTask DisposeAsync()
        {
            var owned = resources;
            resources = null;
            return owned == null ? default : OwnedResources.DisposeAsync(owned);
        }
    }
}
