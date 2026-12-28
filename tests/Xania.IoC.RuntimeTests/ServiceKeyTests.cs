using System;
using System.Collections.Generic;
using Xunit;

namespace Xania.IoC.RuntimeTests;

public class ServiceKeyTests
{
    [Fact]
    public void SameTypeAndLifetimeSupplyDistinctValuesInDeclarationOrder()
    {
        var source = new ServiceKey<string, Scoped>();
        var destination = new ServiceKey<string, Scoped>();
        var route = new ServiceKey<string, Scoped>();
        var resolver = new Values();
        resolver.Add(source.Bind(() => "Amsterdam"));
        resolver.Add(destination.Bind(() => "Utrecht"));

        var factory = route.Bind(destination, source, (from, to) => $"{from} to {to}");

        Assert.Same(route, factory.Key);
        Assert.Equal("Utrecht to Amsterdam", factory.Activate(resolver));
    }

    [Fact]
    public void DeclaredDependenciesCanBeInspectedWithoutActivation()
    {
        var source = new ServiceKey<string, Singleton>();
        var destination = new ServiceKey<string, Scoped>();
        var route = new ServiceKey<string, Scoped>();
        var activations = 0;
        var noDependencies = route.Bind(() => { activations++; return ""; });
        var oneDependency = route.Bind(source, x => { activations++; return x; });
        var twoDependencies = route.Bind(destination, source, (x, y) => { activations++; return x + y; });

        Assert.Empty(noDependencies.Dependencies);
        Assert.Same(source, Assert.Single(oneDependency.Dependencies));
        Assert.Collection(twoDependencies.Dependencies,
            first => Assert.Same(destination, first),
            second => Assert.Same(source, second));
        Assert.NotSame(source, destination);
        Assert.Equal(typeof(string), source.ServiceType);
        Assert.Equal(typeof(Singleton), source.LifetimeType);
        Assert.Equal(typeof(Scoped), destination.LifetimeType);
        Assert.Same(route, twoDependencies.Key);
        Assert.Equal(0, activations);
    }

    [Fact]
    public void DependenciesPreserveRepeatedKeysAndCannotBeMutatedThroughList()
    {
        var key = new ServiceKey<int, Singleton>();
        var consumer = new ServiceKey<int, Singleton>();
        var factory = consumer.Bind(key, key, (x, y) => x + y);
        var list = Assert.IsAssignableFrom<IList<ServiceKey>>(factory.Dependencies);

        Assert.True(list.IsReadOnly);
        Assert.Throws<NotSupportedException>(() => list[0] = consumer);
        Assert.Throws<NotSupportedException>(() => list.Add(consumer));
        Assert.Throws<NotSupportedException>(() => list.Clear());
        Assert.Collection(factory.Dependencies, first => Assert.Same(key, first), second => Assert.Same(key, second));
    }

    private sealed class Values : IResolver<Scoped>
    {
        private readonly Dictionary<object, object> values = new();

        public void Add(ServiceFactory<string, Scoped> factory) =>
            values.Add(factory.Key, factory.Activate(this));

        public T Resolve<T, TDependencyLifetime>(ServiceKey<T, TDependencyLifetime> key)
            where TDependencyLifetime : Scoped => (T)values[key];
    }
}
