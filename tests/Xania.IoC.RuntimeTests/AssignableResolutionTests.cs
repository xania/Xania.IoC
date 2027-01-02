using System.Threading.Tasks;
using System;
using System.Collections.Generic;
using System.Linq;
using Microsoft.Extensions.DependencyInjection;
using Xunit;

namespace Xania.IoC.RuntimeTests;

public class AssignableResolutionTests
{
    public class Base { }
    public sealed class Derived : Base { }
    public interface IHandler<in T> { }
    public interface IProducer<out T> { }
    public interface IInvariant<T> { }
    public interface IPair<T, out TResult> { }
    public interface IReversedPair<out TResult, T> { }
    public interface IVariantPair<out T, out TResult> { }
    public interface IInherited : IHandler<Base> { }
    public class Service : IInherited, IProducer<Derived>, IInvariant<Derived>,
        IProducer<int>, IProducer<IProducer<Derived>> { }

    [Fact]
    public void MicrosoftProviderDoesNotDiscoverVariance()
    {
        var service = new Service();
        using var provider = new ServiceCollection()
            .AddSingleton<IHandler<Base>>(service)
            .AddSingleton<IProducer<Derived>>(service)
            .BuildServiceProvider();

        Assert.Null(provider.GetService<IHandler<Derived>>());
        Assert.Null(provider.GetService<IProducer<Base>>());
        Assert.Empty(provider.GetServices<IHandler<Derived>>());
        Assert.Empty(provider.GetServices<IProducer<Base>>());
    }

    [Fact]
    public async Task ConcreteRegistrationUsesClrAssignabilityAndOriginalSingleton()
    {
        var original = new ServiceKey<Service, Singleton>();
        var layer = ServiceRegistry.Empty.Register(original.Bind(() => new Service()));
        using var application = new LifetimeHost().CreateApplication();
        var service = await application.Resolve(layer, original);

        Assert.Same(service, await application.Resolve(layer, ServiceKey<Service, Singleton>.ByType()));
        Assert.Same(service, await application.Resolve(layer, ServiceKey<IInherited, Singleton>.ByType()));
        Assert.Same(service, await application.Resolve(layer, ServiceKey<IHandler<Derived>, Singleton>.ByType()));
        Assert.Same(service, await application.Resolve(layer, ServiceKey<IProducer<Base>, Singleton>.ByType()));
        Assert.Same(service, await application.Resolve(layer, ServiceKey<IProducer<IProducer<Base>>, Singleton>.ByType()));
        Assert.Same(service, Assert.Single(await application.Resolve(layer, ServiceKey<IProducer<Base>, Singleton>.All())));
        Assert.Equal(ServiceResolutionKind.NotFound, layer.Inspect(ServiceKey<IInvariant<Base>, Singleton>.ByType()).Kind);
        Assert.Equal(ServiceResolutionKind.NotFound, layer.Inspect(ServiceKey<IProducer<ValueType>, Singleton>.ByType()).Kind);
        Assert.Equal(ServiceResolutionKind.NotFound, layer.Inspect(ServiceKey<IHandler<int>, Singleton>.ByType()).Kind);
    }

