using System;
using Xunit;

namespace Xania.IoC.RuntimeTests;

public class ScopeLifetimeTests
{
    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public void InheritedScopedFactoryUsesTheRequestingLayerRegardlessOfLookupOrder(bool reverse)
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
        var first = scope.Resolve(firstLayer, service);
        var second = scope.Resolve(secondLayer, service);

        Assert.Equal(reverse ? "right" : "left", first.Value);
        Assert.Equal(reverse ? "left" : "right", second.Value);
        Assert.NotSame(first, second);
        Assert.Same(first, scope.Resolve(firstLayer, service));
        Assert.Same(second, scope.Resolve(secondLayer, service));
        Assert.Equal("root", scope.Resolve(root, service).Value);
    }

    [Fact]
    public void NestedScopeOwnsFreshInstancesAndSharesApplicationSingletons()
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
        var outerInstance = outer.Resolve(root, scoped);
        var innerInstance = inner.Resolve(root, scoped);
        var overriddenInstance = inner.Resolve(child, scoped);

        Assert.NotSame(outerInstance, innerInstance);
        Assert.NotSame(innerInstance, overriddenInstance);
        Assert.Same(innerInstance, inner.Resolve(root, scoped));
        Assert.Same(overriddenInstance, inner.Resolve(child, scoped));
        Assert.Same(applicationService, outer.Resolve(root, singleton));
        Assert.Same(applicationService, inner.Resolve(child, singleton));

        inner.Dispose();
        inner.Dispose();

        Assert.Equal(1, innerInstance.DisposeCount);
        Assert.Equal(1, overriddenInstance.DisposeCount);
        Assert.Equal(0, outerInstance.DisposeCount);
        Assert.Same(outerInstance, outer.Resolve(root, scoped));
        Assert.Throws<ObjectDisposedException>(() => inner.Resolve(root, scoped));

        outer.Dispose();

        Assert.Equal(1, outerInstance.DisposeCount);
        Assert.Equal(0, applicationService.DisposeCount);
        application.Dispose();
        Assert.Equal(1, applicationService.DisposeCount);
    }

    [Fact]
    public void ScopedAliasLeavesDisposalOfSingletonToApplication()
    {
        var singleton = new ServiceKey<ScopedService, Singleton>();
        var scoped = new ServiceKey<ScopedService, Scoped>();
        var layer = ServiceRegistry.Empty
            .Register(singleton.Bind(() => new ScopedService("application")))
            .Register(scoped.Bind(singleton, value => value));

        using var application = new LifetimeHost().CreateApplication();
        using var outer = application.CreateScope();
        using var inner = outer.CreateScope();
        var instance = inner.Resolve(layer, scoped);
        Assert.Same(instance, outer.Resolve(layer, scoped));

        inner.Dispose();
        Assert.Equal(0, instance.DisposeCount);
        Assert.Same(instance, outer.Resolve(layer, singleton));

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
