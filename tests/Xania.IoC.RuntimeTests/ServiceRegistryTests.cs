using System;
using Xunit;

namespace Xania.IoC.RuntimeTests;

public class ServiceRegistryTests
{
    [Fact]
    public void DeepDescendantsShareTheirParentsAndInheritRegistrations()
    {
        var key = new ServiceKey<string, Singleton>();
        var factory = key.Bind(() => throw new InvalidOperationException("Lookup must not activate factories."));
        var registry = ServiceRegistry.Empty.Register(factory);

        for (var depth = 0; depth < 1024; depth++)
        {
            var child = registry.Register(new ServiceKey<int, Transient>().Bind(() => 1));
            Assert.Same(registry, child.Parent);
            registry = child;
        }

        Assert.True(registry.TryGetFactory(key, out var inherited));
        Assert.Same(factory, inherited);
        Assert.False(registry.TryGetFactory(new ServiceKey<string, Singleton>(), out _));
    }

    [Fact]
    public void OverrideIsVisibleToDescendantsAndLeavesAncestorsAndSiblingsUnchanged()
    {
        var key = new ServiceKey<string, Scoped>();
        var original = key.Bind(() => "original");
        var replacement = key.Bind(() => "replacement");
        var ancestor = ServiceRegistry.Empty.Register(original);
        var sibling = ancestor.Register(new ServiceKey<string, Scoped>().Bind(() => "another service"));
        var overridden = ancestor.Override(key, replacement);
        var descendant = overridden.Register(new ServiceKey<int, Singleton>().Bind(() => 1));

        Assert.Same(ancestor, overridden.Parent);
        Assert.True(overridden.TryGetFactory(key, out var local));
        Assert.Same(replacement, local);
        Assert.True(descendant.TryGetFactory(key, out var inherited));
        Assert.Same(replacement, inherited);
        Assert.True(ancestor.TryGetFactory(key, out var ancestorFactory));
        Assert.Same(original, ancestorFactory);
        Assert.True(sibling.TryGetFactory(key, out var siblingFactory));
        Assert.Same(original, siblingFactory);
    }

    [Fact]
    public void RegistrationRejectsDuplicatesAndImplicitReplacementInDescendants()
    {
        var key = new ServiceKey<string, Singleton>();
        var factory = key.Bind(() => "original");
        var registry = ServiceRegistry.Empty.Register(factory);
        var descendant = registry.Register(new ServiceKey<int, Scoped>().Bind(() => 1));

        Assert.Throws<InvalidOperationException>(() => registry.Register(factory));
        Assert.Throws<InvalidOperationException>(() => descendant.Register(key.Bind(() => "replacement")));
    }

    [Fact]
    public void OverrideRequiresAnExistingKeyAndAFactoryBoundToThatExactKey()
    {
        var key = new ServiceKey<string, Singleton>();
        var otherKey = new ServiceKey<string, Singleton>();
        var registry = ServiceRegistry.Empty.Register(key.Bind(() => "original"));
        var otherFactory = otherKey.Bind(() => "another service");

        Assert.Throws<InvalidOperationException>(() => registry.Override(otherKey, otherFactory));
        Assert.Throws<ArgumentException>(() => registry.Override(key, otherFactory));
    }
}
