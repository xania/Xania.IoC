using System.Threading.Tasks;
using System;
using System.Collections.Generic;
using Xunit;

namespace Xania.IoC.RuntimeTests;

public class ServiceKeyTests
{
    [Fact]
    public async Task SameTypeAndLifetimeSupplyDistinctValuesInDeclarationOrder()
    {
        var source = new ServiceKey<string, Scoped>();
        var destination = new ServiceKey<string, Scoped>();
        var route = new ServiceKey<string, Scoped>();
        var resolver = new Values();
        await resolver.Add(source.Bind(() => "Amsterdam"));
        await resolver.Add(destination.Bind(() => "Utrecht"));

        var factory = route.Bind(destination, source, (from, to) => $"{from} to {to}");

        Assert.Same(route, factory.Key);
        Assert.Equal("Utrecht to Amsterdam", await factory.Activate(resolver));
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
    public void DependenciesPreserveRepeatedKeysWithoutExposingMutableCollection()
    {
        var key = new ServiceKey<int, Singleton>();
        var consumer = new ServiceKey<int, Singleton>();
        var factory = consumer.Bind(key, key, (x, y) => x + y);
        Assert.False(factory.Dependencies is IList<ServiceKey>);
        Assert.False(factory.Dependencies is System.Collections.ICollection);
        Assert.Equal(2, factory.Dependencies.Count);
        Assert.Same(key, factory.Dependencies[0]);
        Assert.Collection(factory.Dependencies, first => Assert.Same(key, first), second => Assert.Same(key, second));
    }

    private sealed class Values : IResolver<Scoped>
    {
        private readonly Dictionary<object, object> values = new();

        public async Task Add(ServiceFactory<string, Scoped> factory) =>
            values.Add(factory.Key, await factory.Activate(this));

        public ValueTask<T> Resolve<T, TDependencyLifetime>(ServiceKey<T, TDependencyLifetime> key)
            where TDependencyLifetime : Scoped => new ValueTask<T>((T)values[key]);
    }
}
