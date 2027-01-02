using System;
using System.Collections.Generic;
using System.Threading.Tasks;

namespace Xania.IoC
{
    internal static class OwnedResources
    {
        internal static bool IsDisposable(object value) => value is IDisposable || value is IAsyncDisposable;

        internal static void RequireSynchronous(List<object> resources)
        {
            if (resources.Exists(resource => !(resource is IDisposable)))
                throw new InvalidOperationException("This lifetime owns async-only resources. Use DisposeAsync.");
        }

        internal static void Dispose(List<object> resources)
        {
            List<Exception> errors = null;
            foreach (var resource in resources)
            {
                try { ((IDisposable)resource).Dispose(); }
                catch (Exception error)
                {
                    if (errors == null) errors = new List<Exception>();
                    errors.Add(error);
                }
            }

            if (errors != null) throw new AggregateException(errors);
        }

        internal static async ValueTask DisposeAsync(List<object> resources)
        {
            List<Exception> errors = null;
            foreach (var resource in resources)
            {
                try
                {
                    if (resource is IAsyncDisposable asynchronous)
                        await asynchronous.DisposeAsync().ConfigureAwait(false);
                    else
                        ((IDisposable)resource).Dispose();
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
