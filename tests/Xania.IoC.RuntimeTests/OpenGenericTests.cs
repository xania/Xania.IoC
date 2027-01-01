using System.Threading.Tasks;
using System;
using System.Collections.Generic;
using Xunit;

namespace Xania.IoC.RuntimeTests;

public class OpenGenericTests
{
    private static readonly OpenGenericKey<Scoped> Stores = new(typeof(Store<>));
    private static readonly OpenGenericKey<Scoped> ScopedRepositories = new(typeof(Repository<>));
    private static readonly OpenGenericKey<Scoped> Nodes = new(typeof(Node<>));

    [Fact]
    public async Task ExplicitClosedSingletonsAreStillSeparateAndApplicationOwned()
    {
        var textKey = new ServiceKey<Store<string>, Singleton>();
        var numberKey = new ServiceKey<Store<int>, Singleton>();
        var root = ServiceRegistry.Empty.Register(textKey.Bind(() => new Store<string>("text")))
            .Register(numberKey.Bind(() => new Store<int>("number")));
        using var application = new LifetimeHost().CreateApplication();
        using var other = new LifetimeHost().CreateApplication();
        var text = await application.Resolve(root, textKey);
        var number = await application.Resolve(root, numberKey);
        Assert.Same(text, await application.Resolve(root, textKey));
        Assert.Same(number, await application.Resolve(root, numberKey));
        Assert.NotSame(text, number);
        Assert.NotSame(text, await other.Resolve(root, textKey));
    }

    [Fact]
    public void OpenTransientTemplateCanBeRegisteredAndClosedWithoutSingletonCache()
    {
        var key = new OpenGenericKey<Transient>(typeof(Store<>));
        var registry = ServiceRegistry.Empty.Register(key, typeof(TransientStoreTemplate<>));
        Assert.True(registry.TryGetFactory(key.Close<Store<int>>(), out var factory));
        Assert.Equal(typeof(Store<int>), factory.Key.ServiceType);
        Assert.True(registry.Override(key, typeof(TransientStoreTemplate<>))
            .TryGetFactory(key.Close<Store<string>>(), out _));
    }

    [Fact]
    public async Task ClosedScopedServicesAreOwnedByTheirRequestingLayerAndScope()
    {
        var root = ServiceRegistry.Empty.Register(Stores, typeof(StoreTemplate<>))
            .Register(ScopedRepositories, typeof(ScopedRepositoryTemplate<>));
        var child = root.Override(Stores, typeof(ReplacementStoreTemplate<>));
        using var application = new LifetimeHost().CreateApplication();
        using var scope = application.CreateScope();
        using var other = scope.CreateScope();

        var text = await scope.Resolve(child, ScopedRepositories.Close<Repository<string>>());
        var number = await scope.Resolve(child, ScopedRepositories.Close<Repository<int>>());
        Assert.NotSame(text, number);
        Assert.Same(text, await scope.Resolve(child, ScopedRepositories.Close<Repository<string>>()));
        Assert.Same(number, await scope.Resolve(child, ScopedRepositories.Close<Repository<int>>()));
        Assert.Equal("child", text.Store.Source);
        Assert.Equal("child", number.Store.Source);
        var textKey = ScopedRepositories.Close<Repository<string>>();
        Assert.Equal("root", (await scope.Resolve(root, textKey)).Store.Source);
        Assert.NotSame(text, await other.Resolve(child, textKey));
    }

    [Fact]
    public async Task UnsupportedClosuresIdentifyTheProblemAndLeaveOtherTypesResolvable()
    {
        var root = ServiceRegistry.Empty.Register(Stores, typeof(ReferenceStoreTemplate<>));
        using var application = new LifetimeHost().CreateApplication();
        using var scope = application.CreateScope();
        var error = await Assert.ThrowsAsync<InvalidOperationException>(async () => await scope.Resolve(root, Stores.Close<Store<int>>()));
        Assert.Contains("generic constraints", error.Message);
        Assert.Contains(typeof(Store<int>).ToString(), error.Message);
        Assert.Contains(typeof(ReferenceStoreTemplate<>).ToString(), error.Message);

        var wrongTemplate = root.Override(Stores, typeof(ScopedRepositoryTemplate<>));
        Assert.Contains("must implement", (await Assert.ThrowsAsync<InvalidOperationException>(async () => await scope.Resolve(wrongTemplate, Stores.Close<Store<string>>()))).Message);
        Assert.Contains("constructed type", Assert.Throws<ArgumentException>(() =>
            Stores.Close<Repository<int>>()).Message);
        Assert.Equal("root", (await scope.Resolve(root, Stores.Close<Store<string>>())).Source);
    }

