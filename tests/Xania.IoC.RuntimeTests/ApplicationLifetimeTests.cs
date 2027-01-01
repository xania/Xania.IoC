using System;
using System.Threading;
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
        using var entered = new ManualResetEventSlim();
        using var release = new ManualResetEventSlim();
        using var application = new LifetimeHost().CreateApplication();
        var key = new ServiceKey<object, Singleton>();
        var failure = new InvalidOperationException("First activation failed.");
        var firstCallerName = Guid.NewGuid().ToString("N");
        var registry = ServiceRegistry.Empty.Register(key.Bind(() =>
        {
            if (Thread.CurrentThread.Name == firstCallerName)
            {
                entered.Set();
                Assert.True(release.Wait(timeout));
                if (failFirstAttempt)
                    throw failure;
            }

            return new object();
        }));

        var firstCompletion = new TaskCompletionSource<object>(TaskCreationOptions.RunContinuationsAsynchronously);
        var firstCaller = new Thread(() =>
        {
            try
            {
                firstCompletion.SetResult(application.Resolve(registry, key));
            }
            catch (Exception exception)
            {
                firstCompletion.SetException(exception);
            }
        }) { Name = firstCallerName, IsBackground = true };
        firstCaller.Start();
        var first = firstCompletion.Task;
        var waiterStarted = new TaskCompletionSource<Thread>(TaskCreationOptions.RunContinuationsAsynchronously);
        Task<object> second;
        try
        {
            Assert.True(entered.Wait(timeout));
            second = Task.Factory.StartNew(() =>
            {
                waiterStarted.SetResult(Thread.CurrentThread);
                return application.Resolve(registry, key);
            }, CancellationToken.None, TaskCreationOptions.LongRunning, TaskScheduler.Default);

            var waiter = await waiterStarted.Task.WaitAsync(timeout);
            Assert.True(SpinWait.SpinUntil(
                () => (waiter.ThreadState & ThreadState.WaitSleepJoin) != 0 || second.IsCompleted, timeout));
            Assert.False(second.IsCompleted);
        }
        finally
        {
            release.Set();
        }

        if (failFirstAttempt)
        {
            Assert.Same(failure, await Assert.ThrowsAsync<InvalidOperationException>(() => first.WaitAsync(timeout)));
            Assert.Same(failure, await Assert.ThrowsAsync<InvalidOperationException>(() => second.WaitAsync(timeout)));
        }
        else
        {
            var firstValue = await first.WaitAsync(timeout);
            Assert.Same(firstValue, await second.WaitAsync(timeout));
            Assert.Same(firstValue, application.Resolve(registry, key));
        }

        var cached = application.Resolve(registry, key);
        Assert.Same(cached, application.Resolve(registry, key));
    }

    [Fact]
    public void InitializeActivatesOnlyTheSelectedSingletonAndItsDependencies()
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
        application.Initialize(registry, selected);
        application.Initialize(registry, selected);

        Assert.Equal(1, dependencyActivations);
        Assert.Equal(1, selectedActivations);
        Assert.Equal(0, unrelatedActivations);
        Assert.Same(value, application.Resolve(registry, selected));
        Assert.Equal(1, selectedActivations);
        Assert.Equal(1, application.Resolve(registry, unrelated));
    }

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
