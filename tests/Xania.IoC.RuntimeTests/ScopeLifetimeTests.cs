using System.Threading.Tasks;
using System;
using Xunit;

namespace Xania.IoC.RuntimeTests;

public class ScopeLifetimeTests
{
    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task InheritedScopedFactoryUsesTheRequestingLayerRegardlessOfLookupOrder(bool reverse)
    {
        var dependency = new ServiceKey<string, Scoped>();
        var service = new ServiceKey<ScopedService, Scoped>();
        var root = ServiceRegistry.Empty
            .Register(dependency.Bind(() => "root"))
            .Register(service.Bind(dependency, value => new ScopedService(value)));
        var left = root.Override(dependency, dependency.Bind(() => "left"));
        var right = root.Override(dependency, dependency.Bind(() => "right"));
        var firstLayer = reverse ? right : left;
        var secondLayer = reverse ? left : right;

        using var application = new LifetimeHost().CreateApplication();
        using var scope = application.CreateScope();
        var first = await scope.Resolve(firstLayer, service);
        var second = await scope.Resolve(secondLayer, service);

        Assert.Equal(reverse ? "right" : "left", first.Value);
        Assert.Equal(reverse ? "left" : "right", second.Value);
        Assert.NotSame(first, second);
        Assert.Same(first, await scope.Resolve(firstLayer, service));
        Assert.Same(second, await scope.Resolve(secondLayer, service));
        Assert.Equal("root", (await scope.Resolve(root, service)).Value);
    }

    [Fact]
    public async Task NestedScopeOwnsFreshInstancesAndSharesApplicationSingletons()
    {
        var singleton = new ServiceKey<ScopedService, Singleton>();
        var scoped = new ServiceKey<ScopedService, Scoped>();
        var applicationService = new ScopedService("application");
        var factory = scoped.Bind(singleton, value => new ScopedService(value.Value));
        var root = ServiceRegistry.Empty.Register(singleton.Bind(() => applicationService)).Register(factory);
        var child = root.Override(scoped, factory);

        using var application = new LifetimeHost().CreateApplication();
        using var outer = application.CreateScope();
        using var inner = outer.CreateScope();
        var outerInstance = await outer.Resolve(root, scoped);
        var innerInstance = await inner.Resolve(root, scoped);
        var overriddenInstance = await inner.Resolve(child, scoped);

        Assert.NotSame(outerInstance, innerInstance);
        Assert.NotSame(innerInstance, overriddenInstance);
        Assert.Same(innerInstance, await inner.Resolve(root, scoped));
        Assert.Same(overriddenInstance, await inner.Resolve(child, scoped));
        Assert.Same(applicationService, await outer.Resolve(root, singleton));
        Assert.Same(applicationService, await inner.Resolve(child, singleton));

        inner.Dispose();
        inner.Dispose();

        Assert.Equal(1, innerInstance.DisposeCount);
        Assert.Equal(1, overriddenInstance.DisposeCount);
        Assert.Equal(0, outerInstance.DisposeCount);
        Assert.Same(outerInstance, await outer.Resolve(root, scoped));
        await Assert.ThrowsAsync<ObjectDisposedException>(async () => await inner.Resolve(root, scoped));

        outer.Dispose();

        Assert.Equal(1, outerInstance.DisposeCount);
        Assert.Equal(0, applicationService.DisposeCount);
        application.Dispose();
        Assert.Equal(1, applicationService.DisposeCount);
    }

    [Fact]
    public async Task ScopedAliasLeavesDisposalOfSingletonToApplication()
    {
        var singleton = new ServiceKey<ScopedService, Singleton>();
        var scoped = new ServiceKey<ScopedService, Scoped>();
        var layer = ServiceRegistry.Empty
            .Register(singleton.Bind(() => new ScopedService("application")))
            .Register(scoped.Bind(singleton, value => value));

        using var application = new LifetimeHost().CreateApplication();
        using var outer = application.CreateScope();
        using var inner = outer.CreateScope();
        var instance = await inner.Resolve(layer, scoped);
        Assert.Same(instance, await outer.Resolve(layer, scoped));

        inner.Dispose();
        Assert.Equal(0, instance.DisposeCount);
        Assert.Same(instance, await outer.Resolve(layer, singleton));

        outer.Dispose();
        Assert.Equal(0, instance.DisposeCount);

        application.Dispose();
        Assert.Equal(1, instance.DisposeCount);
    }

    private sealed class ScopedService(string value) : IDisposable
    {
        public string Value { get; } = value;
        public int DisposeCount { get; private set; }

        public void Dispose() => DisposeCount++;
    }
}