    [Fact]
    public void ValidationFollowsDeclaredDependenciesOfReachableClosures()
    {
        var consumer = new ServiceKey<string, Transient>();
        var closed = ScopedRepositories.Close<Repository<int>>();
        var registry = ServiceRegistry.Empty.Register(ScopedRepositories, typeof(ScopedRepositoryTemplate<>))
            .Register(consumer.Bind(closed, _ => throw new Exception("Unexpected activation")));

        Assert.True(registry.TryGetFactory(closed, out var factory));
        Assert.Equal(typeof(Store<int>), Assert.Single(factory.Dependencies).ServiceType);
        var diagnostic = Assert.Single(registry.Validate());
        Assert.Equal(DependencyDiagnosticKind.MissingDependency, diagnostic.Kind);
        Assert.Equal(typeof(Store<int>), diagnostic.Path[2].Key.ServiceType);
        Assert.Empty(registry.Register(Stores, typeof(StoreTemplate<>)).Validate());
    }

    [Fact]
    public async Task ExpandingOpenGenericDependenciesFailAndLeaveScopeUsable()
    {
        var root = Nodes.Close<Node<int>>();
        var consumer = new ServiceKey<string, Transient>();
        var registry = ServiceRegistry.Empty.Register(Nodes, typeof(ExpandingNodeTemplate<>))
            .Register(consumer.Bind(root, node => node.Leaf));

        var validation = Assert.Throws<InvalidOperationException>(() => registry.Validate());
        Assert.Contains("Open generic dependency expansion", validation.Message);
        Assert.Contains(nameof(ExpandingNodeTemplate<int>), validation.Message);

        using var application = new LifetimeHost().CreateApplication();
        using var scope = application.CreateScope();
        var resolution = await Assert.ThrowsAsync<InvalidOperationException>(async () => await scope.Resolve(registry, root));
        Assert.Contains("Open generic dependency expansion", resolution.Message);
        Assert.Contains(nameof(ExpandingNodeTemplate<int>), resolution.Message);
        Assert.Equal("terminal", (await scope.Resolve(registry.Override(Nodes, typeof(FiniteNodeTemplate<>)), root)).Leaf);
    }

    [Fact]
    public async Task DoublingGenericTypeTreeFailsBeforeExpansionConsumesUnboundedResources()
    {
        var root = Nodes.Close<Node<int>>();
        var consumer = new ServiceKey<string, Transient>();
        var registry = ServiceRegistry.Empty.Register(Nodes, typeof(DoublingNodeTemplate<>))
            .Register(consumer.Bind(root, node => node.Leaf));
        Assert.Contains("type nodes", Assert.Throws<InvalidOperationException>(() => registry.Validate()).Message);

        using var application = new LifetimeHost().CreateApplication();
        using var scope = application.CreateScope();
        Assert.Contains("type nodes", (await Assert.ThrowsAsync<InvalidOperationException>(async () => await scope.Resolve(registry, root))).Message);
    }

    [Fact]
    public async Task FiniteOpenGenericDependenciesMayReachDifferentClosuresOfTheSameFamily()
    {
        var root = Nodes.Close<Node<int>>();
        var consumer = new ServiceKey<string, Transient>();
        var registry = ServiceRegistry.Empty.Register(Nodes, typeof(FiniteNodeTemplate<>))
            .Register(consumer.Bind(root, node => node.Leaf));
        Assert.Empty(registry.Validate());

        using var application = new LifetimeHost().CreateApplication();
        using var scope = application.CreateScope();
        var node = await scope.Resolve(registry, root);
        Assert.Equal("terminal", node.Leaf);
        Assert.Same(node, await scope.Resolve(registry, root));
        Assert.Equal("terminal", (await scope.Resolve(registry, Nodes.Close<Node<string>>())).Leaf);
    }

    [Fact]
    public async Task RepeatingAnExactOpenGenericClosureRemainsACycle()
    {
        var root = Nodes.Close<Node<int>>();
        var consumer = new ServiceKey<string, Transient>();
        var registry = ServiceRegistry.Empty.Register(Nodes, typeof(CircularNodeTemplate<>))
            .Register(consumer.Bind(root, node => node.Leaf));
        var diagnostic = Assert.Single(registry.Validate());
        Assert.Equal(DependencyDiagnosticKind.Cycle, diagnostic.Kind);

        using var application = new LifetimeHost().CreateApplication();
        using var scope = application.CreateScope();
        Assert.Contains("circular scoped dependency",
            (await Assert.ThrowsAsync<InvalidOperationException>(async () => await scope.Resolve(registry, root))).Message);
    }

    private static readonly OpenGenericKey<Transient> TransientNodes = new(typeof(Node<>));