    [Fact]
    public async Task ExactWinsAcrossLayersInBothVarianceDirections()
    {
        var handler = new ServiceKey<IHandler<Derived>, Singleton>();
        var producer = new ServiceKey<IProducer<Base>, Singleton>();
        var fallbackHandler = new ServiceKey<IHandler<Base>, Singleton>();
        var fallbackProducer = new ServiceKey<IProducer<Derived>, Singleton>();
        var exact = new Service();
        var fallback = new Service();
        var nearest = new Service();
        var root = ServiceRegistry.Empty.Register(handler.Bind(() => exact)).Register(producer.Bind(() => exact));
        var child = root.Register(fallbackHandler.Bind(() => fallback)).Register(fallbackProducer.Bind(() => fallback));
        var newest = child.Register(new ServiceKey<IProducer<Base>, Singleton>().Bind(() => nearest));
        using var application = new LifetimeHost().CreateApplication();

        Assert.Same(exact, await application.Resolve(child, ServiceKey<IHandler<Derived>, Singleton>.ByType()));
        Assert.Same(exact, await application.Resolve(child, ServiceKey<IProducer<Base>, Singleton>.ByType()));
        Assert.Same(nearest, await application.Resolve(newest, ServiceKey<IProducer<Base>, Singleton>.ByType()));
        Assert.Same(fallback, await application.Resolve(child, fallbackProducer));

        var fallbackOnly = ServiceRegistry.Empty.Register(fallbackHandler.Bind(() => fallback))
            .Register(fallbackProducer.Bind(() => fallback));
        Assert.Same(fallback, await application.Resolve(fallbackOnly, ServiceKey<IHandler<Derived>, Singleton>.ByType()));
        Assert.Same(fallback, await application.Resolve(fallbackOnly, ServiceKey<IProducer<Base>, Singleton>.ByType()));
        var nearerFallback = fallbackOnly.Register(new ServiceKey<Service, Singleton>().Bind(() => nearest));
        Assert.Same(nearest, await application.Resolve(nearerFallback, ServiceKey<IProducer<Base>, Singleton>.ByType()));
        var missing = ServiceKey<IInvariant<Base>, Singleton>.ByType();
        Assert.Equal(ServiceResolutionKind.NotFound, fallbackOnly.Inspect(missing).Kind);
        await Assert.ThrowsAsync<InvalidOperationException>(async () => await application.Resolve(fallbackOnly, missing));
    }

    [Fact]
    public async Task CollectionsIncludeEffectiveRegistrationsInLayerOrder()
    {
        var first = new ServiceKey<Service, Singleton>();
        var second = new ServiceKey<Service, Singleton>();
        var third = new ServiceKey<IProducer<Base>, Scoped>();
        var firstValue = new Service();
        var secondValue = new Service();
        var thirdValue = new Service();
        var root = ServiceRegistry.Empty.Register(first.Bind(() => throw new InvalidOperationException()))
            .Register(second.Bind(() => secondValue));
        var child = root.Register(third.Bind(() => thirdValue)).Override(first, first.Bind(() => firstValue));
        var lookup = ServiceKey<IProducer<Base>, Scoped>.All();
        using var application = new LifetimeHost().CreateApplication();
        using var scope = application.CreateScope();

        var selection = child.Inspect(lookup);
        Assert.Equal(new object[] { first, third, second }, selection.Candidates.Select(candidate => candidate.RegistrationIdentity));
        Assert.Equal(new IProducer<Base>[] { firstValue, thirdValue, secondValue }, await scope.Resolve(child, lookup));
        Assert.Empty(await scope.Resolve(ServiceRegistry.Empty, lookup));
    }

    [Fact]
    public async Task CompatibleDependenciesUseOriginalScopeAndTransientOwnership()
    {
        var scoped = new ServiceKey<Service, Scoped>();
        var transient = new ServiceKey<DisposableService, Transient>();
        var consumer = new ServiceKey<Consumer, Transient>();
        var lookup = ServiceKey<IHandler<Derived>, Transient>.All();
        var root = ServiceRegistry.Empty.Register(scoped.Bind(() => new Service()))
            .Register(transient.Bind(() => new DisposableService()));
        var child = root.Register(consumer.Bind(lookup, handlers => new Consumer(handlers)));
        using var application = new LifetimeHost().CreateApplication();
        using var scope = application.CreateScope();
        using var otherScope = application.CreateScope();
        using var first = await scope.ResolveOwned(child, consumer);
        using var second = await scope.ResolveOwned(child, consumer);

        Assert.Empty(child.Validate());
        Assert.Same(await scope.Resolve(child, scoped), first.Value.Handlers[1]);
        Assert.Same(first.Value.Handlers[1], await scope.Resolve(child, ServiceKey<IHandler<Derived>, Scoped>.ByType()));
        Assert.NotSame(await scope.Resolve(root, scoped), first.Value.Handlers[1]);
        Assert.NotSame(await otherScope.Resolve(child, scoped), first.Value.Handlers[1]);
        var owned = Assert.IsType<DisposableService>(first.Value.Handlers[0]);
        Assert.NotSame(owned, second.Value.Handlers[0]);
        first.Dispose();
        Assert.True(owned.Disposed);
        Assert.False(Assert.IsType<DisposableService>(second.Value.Handlers[0]).Disposed);
    }

