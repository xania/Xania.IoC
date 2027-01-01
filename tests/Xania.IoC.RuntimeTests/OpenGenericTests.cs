using System;
using Xunit;

namespace Xania.IoC.RuntimeTests;

public class OpenGenericTests
{
    private static readonly OpenGenericKey<Scoped> Stores = new(typeof(Store<>));
    private static readonly OpenGenericKey<Scoped> ScopedRepositories = new(typeof(Repository<>));

    [Fact]
    public void ExplicitClosedSingletonsAreStillSeparateAndApplicationOwned()
    {
        var textKey = new ServiceKey<Store<string>, Singleton>();
        var numberKey = new ServiceKey<Store<int>, Singleton>();
        var root = ServiceRegistry.Empty.Register(textKey.Bind(() => new Store<string>("text")))
            .Register(numberKey.Bind(() => new Store<int>("number")));
        using var application = new LifetimeHost().CreateApplication();
        using var other = new LifetimeHost().CreateApplication();
        var text = application.Resolve(root, textKey);
        var number = application.Resolve(root, numberKey);
        Assert.Same(text, application.Resolve(root, textKey));
        Assert.Same(number, application.Resolve(root, numberKey));
        Assert.NotSame(text, number);
        Assert.NotSame(text, other.Resolve(root, textKey));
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
    public void ClosedScopedServicesAreOwnedByTheirRequestingLayerAndScope()
    {
        var root = ServiceRegistry.Empty.Register(Stores, typeof(StoreTemplate<>))
            .Register(ScopedRepositories, typeof(ScopedRepositoryTemplate<>));
        var child = root.Override(Stores, typeof(ReplacementStoreTemplate<>));
        using var application = new LifetimeHost().CreateApplication();
        using var scope = application.CreateScope();
        using var other = scope.CreateScope();

        var text = scope.Resolve(child, ScopedRepositories.Close<Repository<string>>());
        var number = scope.Resolve(child, ScopedRepositories.Close<Repository<int>>());
        Assert.NotSame(text, number);
        Assert.Same(text, scope.Resolve(child, ScopedRepositories.Close<Repository<string>>()));
        Assert.Same(number, scope.Resolve(child, ScopedRepositories.Close<Repository<int>>()));
        Assert.Equal("child", text.Store.Source);
        Assert.Equal("child", number.Store.Source);
        var textKey = ScopedRepositories.Close<Repository<string>>();
        Assert.Equal("root", scope.Resolve(root, textKey).Store.Source);
        Assert.NotSame(text, other.Resolve(child, textKey));
    }

    [Fact]
    public void UnsupportedClosuresIdentifyTheProblemAndLeaveOtherTypesResolvable()
    {
        var root = ServiceRegistry.Empty.Register(Stores, typeof(ReferenceStoreTemplate<>));
        using var application = new LifetimeHost().CreateApplication();
        using var scope = application.CreateScope();
        var error = Assert.Throws<InvalidOperationException>(() =>
            scope.Resolve(root, Stores.Close<Store<int>>()));
        Assert.Contains("generic constraints", error.Message);
        Assert.Contains(typeof(Store<int>).ToString(), error.Message);
        Assert.Contains(typeof(ReferenceStoreTemplate<>).ToString(), error.Message);

        var wrongTemplate = root.Override(Stores, typeof(ScopedRepositoryTemplate<>));
        Assert.Contains("must implement", Assert.Throws<InvalidOperationException>(() =>
            scope.Resolve(wrongTemplate, Stores.Close<Store<string>>())).Message);
        Assert.Contains("constructed type", Assert.Throws<ArgumentException>(() =>
            Stores.Close<Repository<int>>()).Message);
        Assert.Equal("root", scope.Resolve(root, Stores.Close<Store<string>>()).Source);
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
