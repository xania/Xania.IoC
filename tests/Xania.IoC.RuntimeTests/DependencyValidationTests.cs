using System;
using System.Linq;
using Xunit;

namespace Xania.IoC.RuntimeTests;

public class DependencyValidationTests
{
    [Fact]
    public void MissingDependencyReportsPathWithExactKeysOriginsOverridesAndLifetimes()
    {
        var root = new ServiceKey<string, Transient>();
        var intermediate = new ServiceKey<int, Scoped>();
        var missing = new ServiceKey<int, Singleton>();
        var sameType = new ServiceKey<int, Singleton>();
        var original = ServiceRegistry.Empty.Register(intermediate.Bind(() => Fail<int>()));
        var firstOverride = original.Override(intermediate, intermediate.Bind(() => Fail<int>()));
        var secondOverride = firstOverride.Override(intermediate, intermediate.Bind(missing, _ => Fail<int>()));
        var registry = secondOverride.Register(sameType.Bind(() => Fail<int>()))
            .Register(root.Bind(intermediate, _ => Fail<string>()));

        var diagnostic = Assert.Single(registry.Validate());

        Assert.Equal(DependencyDiagnosticKind.MissingDependency, diagnostic.Kind);
        Assert.Equal(new ServiceKey[] { root, intermediate, missing }, diagnostic.Path.Select(entry => entry.Key));
        Assert.Equal(new[] { typeof(Transient), typeof(Scoped), typeof(Singleton) },
            diagnostic.Path.Select(entry => entry.Key.LifetimeType));
        Assert.Same(registry, Assert.Single(diagnostic.Path[0].RegistrationChain));
        Assert.Equal(new[] { secondOverride, firstOverride, original }, diagnostic.Path[1].RegistrationChain);
        Assert.Empty(diagnostic.Path[2].RegistrationChain);
    }

    [Fact]
    public void EffectiveOverrideCanIntroduceAndRepairACycle()
    {
        var first = new ServiceKey<int, Singleton>();
        var second = new ServiceKey<int, Singleton>();
        var original = ServiceRegistry.Empty.Register(first.Bind(() => Fail<int>()));
        var valid = original.Register(second.Bind(first, _ => Fail<int>()));
        var cyclic = valid.Override(first, first.Bind(second, _ => Fail<int>()));
        var repaired = cyclic.Override(first, first.Bind(() => Fail<int>()));

        var diagnostic = Assert.Single(cyclic.Validate());

        Assert.Equal(DependencyDiagnosticKind.Cycle, diagnostic.Kind);
        Assert.Equal(new ServiceKey[] { first, second, first }, diagnostic.Path.Select(entry => entry.Key));
        Assert.Equal(new[] { cyclic, original }, diagnostic.Path[2].RegistrationChain);
        Assert.Empty(valid.Validate());
        Assert.Empty(repaired.Validate());
        Assert.Empty(ServiceRegistry.Empty.Validate());
    }

    [Fact]
    public void SharedDependenciesPassAndBothFactoryArgumentsAreValidated()
    {
        var leaf = new ServiceKey<int, Singleton>();
        var branch = new ServiceKey<int, Scoped>();
        var root = new ServiceKey<int, Transient>();
        var registry = ServiceRegistry.Empty.Register(leaf.Bind(() => Fail<int>()))
            .Register(branch.Bind(leaf, _ => Fail<int>()))
            .Register(root.Bind(branch, leaf, (_, _) => Fail<int>()));

        Assert.Empty(registry.Validate());

        var missing = new ServiceKey<int, Singleton>();
        var invalid = registry.Override(root, root.Bind(branch, missing, (_, _) => Fail<int>()));
        var diagnostic = Assert.Single(invalid.Validate());
        Assert.Equal(new ServiceKey[] { root, missing }, diagnostic.Path.Select(entry => entry.Key));
    }

    private static T Fail<T>() => throw new InvalidOperationException("Validation must not activate factories.");
}