    [Fact]
    public async Task DisposableStructProjectionsPreserveCachedBoxesAndOwnership()
    {
        var singleton = new ServiceKey<DisposableValue, Singleton>();
        var scoped = new ServiceKey<DisposableValue, Scoped>();
        var singletonLookup = ServiceKey<IDisposable, Singleton>.ByType();
        var scopedLookup = ServiceKey<IDisposable, Scoped>.ByType();
        var forward = new ServiceKey<IDisposable, Scoped>();
        var singletonDisposals = 0;
        var scopedDisposals = 0;
        var layer = ServiceRegistry.Empty
            .Register(singleton.Bind(() => new DisposableValue(() => singletonDisposals++)))
            .Register(scoped.Bind(() => new DisposableValue(() => scopedDisposals++)));
        var child = layer.Register(forward.Bind(singletonLookup, value => value));
        using var application = new LifetimeHost().CreateApplication();
        using var scope = application.CreateScope();

        var singletonBox = await application.Resolve(child, singletonLookup);
        Assert.Same(singletonBox, await application.Resolve(child, ServiceKey<object, Singleton>.ByType()));
        Assert.Same(singletonBox, await scope.Resolve(child, forward));
        var scopedBox = await scope.Resolve(layer, scopedLookup);
        Assert.Same(scopedBox, await scope.Resolve(layer, scopedLookup));
        Assert.Same(scopedBox, await scope.Resolve(layer, ServiceKey<object, Scoped>.ByType()));
        Assert.Collection(await scope.Resolve(layer, ServiceKey<IDisposable, Scoped>.All()),
            value => Assert.Same(scopedBox, value), value => Assert.Same(singletonBox, value));

        scope.Dispose();
        Assert.Equal(1, scopedDisposals);
        Assert.Equal(0, singletonDisposals);
        application.Dispose();
        Assert.Equal(1, singletonDisposals);
        Assert.Equal(1, scopedDisposals);
    }

    [Fact]
    public void InvalidVarianceDirectionsAreNotInferredFromRuntimeValues()
    {
        var handler = new ServiceKey<IHandler<Derived>, Singleton>();
        var producer = new ServiceKey<IProducer<Base>, Singleton>();
        var value = new ServiceKey<IProducer<int>, Singleton>();
        var service = new Service();
        var layer = ServiceRegistry.Empty.Register(handler.Bind(() => service))
            .Register(producer.Bind(() => service)).Register(value.Bind(() => service));

        Assert.Equal(ServiceResolutionKind.NotFound, layer.Inspect(ServiceKey<IHandler<Base>, Singleton>.ByType()).Kind);
        Assert.Equal(ServiceResolutionKind.NotFound, layer.Inspect(ServiceKey<IProducer<Derived>, Singleton>.ByType()).Kind);
        Assert.Equal(ServiceResolutionKind.NotFound, layer.Inspect(ServiceKey<IProducer<ValueType>, Singleton>.ByType()).Kind);
        Assert.Single(layer.Inspect(ServiceKey<IProducer<Base>, Singleton>.All()).Candidates);
    }

    public class Parent<T> : IProducer<IReadOnlyList<T>> { }
    public sealed class Child<T> : Parent<T> where T : class { }
    public sealed class Template<T> : IOpenGenericFactory<Child<T>, Scoped> where T : class
    {
        public ServiceFactory<Child<T>, Scoped> Bind(ServiceKey<Child<T>, Scoped> key) =>
            key.Bind(() => new Child<T>());
    }

    public sealed class MultipleShapes<T> : IProducer<T>, IProducer<IReadOnlyList<T>> { }

    public sealed class MultipleShapesTemplate<T> : IOpenGenericFactory<MultipleShapes<T>, Scoped>
    {
        public MultipleShapesTemplate() => throw new InvalidOperationException("Inspection must not bind templates.");

        public ServiceFactory<MultipleShapes<T>, Scoped> Bind(ServiceKey<MultipleShapes<T>, Scoped> key) =>
            key.Bind(() => new MultipleShapes<T>());
    }

