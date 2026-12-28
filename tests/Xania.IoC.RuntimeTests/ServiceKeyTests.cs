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

    private sealed class Values : IResolver<Scoped>
    {
        private readonly Dictionary<object, object> values = new();

        public void Add(ServiceFactory<string, Scoped> factory) =>
            values.Add(factory.Key, factory.Activate(this));

        public T Resolve<T, TDependencyLifetime>(ServiceKey<T, TDependencyLifetime> key)
            where TDependencyLifetime : Scoped => (T)values[key];
    }
}
