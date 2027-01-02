using System.Threading.Tasks;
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
    public async Task EffectiveSingletonOverrideDoesNotIntroduceAFalseCycle()
    {
        var first = new ServiceKey<int, Singleton>();
        var second = new ServiceKey<int, Singleton>();
        var original = ServiceRegistry.Empty.Register(first.Bind(() => 1));
        var valid = original.Register(second.Bind(first, value => value + 1));
        var overridden = valid.Override(first, first.Bind(second, value => value + 1));
        Assert.Empty(overridden.Validate());
        using var application = new LifetimeHost().CreateApplication();
        Assert.Equal(3, await application.Resolve(overridden, first));
        Assert.Equal(2, await application.Resolve(overridden, second));
    }

    [Fact]
    public async Task SingletonValidationRejectsDependenciesRegisteredOnlyInChildLayers()
    {
        var first = new ServiceKey<int, Singleton>();
        var later = new ServiceKey<int, Singleton>();
        var ancestor = ServiceRegistry.Empty.Register(first.Bind(later, value => value));
        var child = ancestor.Register(later.Bind(() => 2));
        var diagnostic = Assert.Single(child.Validate());
        Assert.Equal(DependencyDiagnosticKind.MissingDependency, diagnostic.Kind);
        Assert.Equal(new ServiceKey[] { first, later }, diagnostic.Path.Select(entry => entry.Key));
        Assert.Empty(diagnostic.Path[1].RegistrationChain);
        using var application = new LifetimeHost().CreateApplication();
        await Assert.ThrowsAsync<InvalidOperationException>(async () => await application.Resolve(child, first));
        var repaired = child.Override(first, first.Bind(later, value => value));
        Assert.Empty(repaired.Validate());
        Assert.Equal(2, await application.Resolve(repaired, first));
    }

    [Fact]
    public void EffectiveOverrideCanIntroduceAndRepairARealTransientCycle()
    {
        var first = new ServiceKey<int, Transient>();
        var second = new ServiceKey<int, Transient>();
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
    public async Task SingletonSelfDependencyRemainsACycle()
    {
        var key = new ServiceKey<int, Singleton>();
        var registry = ServiceRegistry.Empty.Register(key.Bind(key, value => value));
        var diagnostic = Assert.Single(registry.Validate());
        Assert.Equal(DependencyDiagnosticKind.Cycle, diagnostic.Kind);
        using var application = new LifetimeHost().CreateApplication();
        await Assert.ThrowsAsync<InvalidOperationException>(async () => await application.Resolve(registry, key));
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
