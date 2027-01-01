using System;
using System.Threading;
using System.Threading.Tasks;
using Xunit;

namespace Xania.IoC.RuntimeTests;

public class TransientLifetimeTests
{
    [Fact]
    public async Task EachResolutionUsesTheRequestingLayerAndCreatesFreshTransients()
    {
        var singleton = new ServiceKey<string, Singleton>();
        var leaf = new ServiceKey<object, Transient>();
        var root = new ServiceKey<Tuple<object, object>, Transient>();
        var parent = ServiceRegistry.Empty
            .Register(singleton.Bind(() => "parent"))
            .Register(leaf.Bind(() => new object()))
            .Register(root.Bind(leaf, leaf, Tuple.Create));
        var child = parent
            .Override(leaf, leaf.Bind(singleton, name => new Tuple<string>(name)))
            .Override(singleton, singleton.Bind(() => "child"));

        using IApplicationLifetime application = new LifetimeHost().CreateApplication();
        using var first = await application.ResolveOwned(child, root);
        using var second = await application.ResolveOwned(child, root);

        Assert.NotSame(first.Value, second.Value);
        Assert.Equal("child", Assert.IsType<Tuple<string>>(first.Value.Item1).Item1);
        Assert.NotSame(first.Value.Item1, first.Value.Item2);
        Assert.NotSame(first.Value.Item1, second.Value.Item1);
    }

    [Fact]
    public async Task ScopedDependenciesRequireAnActiveScope()
    {
        var scoped = new ServiceKey<object, Scoped>();
        var transient = new ServiceKey<object, Transient>();
        var layer = ServiceRegistry.Empty.Register(scoped.Bind(() => new object()))
            .Register(transient.Bind(scoped, value => value));
        var child = layer.Override(scoped, scoped.Bind(() => new object()));

        using var application = new LifetimeHost().CreateApplication();
        await Assert.ThrowsAsync<InvalidOperationException>(async () => await application.ResolveOwned(child, transient));
        using var scope = application.CreateScope();
        using (var result = await scope.ResolveOwned(child, transient))
        {
            Assert.Same(await scope.Resolve(child, scoped), result.Value);
            Assert.NotSame(await scope.Resolve(layer, scoped), result.Value);
        }
        scope.Dispose();
        await Assert.ThrowsAsync<ObjectDisposedException>(async () => await scope.ResolveOwned(child, transient));
    }

    [Fact]
    public async Task WrapperDisposesOwnedTransientsOnceAndLeavesBorrowedAliasesAlone()
    {
        var singleton = new ServiceKey<Resource, Singleton>();
        var scoped = new ServiceKey<Resource, Scoped>();
        var singletonAlias = new ServiceKey<Resource, Transient>();
        var scopedAlias = new ServiceKey<Resource, Transient>();
        var leaf = new ServiceKey<Resource, Transient>();
        var leafAlias = new ServiceKey<Resource, Transient>();
        var borrowed = new ServiceKey<(Resource Singleton, Resource Scoped), Transient>();
        var root = new ServiceKey<(Resource Owned, Resource Singleton, Resource Scoped), Transient>();
        var layer = ServiceRegistry.Empty
            .Register(singleton.Bind(() => new Resource()))
            .Register(scoped.Bind(() => new Resource()))
            .Register(singletonAlias.Bind(singleton, resource => resource))
            .Register(scopedAlias.Bind(scoped, resource => resource))
            .Register(leaf.Bind(() => new Resource()))
            .Register(leafAlias.Bind(leaf, resource => resource))
            .Register(borrowed.Bind(singletonAlias, scopedAlias, (one, two) => (one, two)))
            .Register(root.Bind(leafAlias, borrowed, (owned, pair) => (owned, pair.Singleton, pair.Scoped)));

        using var application = new LifetimeHost().CreateApplication();
        using var scope = application.CreateScope();
        var result = await scope.ResolveOwned(layer, root);
        var (owned, singletonResource, scopedResource) = result.Value;
        result.Dispose();
        result.Dispose();

        Assert.Equal(1, owned.DisposeCount);
        Assert.Equal(0, singletonResource.DisposeCount);
        Assert.Equal(0, scopedResource.DisposeCount);
        scope.Dispose();
        application.Dispose();
        Assert.Equal(1, singletonResource.DisposeCount);
        Assert.Equal(1, scopedResource.DisposeCount);
    }

    [Fact]
    public async Task BoxedDisposableStructAliasesRemainOwnedByTheirSourceLifetimes()
    {
        var singleton = new ServiceKey<StructResource, Singleton>();
        var scoped = new ServiceKey<StructResource, Scoped>();
        var singletonAlias = new ServiceKey<IDisposable, Transient>();
        var scopedAlias = new ServiceKey<object, Transient>();
        var singletonCounter = new Resource();
        var scopedCounter = new Resource();
        var layer = ServiceRegistry.Empty
            .Register(singleton.Bind(() => new StructResource(singletonCounter)))
            .Register(scoped.Bind(() => new StructResource(scopedCounter)))
            .Register(singletonAlias.Bind(singleton, value => value))
            .Register(scopedAlias.Bind(scoped, value => value));

        using var application = new LifetimeHost().CreateApplication();
        using var scope = application.CreateScope();
        await Assert.ThrowsAsync<InvalidOperationException>(async () => await scope.ResolveOwned(layer, singletonAlias));
        await Assert.ThrowsAsync<InvalidOperationException>(async () => await scope.ResolveOwned(layer, scopedAlias));
        Assert.Equal(0, singletonCounter.DisposeCount);
        Assert.Equal(0, scopedCounter.DisposeCount);

        scope.Dispose();
        scope.Dispose();
        application.Dispose();
        application.Dispose();
        Assert.Equal(1, singletonCounter.DisposeCount);
        Assert.Equal(1, scopedCounter.DisposeCount);
    }

