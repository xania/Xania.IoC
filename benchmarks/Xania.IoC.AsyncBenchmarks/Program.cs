using System.Diagnostics;
using Xania.IoC;

var count = args.Length == 0 ? 100_000 : int.Parse(args[0]);
if (count <= 0) throw new ArgumentOutOfRangeException(nameof(count));
var cached = new ServiceKey<int, Singleton>();
var synchronous = new ServiceKey<int, Transient>();
var asynchronous = new ServiceKey<int, Transient>();
var syncRoot = new ServiceKey<int, Transient>();
var asyncRoot = new ServiceKey<int, Transient>();
var layer = ServiceRegistry.Empty
    .Register(cached.Bind(() => 21))
    .Register(synchronous.Bind(() => 21))
    .Register(asynchronous.BindAsync(async () =>
    {
        await Task.Yield();
        return 21;
    }))
    .Register(syncRoot.Bind(cached, synchronous, (a, b) => a + b))
    .Register(asyncRoot.Bind(cached, asynchronous, (a, b) => a + b));
await using var application = new LifetimeHost().CreateApplication();
_ = await application.Resolve(layer, cached);

Console.WriteLine($"Runtime: {Environment.Version}; iterations per case: {count:N0}");
await Measure("Cached singleton", () => application.Resolve(layer, cached));
await Measure("Entirely synchronous transient graph", () => ResolveGraph(syncRoot));
await Measure("Graph with asynchronous activation", () => ResolveGraph(asyncRoot));

async ValueTask<int> ResolveGraph(ServiceKey<int, Transient> key)
{
    await using var owned = await application.ResolveOwned(layer, key);
    return owned.Value;
}

async Task Measure(string name, Func<ValueTask<int>> resolve)
{
    for (var index = 0; index < Math.Min(10_000, count); index++) _ = await resolve();
    GC.Collect();
    GC.WaitForPendingFinalizers();
    GC.Collect();
    var allocated = GC.GetTotalAllocatedBytes(precise: true);
    var watch = Stopwatch.StartNew();
    long checksum = 0;
    for (var index = 0; index < count; index++) checksum += await resolve();
    watch.Stop();
    var bytes = GC.GetTotalAllocatedBytes(precise: true) - allocated;
    Console.WriteLine($"{name}: {count / watch.Elapsed.TotalSeconds:N0} resolutions/s; {(double)bytes / count:F2} bytes/resolution; checksum {checksum}");
}