using System;
using System.Threading;
using System.Threading.Tasks;
using Xunit;

namespace Xania.IoC.RuntimeTests;

public class AsyncLifetimeTests
{
    [Fact]
    public async Task MixedGraphSuspendsAtAsyncFactoryAndCachesCompletedSingleton()
    {
        var release = new TaskCompletionSource<int>(TaskCreationOptions.RunContinuationsAsynchronously);
        var source = new ServiceKey<int, Singleton>();
        var scoped = new ServiceKey<int, Scoped>();
        var root = new ServiceKey<int, Transient>();
        var layer = ServiceRegistry.Empty
            .Register(source.BindAsync(() => new ValueTask<int>(release.Task)))
            .Register(scoped.Bind(source, number => number + 1))
            .Register(root.BindAsync(scoped, source, (one, two) => ValueTask.FromResult(one + two)));

        using var application = new LifetimeHost().CreateApplication();
        using var scope = application.CreateScope();
        var pending = scope.ResolveOwned(layer, root);
        Assert.False(pending.IsCompleted);
        Assert.Throws<InvalidOperationException>(scope.Dispose);
        release.SetResult(20);
        using var owned = await pending;
        Assert.Equal(41, owned.Value);
        var cached = application.Resolve(layer, source);
        Assert.True(cached.IsCompletedSuccessfully);
        Assert.Equal(20, await cached);
    }

    [Fact]
    public async Task ConcurrentMutualSingletonDeclarationsFailWithoutWaitingOnEachOther()
    {
        var a = new ServiceKey<int, Singleton>();
        var b = new ServiceKey<int, Singleton>();
        var layer = ServiceRegistry.Empty.Register(a.Bind(b, value => value))
            .Register(b.Bind(a, value => value));
        using var application = new LifetimeHost().CreateApplication();

        // A's defining layer cannot see B. B sees A, but cannot create a
        // cycle by supplying newer registrations to A. Both roots must finish.
        var first = Task.Run(async () => await Assert.ThrowsAsync<InvalidOperationException>(
            async () => await application.Resolve(layer, a)));
        var second = Task.Run(async () => await Assert.ThrowsAsync<InvalidOperationException>(
            async () => await application.Resolve(layer, b)));
        await Task.WhenAll(first, second).WaitAsync(TimeSpan.FromSeconds(5));
    }

    [Fact]
    public async Task ConcurrentSelfCycleProjectionsFailBeforeActivation()
    {
        var first = new ServiceKey<int, Singleton>();
        var second = new ServiceKey<string, Singleton>();
        var layer = ServiceRegistry.Empty.Register(first.Bind(first, value => value))
            .Register(second.Bind(second, value => value));
        using var application = new LifetimeHost().CreateApplication();
        var a = Task.Run(async () => await Assert.ThrowsAsync<InvalidOperationException>(
            async () => await application.Resolve(layer, ServiceKey<int, Singleton>.ByType())));
        var b = Task.Run(async () => await Assert.ThrowsAsync<InvalidOperationException>(
            async () => await application.Resolve(layer, ServiceKey<string, Singleton>.ByType())));
        await Task.WhenAll(a, b).WaitAsync(TimeSpan.FromSeconds(5));
    }

    [Fact]
    public async Task AsyncLookupAwaitsOriginalSingletonAndKeepsItsIdentity()
    {
        var source = new ServiceKey<AsyncResource, Singleton>();
        var release = new TaskCompletionSource<AsyncResource>(TaskCreationOptions.RunContinuationsAsynchronously);
        var layer = ServiceRegistry.Empty.Register(source.BindAsync(() => new ValueTask<AsyncResource>(release.Task)));
        await using var application = new LifetimeHost().CreateApplication();
        var exact = application.Resolve(layer, source);
        var projected = application.Resolve(layer, ServiceKey<IAsyncDisposable, Singleton>.ByType());
        var collection = application.Resolve(layer, ServiceKey<IAsyncDisposable, Singleton>.All());
        Assert.False(projected.IsCompleted);
        Assert.False(collection.IsCompleted);
        release.SetResult(new AsyncResource());
        var original = await exact;
        Assert.Same(original, await projected);
        Assert.Same(original, Assert.Single(await collection));
        await application.DisposeAsync();
        Assert.Equal(1, original.Cleanups);
    }

