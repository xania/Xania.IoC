using System;
using System.Collections.Generic;

namespace Xania.IoC
{
    /// <summary>Owns the disposable transients created by one resolution.</summary>
    /// <remarks>The caller is the sole owner and must serialize access and dispose the wrapper.</remarks>
    public sealed class Owned<T> : IDisposable
    {
        private List<IDisposable> resources;

        internal Owned(T value, List<IDisposable> resources)
        {
            Value = value;
            this.resources = resources;
        }

        public T Value { get; }

        public void Dispose()
        {
            var owned = resources;
            if (owned == null) return;

            resources = null;
            DisposeResources(owned);
        }

        internal static void DisposeResources(List<IDisposable> resources)
        {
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
    }
}
