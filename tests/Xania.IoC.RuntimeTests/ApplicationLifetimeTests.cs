using System;
using System.Threading.Tasks;
using Xunit;

namespace Xania.IoC.RuntimeTests;

public class ApplicationLifetimeTests
{
    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task ConcurrentResolvesShareAnAttemptAndOnlySuccessIsCached(bool failFirstAttempt)
    {
        var timeout = TimeSpan.FromSeconds(10);
        var release = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        using var application = new LifetimeHost().CreateApplication();
        var key = new ServiceKey<object, Singleton>();
        var failure = new InvalidOperationException("First activation failed.");
        var attempts = 0;
        var registry = ServiceRegistry.Empty.Register(key.BindAsync(async () =>
        {
            if (++attempts == 1)
            {
                await release.Task;
                if (failFirstAttempt) throw failure;
            }
            return new object();
        }));

        var first = application.Resolve(registry, key).AsTask();
        var second = application.Resolve(registry, key).AsTask();
        Assert.False(first.IsCompleted);
        Assert.False(second.IsCompleted);
        Assert.Equal(1, attempts);
        Assert.Throws<InvalidOperationException>(application.Dispose);
        release.SetResult();

        if (failFirstAttempt)
        {
            Assert.Same(failure, await Assert.ThrowsAsync<InvalidOperationException>(() => first.WaitAsync(timeout)));
            Assert.Same(failure, await Assert.ThrowsAsync<InvalidOperationException>(() => second.WaitAsync(timeout)));
        }
        else
        {
            var firstValue = await first.WaitAsync(timeout);
            Assert.Same(firstValue, await second.WaitAsync(timeout));
            Assert.Same(firstValue, await application.Resolve(registry, key));
        }

        var cachedResolution = application.Resolve(registry, key);
        Assert.True(cachedResolution.IsCompletedSuccessfully);
        var cached = await cachedResolution;
        Assert.Same(cached, await application.Resolve(registry, key));
    }

    [Fact]
    public async Task InitializeActivatesOnlyTheSelectedSingletonAndItsDependencies()
    {
        var dependency = new ServiceKey<object, Singleton>();
        var selected = new ServiceKey<object, Singleton>();
        var unrelated = new ServiceKey<int, Singleton>();
        var value = new object();
        var dependencyActivations = 0;
        var selectedActivations = 0;
        var unrelatedActivations = 0;
        var registry = ServiceRegistry.Empty
            .Register(dependency.Bind(() =>
            {
                dependencyActivations++;
                return value;
            }))
            .Register(selected.Bind(dependency, resolved =>
            {
                selectedActivations++;
                return resolved;
            }))
            .Register(unrelated.Bind(() => ++unrelatedActivations));

        using var application = new LifetimeHost().CreateApplication();
        await application.Initialize(registry, selected);
        await application.Initialize(registry, selected);

        Assert.Equal(1, dependencyActivations);
        Assert.Equal(1, selectedActivations);
        Assert.Equal(0, unrelatedActivations);
        Assert.Same(value, await application.Resolve(registry, selected));
        Assert.Equal(1, selectedActivations);
        Assert.Equal(1, await application.Resolve(registry, unrelated));
    }

    [Fact]
    public async Task RegistrationAndApplicationCreationLeaveSingletonActivationLazy()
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

        var instance = await first.Resolve(child, key);
        Assert.Same(instance, await first.Resolve(root, key));
        Assert.Equal(1, activations);
        Assert.NotSame(instance, await second.Resolve(child, key));
        Assert.Equal(2, activations);
    }

    [Fact]
    public async Task InheritedSingletonUsesItsDefiningLayerWhenFirstRequestedFromAnOverride()
    {
        var dependency = new ServiceKey<object, Singleton>();
        var service = new ServiceKey<object, Singleton>();
        var root = ServiceRegistry.Empty
            .Register(dependency.Bind(() => new object()))
            .Register(service.Bind(dependency, value => value));
        var child = root.Override(dependency, dependency.Bind(() => new object()));

        using var application = new LifetimeHost().CreateApplication();
        var inherited = await application.Resolve(child, service);

        Assert.Same(await application.Resolve(root, dependency), inherited);
        Assert.Same(await application.Resolve(root, service), inherited);
        Assert.NotSame(await application.Resolve(child, dependency), inherited);
    }

    [Fact]
    public async Task ModulesCacheByRegistrationAndEachApplicationDisposesItsOwnInstances()
    {
        var key = new ServiceKey<TrackedService, Singleton>();
        var factory = key.Bind(() => new TrackedService());
        var firstModule = ServiceRegistry.Empty.Register(factory);
        var secondModule = firstModule.Override(key, factory);
        var host = new LifetimeHost();
        using var application = host.CreateApplication();
        using var otherApplication = host.CreateApplication();

        var first = await application.Resolve(firstModule, key);
        var second = await application.Resolve(secondModule, key);
        var other = await otherApplication.Resolve(secondModule, key);

        Assert.Same(first, await application.Resolve(firstModule, key));
        Assert.Same(second, await application.Resolve(secondModule, key));
        Assert.NotSame(first, second);
        Assert.NotSame(second, other);
        Assert.Equal(0, first.DisposeCount);
        Assert.Equal(0, second.DisposeCount);

        application.Dispose();
        application.Dispose();

        Assert.Equal(1, first.DisposeCount);
        Assert.Equal(1, second.DisposeCount);
        Assert.Equal(0, other.DisposeCount);
        await Assert.ThrowsAsync<ObjectDisposedException>(async () => await application.Resolve(firstModule, key));

        otherApplication.Dispose();
        Assert.Equal(1, other.DisposeCount);
    }

    private sealed class TrackedService : IDisposable
    {
        public int DisposeCount { get; private set; }

        public void Dispose() => DisposeCount++;
    }
}