    [Fact]
    public async Task DisposableStructTransientIsRejectedBeforeItsFactoryRuns()
    {
        var leaf = new ServiceKey<StructResource, Transient>();
        var alias = new ServiceKey<object, Transient>();
        var layer = ServiceRegistry.Empty
            .Register(leaf.Bind(() => throw new Exception("The struct factory should not run.")))
            .Register(alias.Bind(leaf, value => value));

        using var application = new LifetimeHost().CreateApplication();
        await Assert.ThrowsAsync<InvalidOperationException>(async () => await application.ResolveOwned(layer, alias));
    }

    [Fact]
    public async Task PreviouslyResolvedAliasRemainsBorrowedDuringOtherSingletonActivation()
    {
        using var application = new LifetimeHost().CreateApplication();
        using var entered = new ManualResetEventSlim();
        using var release = new ManualResetEventSlim();
        var timeout = TimeSpan.FromSeconds(10);
        var singleton = new ServiceKey<Resource, Singleton>();
        var other = new ServiceKey<Resource, Singleton>();
        var alias = new ServiceKey<Resource, Transient>();
        var root = ServiceRegistry.Empty.Register(singleton.Bind(() => new Resource()));
        var borrowed = await application.Resolve(root, singleton);
        var layer = root.Register(alias.Bind(() => borrowed)).Register(other.Bind(() =>
        {
            entered.Set();
            Assert.True(release.Wait(timeout));
            return new Resource();
        }));

        var activation = Task.Run(async () => await application.Resolve(layer, other));
        try
        {
            Assert.True(entered.Wait(timeout));
            using var result = await application.ResolveOwned(layer, alias);
            Assert.Same(borrowed, result.Value);
        }
        finally
        {
            release.Set();
        }

        var otherResource = await activation.WaitAsync(timeout);
        Assert.Equal(0, borrowed.DisposeCount);
        Assert.Equal(0, otherResource.DisposeCount);
        application.Dispose();
        Assert.Equal(1, borrowed.DisposeCount);
        Assert.Equal(1, otherResource.DisposeCount);
    }

    [Fact]
    public async Task FailedActivationReleasesAlreadyCreatedTransients()
    {
        var leaf = new ServiceKey<Resource, Transient>();
        var root = new ServiceKey<object, Transient>();
        var resource = new Resource();
        var failure = new InvalidOperationException("Activation failed.");
        var layer = ServiceRegistry.Empty.Register(leaf.Bind(() => resource))
            .Register(root.Bind(leaf, _ => throw failure));

        using var application = new LifetimeHost().CreateApplication();
        Assert.Same(failure, await Assert.ThrowsAsync<InvalidOperationException>(async () => await application.ResolveOwned(layer, root)));
        Assert.Equal(1, resource.DisposeCount);
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task DisposalDuringActivationReleasesFreshResultsButLeavesSingletonAliasesAlone(bool returnAlias)
    {
        using var application = new LifetimeHost().CreateApplication();
        var singleton = new ServiceKey<Resource, Singleton>();
        var transient = new ServiceKey<Resource, Transient>();
        var registrations = ServiceRegistry.Empty.Register(singleton.Bind(() => new Resource()));
        var borrowed = await application.Resolve(registrations, singleton);
        var result = returnAlias ? borrowed : new Resource();
        var layer = registrations.Register(transient.Bind(() =>
        {
            application.Dispose();
            return result;
        }));

        await Assert.ThrowsAsync<ObjectDisposedException>(async () => await application.ResolveOwned(layer, transient));
        Assert.Equal(1, result.DisposeCount);
        Assert.Equal(1, borrowed.DisposeCount);
    }

    [Fact]
    public async Task DisposalDuringNonDisposableActivationReleasesPriorTransientsAndRejectsBorrowedWrapper()
    {
        using var application = new LifetimeHost().CreateApplication();
        var singleton = new ServiceKey<Resource, Singleton>();
        var leaf = new ServiceKey<Resource, Transient>();
        var root = new ServiceKey<Tuple<Resource, Resource>, Transient>();
        var owned = new Resource();
        var registrations = ServiceRegistry.Empty.Register(singleton.Bind(() => new Resource()));
        var borrowed = await application.Resolve(registrations, singleton);
        var layer = registrations.Register(leaf.Bind(() => owned)).Register(root.Bind(leaf, singleton, (first, second) =>
        {
            application.Dispose();
            return Tuple.Create(first, second);
        }));

        await Assert.ThrowsAsync<ObjectDisposedException>(async () => await application.ResolveOwned(layer, root));
        application.Dispose();
        Assert.Equal(1, owned.DisposeCount);
        Assert.Equal(1, borrowed.DisposeCount);
    }

    private readonly struct StructResource(Resource counter) : IDisposable
    {
        public void Dispose() => counter.Dispose();
    }

    private sealed class Resource : IDisposable
    {
        public int DisposeCount { get; private set; }

        public void Dispose() => DisposeCount++;
    }
}