    [Fact]
    public async Task FullySynchronousGraphCompletesImmediately()
    {
        var source = new ServiceKey<int, Singleton>();
        var root = new ServiceKey<int, Singleton>();
        var layer = ServiceRegistry.Empty.Register(source.Bind(() => 21))
            .Register(root.Bind(source, number => number * 2));

        using var application = new LifetimeHost().CreateApplication();
        var result = application.Resolve(layer, root);
        Assert.True(result.IsCompletedSuccessfully);
        Assert.Equal(42, await result);
    }

    [Fact]
    public async Task CanceledSingletonAttemptReachesWaitersAndCanBeRetried()
    {
        var release = new TaskCompletionSource<int>(TaskCreationOptions.RunContinuationsAsynchronously);
        using var cancellation = new CancellationTokenSource();
        var key = new ServiceKey<int, Singleton>();
        var attempts = 0;
        var layer = ServiceRegistry.Empty.Register(key.BindAsync(() =>
            ++attempts == 1 ? new ValueTask<int>(release.Task) : ValueTask.FromResult(42)));

        using var application = new LifetimeHost().CreateApplication();
        var first = application.Resolve(layer, key).AsTask();
        var waiter = application.Resolve(layer, key).AsTask();
        Assert.False(waiter.IsCompleted);
        cancellation.Cancel();
        release.SetCanceled(cancellation.Token);

        foreach (var pending in new[] { first, waiter })
        {
            var error = await Assert.ThrowsAnyAsync<OperationCanceledException>(() => pending);
            Assert.Equal(cancellation.Token, error.CancellationToken);
            Assert.True(pending.IsCanceled);
        }
        Assert.Equal(42, await application.Resolve(layer, key));
        Assert.Equal(2, attempts);
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task IndependentOwnersCleanUpExactlyOnceInEitherOrder(bool applicationFirst)
    {
        var singleton = new ServiceKey<AsyncResource, Singleton>();
        var alias = new ServiceKey<AsyncResource, Scoped>();
        var scoped = new ServiceKey<AsyncResource, Scoped>();
        var transient = new ServiceKey<DualResource, Transient>();
        var root = new ServiceKey<(DualResource Fresh, AsyncResource Borrowed), Transient>();
        var layer = ServiceRegistry.Empty
            .Register(singleton.Bind(() => new AsyncResource()))
            .Register(alias.Bind(singleton, resource => resource))
            .Register(scoped.Bind(alias, resource => new AsyncResource(resource)))
            .Register(transient.Bind(() => new DualResource()))
            .Register(root.Bind(transient, scoped, (fresh, borrowed) => (fresh, borrowed)));

        await using var application = new LifetimeHost().CreateApplication();
        await using var scope = application.CreateScope();
        await using var first = await scope.ResolveOwned(layer, root);
        await using var second = await scope.ResolveOwned(layer, root);
        var singletonResource = await application.Resolve(layer, singleton);
        var scopedResource = first.Value.Borrowed;
        Assert.Same(scopedResource, second.Value.Borrowed);
        Assert.NotSame(first.Value.Fresh, second.Value.Fresh);
        Assert.Throws<InvalidOperationException>(application.Dispose);
        Assert.Throws<InvalidOperationException>(scope.Dispose);
        Assert.Equal(0, singletonResource.Cleanups);
        Assert.Equal(0, scopedResource.Cleanups);

        if (applicationFirst)
        {
            await application.DisposeAsync();
            await scope.DisposeAsync();
        }

        first.Dispose();
        await first.DisposeAsync();
        Assert.Equal(1, first.Value.Fresh.SyncCleanups);
        Assert.Equal(0, first.Value.Fresh.Cleanups);
        Assert.Equal(0, second.Value.Fresh.SyncCleanups);
        Assert.Equal(0, second.Value.Fresh.Cleanups);
        await second.DisposeAsync();
        second.Dispose();
        Assert.Equal(1, second.Value.Fresh.Cleanups);
        Assert.Equal(0, second.Value.Fresh.SyncCleanups);

        if (!applicationFirst)
        {
            Assert.Equal(0, singletonResource.Cleanups);
            Assert.Equal(0, scopedResource.Cleanups);
            await scope.DisposeAsync();
            await application.DisposeAsync();
        }

        await scope.DisposeAsync();
        await application.DisposeAsync();
        Assert.Equal(1, singletonResource.Cleanups);
        Assert.Equal(1, scopedResource.Cleanups);
        Assert.Equal(applicationFirst, scopedResource.DependencyWasDisposed);
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task ApplicationDisposalDuringAsyncTransientActivationPreservesBorrowedAliases(bool alias)
    {
        var release = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        var singleton = new ServiceKey<AsyncResource, Singleton>();
        var transient = new ServiceKey<AsyncResource, Transient>();
        var fresh = new AsyncResource();
        var layer = ServiceRegistry.Empty.Register(singleton.Bind(() => new AsyncResource()))
            .Register(transient.BindAsync(singleton, async borrowed =>
            {
                await release.Task;
                return alias ? borrowed : fresh;
            }));

        await using var application = new LifetimeHost().CreateApplication();
        var singletonResource = await application.Resolve(layer, singleton);
        var pending = application.ResolveOwned(layer, transient);
        Assert.False(pending.IsCompleted);
        await application.DisposeAsync();
        release.SetResult();
        await Assert.ThrowsAsync<ObjectDisposedException>(async () => await pending);
        Assert.Equal(1, singletonResource.Cleanups);
        Assert.Equal(alias ? 0 : 1, fresh.Cleanups);
    }

    [Fact]
    public async Task AsyncOnlyWrapperRejectsSyncDisposalBeforeClaimingAndAwaitsCleanup()
    {
        var release = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        var key = new ServiceKey<AsyncResource, Transient>();
        var layer = ServiceRegistry.Empty.Register(key.Bind(() => new AsyncResource(release: release.Task)));
        using var application = new LifetimeHost().CreateApplication();
        var owned = await application.ResolveOwned(layer, key);

        Assert.Throws<InvalidOperationException>(owned.Dispose);
        Assert.Equal(0, owned.Value.Cleanups);
        var cleanup = owned.DisposeAsync();
        Assert.False(cleanup.IsCompleted);
        release.SetResult();
        await cleanup;
        await owned.DisposeAsync();
        owned.Dispose();
        Assert.Equal(1, owned.Value.Cleanups);
    }

    [Fact]
    public async Task CanceledTransientActivationAwaitsCleanupOfEarlierResults()
    {
        using var cancellation = new CancellationTokenSource();
        var activation = new TaskCompletionSource<object>(TaskCreationOptions.RunContinuationsAsynchronously);
        var cleanup = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        var cleanupStarted = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        var resource = new AsyncResource(release: cleanup.Task, cleanupStarted: cleanupStarted);
        var leaf = new ServiceKey<AsyncResource, Transient>();
        var root = new ServiceKey<object, Transient>();
        var layer = ServiceRegistry.Empty.Register(leaf.Bind(() => resource))
            .Register(root.BindAsync(leaf, _ => new ValueTask<object>(activation.Task)));

        using var application = new LifetimeHost().CreateApplication();
        var pending = application.ResolveOwned(layer, root).AsTask();
        cancellation.Cancel();
        activation.SetCanceled(cancellation.Token);

        await cleanupStarted.Task.WaitAsync(TimeSpan.FromSeconds(10));
        Assert.False(pending.IsCompleted);
        cleanup.SetResult();
        var error = await Assert.ThrowsAnyAsync<OperationCanceledException>(() => pending);
        Assert.Equal(cancellation.Token, error.CancellationToken);
        Assert.Equal(1, resource.Cleanups);

    }

    private class AsyncResource(AsyncResource? dependency = null, Task? release = null,
        TaskCompletionSource? cleanupStarted = null) : IAsyncDisposable
    {
        public int Cleanups { get; private set; }
        public bool DependencyWasDisposed { get; private set; }

        public async ValueTask DisposeAsync()
        {
            cleanupStarted?.SetResult();
            if (release != null) await release;
            DependencyWasDisposed = dependency?.Cleanups > 0;
            Cleanups++;
        }
    }

    private sealed class DualResource : AsyncResource, IDisposable
    {
        public int SyncCleanups { get; private set; }
        public void Dispose() => SyncCleanups++;
    }
}