    [Fact]
    public void AmbiguityReportsOriginalCandidatesWithoutActivation()
    {
        var family = new OpenGenericKey<Scoped>(typeof(MultipleShapes<>));
        var request = ServiceKey<IProducer<IReadOnlyList<Derived>>, Scoped>.ByType();
        var layer = ServiceRegistry.Empty.Register(family, typeof(MultipleShapesTemplate<>));
        var result = layer.Inspect(request);

        Assert.Equal(ServiceResolutionKind.Ambiguous, result.Kind);
        Assert.Equal(typeof(IProducer<IReadOnlyList<Derived>>), result.RequestedType);
        Assert.Equal(2, result.Candidates.Count);
        Assert.Contains(result.Candidates, candidate => candidate.ServiceType == typeof(MultipleShapes<Derived>));
        Assert.Contains(result.Candidates, candidate => candidate.ServiceType == typeof(MultipleShapes<IReadOnlyList<Derived>>));
        Assert.All(result.Candidates, candidate =>
        {
            Assert.Same(layer, candidate.Registration);
            Assert.Same(family, candidate.RegistrationIdentity);
        });

        var consumer = new ServiceKey<object, Scoped>();
        var graph = layer.Register(consumer.Bind(request, value => value));
        var diagnostic = Assert.Single(graph.Validate());
        Assert.Equal(DependencyDiagnosticKind.AmbiguousDependency, diagnostic.Kind);
        Assert.Equal(ServiceResolutionKind.Ambiguous, diagnostic.Resolution.Kind);
        Assert.Equal(result.Candidates.Select(candidate => candidate.ServiceType),
            diagnostic.Resolution.Candidates.Select(candidate => candidate.ServiceType));
        Assert.Collection(diagnostic.Path,
            entry =>
            {
                Assert.Same(consumer, entry.Key);
                Assert.Same(graph, Assert.Single(entry.RegistrationChain));
            },
            entry =>
            {
                Assert.Same(request, entry.Key);
                Assert.Empty(entry.RegistrationChain);
            });
    }

    public sealed class Adapter<T> : IPair<T, Base> { }

    public sealed class AdapterTemplate<T> : IOpenGenericFactory<Adapter<T>, Scoped>
    {
        public ServiceFactory<Adapter<T>, Scoped> Bind(ServiceKey<Adapter<T>, Scoped> key) =>
            key.Bind(() => new Adapter<T>());
    }

    [Fact]
    public async Task OpenLookupInfersParametersAlongsideFixedCovariantArguments()
    {
        var family = new OpenGenericKey<Scoped>(typeof(Adapter<>));
        var layer = ServiceRegistry.Empty.Register(family, typeof(AdapterTemplate<>));
        using var application = new LifetimeHost().CreateApplication();
        using var scope = application.CreateScope();
        var original = await scope.Resolve(layer, family.Close<Adapter<string>>());

        Assert.Same(original, await scope.Resolve(layer, ServiceKey<IPair<string, object>, Scoped>.ByType()));
        Assert.Same(original, Assert.Single(await scope.Resolve(layer, ServiceKey<IPair<string, object>, Scoped>.All())));
        Assert.Equal(ServiceResolutionKind.NotFound,
            layer.Inspect(ServiceKey<IPair<string, Derived>, Scoped>.ByType()).Kind);
        Assert.Empty(await scope.Resolve(layer, ServiceKey<IPair<string, Derived>, Scoped>.All()));
    }

    public sealed class Echo<T> : IPair<T, T>, IReversedPair<T, T>, IVariantPair<T, T> { }

    public sealed class EchoTemplate<T> : IOpenGenericFactory<Echo<T>, Scoped>
    {
        public ServiceFactory<Echo<T>, Scoped> Bind(ServiceKey<Echo<T>, Scoped> key) =>
            key.Bind(() => new Echo<T>());
    }