    [Fact]
    public async Task TransientResolutionDistinguishesFiniteClosuresAndBoundsGrowth()
    {
        var key = TransientNodes.Close<Node<int>>();
        var registry = ServiceRegistry.Empty.Register(TransientNodes, typeof(FiniteTransientNodeTemplate<>));
        using var application = new LifetimeHost().CreateApplication();
        using var first = await application.ResolveOwned(registry, key);
        using var second = await application.ResolveOwned(registry, key);
        Assert.Equal("terminal", first.Value.Leaf);
        Assert.NotSame(first.Value, second.Value);
        var expanding = registry.Override(TransientNodes, typeof(ExpandingTransientNodeTemplate<>));
        Assert.Contains("Open generic dependency expansion", (await Assert.ThrowsAsync<InvalidOperationException>(async () => await application.ResolveOwned(expanding, key))).Message);
        using var recovered = await application.ResolveOwned(registry, key);
        Assert.Equal("terminal", recovered.Value.Leaf);
    }

    public sealed class FiniteTransientNodeTemplate<T> : IOpenGenericFactory<Node<T>, Transient>
    {
        public ServiceFactory<Node<T>, Transient> Bind(ServiceKey<Node<T>, Transient> key) =>
            typeof(T) == typeof(string)
                ? key.Bind(() => new Node<T>("terminal"))
                : key.Bind(TransientNodes.Close<Node<string>>(), child => new Node<T>(child.Leaf));
    }

    public sealed class ExpandingTransientNodeTemplate<T> : IOpenGenericFactory<Node<T>, Transient>
    {
        public ServiceFactory<Node<T>, Transient> Bind(ServiceKey<Node<T>, Transient> key) =>
            key.Bind(TransientNodes.Close<Node<List<T>>>(), child => new Node<T>(child.Leaf));
    }

    public sealed record Node<T>(string Leaf);

    public sealed class ExpandingNodeTemplate<T> : IOpenGenericFactory<Node<T>, Scoped>
    {
        public ServiceFactory<Node<T>, Scoped> Bind(ServiceKey<Node<T>, Scoped> key) =>
            key.Bind(Nodes.Close<Node<List<T>>>(), child => new Node<T>(child.Leaf));
    }

    public sealed class DoublingNodeTemplate<T> : IOpenGenericFactory<Node<T>, Scoped>
    {
        public ServiceFactory<Node<T>, Scoped> Bind(ServiceKey<Node<T>, Scoped> key) =>
            key.Bind(Nodes.Close<Node<Tuple<T, T>>>(), child => new Node<T>(child.Leaf));
    }

    public sealed class FiniteNodeTemplate<T> : IOpenGenericFactory<Node<T>, Scoped>
    {
        public ServiceFactory<Node<T>, Scoped> Bind(ServiceKey<Node<T>, Scoped> key) =>
            typeof(T) == typeof(string)
                ? key.Bind(() => new Node<T>("terminal"))
                : key.Bind(Nodes.Close<Node<string>>(), child => new Node<T>(child.Leaf));
    }

    public sealed class CircularNodeTemplate<T> : IOpenGenericFactory<Node<T>, Scoped>
    {
        public ServiceFactory<Node<T>, Scoped> Bind(ServiceKey<Node<T>, Scoped> key) =>
            key.Bind(Nodes.Close<Node<T>>(), child => new Node<T>(child.Leaf));
    }

    public sealed record Store<T>(string Source);
    public sealed record Repository<T>(Store<T> Store);

    public sealed class StoreTemplate<T> : IOpenGenericFactory<Store<T>, Scoped>
    {
        public ServiceFactory<Store<T>, Scoped> Bind(ServiceKey<Store<T>, Scoped> key) =>
            key.Bind(() => new Store<T>("root"));
    }

    public sealed class ReplacementStoreTemplate<T> : IOpenGenericFactory<Store<T>, Scoped>
    {
        public ServiceFactory<Store<T>, Scoped> Bind(ServiceKey<Store<T>, Scoped> key) =>
            key.Bind(() => new Store<T>("child"));
    }

    public sealed class ReferenceStoreTemplate<T> : IOpenGenericFactory<Store<T>, Scoped> where T : class
    {
        public ServiceFactory<Store<T>, Scoped> Bind(ServiceKey<Store<T>, Scoped> key) =>
            key.Bind(() => new Store<T>("root"));
    }

    public sealed class TransientStoreTemplate<T> : IOpenGenericFactory<Store<T>, Transient>
    {
        public ServiceFactory<Store<T>, Transient> Bind(ServiceKey<Store<T>, Transient> key) =>
            key.Bind(() => new Store<T>("transient"));
    }
    public sealed class ScopedRepositoryTemplate<T> : IOpenGenericFactory<Repository<T>, Scoped>
    {
        public ServiceFactory<Repository<T>, Scoped> Bind(ServiceKey<Repository<T>, Scoped> key) =>
            key.Bind(Stores.Close<Store<T>>(), store => new Repository<T>(store));
    }
}
