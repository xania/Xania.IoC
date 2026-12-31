using System;
using Xunit;

namespace Xania.IoC.RuntimeTests;

public class ApplicationLifetimeTests
{
    [Fact]
    public void RegistrationAndApplicationCreationLeaveSingletonActivationLazy()
    {
        var key = new ServiceKey<object, Singleton>();
        var host = new LifetimeHost();
        var activations = 0;
        var root = ServiceRegistry.Empty.Register(key.Bind(() =>
        {
            activations++;
            return new object();
        }));
        var child = root.Register(new ServiceKey<int, Transient>().Bind(() => 1));
        Assert.Equal(0, activations);

        using var first = host.CreateApplication();
        using var second = host.CreateApplication();
        Assert.Equal(0, activations);

        var instance = first.Resolve(child, key);
        Assert.Same(instance, first.Resolve(root, key));
        Assert.Equal(1, activations);
        Assert.NotSame(instance, second.Resolve(child, key));
        Assert.Equal(2, activations);
    }

    [Fact]
    public void InheritedSingletonUsesItsDefiningLayerWhenFirstRequestedFromAnOverride()
    {
        var dependency = new ServiceKey<object, Singleton>();
        var service = new ServiceKey<object, Singleton>();
        var root = ServiceRegistry.Empty
            .Register(dependency.Bind(() => new object()))
            .Register(service.Bind(dependency, value => value));
        var child = root.Override(dependency, dependency.Bind(() => new object()));

        using var application = new LifetimeHost().CreateApplication();
        var inherited = application.Resolve(child, service);

        Assert.Same(application.Resolve(root, dependency), inherited);
        Assert.Same(application.Resolve(root, service), inherited);
        Assert.NotSame(application.Resolve(child, dependency), inherited);
    }

    [Fact]
    public void ModulesCacheByRegistrationAndEachApplicationDisposesItsOwnInstances()
    {
        var key = new ServiceKey<TrackedService, Singleton>();
        var factory = key.Bind(() => new TrackedService());
        var firstModule = ServiceRegistry.Empty.Register(factory);
        var secondModule = firstModule.Override(key, factory);
        var host = new LifetimeHost();
        using var application = host.CreateApplication();
        using var otherApplication = host.CreateApplication();

        var first = application.Resolve(firstModule, key);
        var second = application.Resolve(secondModule, key);
        var other = otherApplication.Resolve(secondModule, key);

        Assert.Same(first, application.Resolve(firstModule, key));
        Assert.Same(second, application.Resolve(secondModule, key));
        Assert.NotSame(first, second);
        Assert.NotSame(second, other);
        Assert.Equal(0, first.DisposeCount);
        Assert.Equal(0, second.DisposeCount);

        application.Dispose();
        application.Dispose();

        Assert.Equal(1, first.DisposeCount);
        Assert.Equal(1, second.DisposeCount);
        Assert.Equal(0, other.DisposeCount);
        Assert.Throws<ObjectDisposedException>(() => application.Resolve(firstModule, key));

        otherApplication.Dispose();
        Assert.Equal(1, other.DisposeCount);
    }

    private sealed class TrackedService : IDisposable
    {
        public int DisposeCount { get; private set; }

        public void Dispose() => DisposeCount++;
    }
}