    [Fact]
    public async Task OpenLookupUsesInvariantBindingBeforeRepeatedCovariantArguments()
    {
        var family = new OpenGenericKey<Scoped>(typeof(Echo<>));
        var layer = ServiceRegistry.Empty.Register(family, typeof(EchoTemplate<>));
        using var application = new LifetimeHost().CreateApplication();
        using var scope = application.CreateScope();
        var original = await scope.Resolve(layer, family.Close<Echo<string>>());

        Assert.Same(original, await scope.Resolve(layer, ServiceKey<IPair<string, object>, Scoped>.ByType()));
        Assert.Same(original, Assert.Single(await scope.Resolve(layer, ServiceKey<IPair<string, object>, Scoped>.All())));
        Assert.Same(original, await scope.Resolve(layer, ServiceKey<IReversedPair<object, string>, Scoped>.ByType()));
        Assert.Same(original, Assert.Single(await scope.Resolve(layer, ServiceKey<IReversedPair<object, string>, Scoped>.All())));

        Assert.Equal(ServiceResolutionKind.NotFound,
            layer.Inspect(ServiceKey<IPair<object, string>, Scoped>.ByType()).Kind);
        Assert.Empty(await scope.Resolve(layer, ServiceKey<IPair<object, string>, Scoped>.All()));
        Assert.Equal(ServiceResolutionKind.NotFound,
            layer.Inspect(ServiceKey<IReversedPair<string, object>, Scoped>.ByType()).Kind);
        Assert.Empty(await scope.Resolve(layer, ServiceKey<IReversedPair<string, object>, Scoped>.All()));
    }

    [Fact]
    public void RepeatedVariantArgumentsWithoutAnInvariantAnchorDoNotChooseArbitrarily()
    {
        var family = new OpenGenericKey<Scoped>(typeof(Echo<>));
        var layer = ServiceRegistry.Empty.Register(family, typeof(EchoTemplate<>));

        Assert.Equal(ServiceResolutionKind.NotFound,
            layer.Inspect(ServiceKey<IVariantPair<string, object>, Scoped>.ByType()).Kind);
        Assert.Equal(ServiceResolutionKind.Resolved,
            layer.Inspect(ServiceKey<IVariantPair<string, string>, Scoped>.ByType()).Kind);
    }

    [Fact]
    public async Task OpenLookupClosesNestedInheritedShapesAndHonorsConstraints()
    {
        var family = new OpenGenericKey<Scoped>(typeof(Child<>));
        var layer = ServiceRegistry.Empty.Register(family, typeof(Template<>));
        using var application = new LifetimeHost().CreateApplication();
        using var scope = application.CreateScope();
        var exact = await scope.Resolve(layer, ServiceKey<Child<Derived>, Scoped>.ByType());

        Assert.Same(exact, await scope.Resolve(layer, ServiceKey<Parent<Derived>, Scoped>.ByType()));
        Assert.Same(exact, await scope.Resolve(layer, ServiceKey<IProducer<IReadOnlyList<Derived>>, Scoped>.ByType()));
        Assert.Same(exact, await scope.Resolve(layer, family.Close<Child<Derived>>()));
        Assert.Equal(ServiceResolutionKind.NotFound,
            layer.Inspect(ServiceKey<IProducer<IReadOnlyList<int>>, Scoped>.ByType()).Kind);
    }

    [Fact]
    public async Task IncompatibleOpenFamilyDoesNotHideParentExactMatch()
    {
        var exact = new ServiceKey<Child<Derived>, Scoped>();
        var expected = new Child<Derived>();
        var layer = ServiceRegistry.Empty.Register(exact.Bind(() => expected))
            .Register(new OpenGenericKey<Scoped>(typeof(Span<>)), typeof(Template<>));
        using var application = new LifetimeHost().CreateApplication();
        using var scope = application.CreateScope();

        Assert.Same(expected, await scope.Resolve(layer, ServiceKey<Child<Derived>, Scoped>.ByType()));
    }

    private sealed record Consumer(IReadOnlyList<IHandler<Derived>> Handlers);

    private readonly struct DisposableValue(Action dispose) : IDisposable
    {
        public void Dispose() => dispose();
    }

    private sealed class DisposableService : Service, IDisposable
    {
        public bool Disposed { get; private set; }
        public void Dispose() => Disposed = true;
    }
}
