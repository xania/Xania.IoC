using System;
using Xunit;

namespace Xania.IoC.RuntimeTests;

public class OpenGenericTests
{
    private static readonly OpenGenericKey<Singleton> Stores = new(typeof(Store<>));
    private static readonly OpenGenericKey<Singleton> SingletonRepositories = new(typeof(Repository<>));
    private static readonly OpenGenericKey<Scoped> ScopedRepositories = new(typeof(Repository<>));

    [Fact]
    public void ClosedSingletonsAreOwnedByTheirDefiningLayerAndApplication()
    {
        var root = ServiceRegistry.Empty.Register(Stores, typeof(StoreTemplate<>))
            .Register(SingletonRepositories, typeof(SingletonRepositoryTemplate<>));
        var child = root.Override(Stores, typeof(ReplacementStoreTemplate<>));
        var redeclared = child.Override(SingletonRepositories, typeof(SingletonRepositoryTemplate<>));
        using var application = new LifetimeHost().CreateApplication();
        using var secondApplication = new LifetimeHost().CreateApplication();

        var textKey = SingletonRepositories.Close<Repository<string>>();
        var text = application.Resolve(child, textKey);
        var number = application.Resolve(root, SingletonRepositories.Close<Repository<int>>());
        Assert.NotSame(text, number);
        Assert.Same(text, application.Resolve(root, SingletonRepositories.Close<Repository<string>>()));
        Assert.Same(number, application.Resolve(child, SingletonRepositories.Close<Repository<int>>()));
        Assert.NotSame(text, secondApplication.Resolve(root, textKey));
        Assert.Equal("root", text.Store.Source);
        Assert.Equal("child", application.Resolve(redeclared, textKey).Store.Source);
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
        var error = Assert.Throws<InvalidOperationException>(() =>
            application.Resolve(root, Stores.Close<Store<int>>()));
        Assert.Contains("generic constraints", error.Message);
        Assert.Contains(typeof(Store<int>).ToString(), error.Message);
        Assert.Contains(typeof(ReferenceStoreTemplate<>).ToString(), error.Message);

        var wrongTemplate = root.Override(Stores, typeof(ScopedRepositoryTemplate<>));
        Assert.Contains("must implement", Assert.Throws<InvalidOperationException>(() =>
            application.Resolve(wrongTemplate, Stores.Close<Store<string>>())).Message);
        Assert.Contains("constructed type", Assert.Throws<ArgumentException>(() =>
            Stores.Close<Repository<int>>()).Message);
        Assert.Equal("root", application.Resolve(root, Stores.Close<Store<string>>()).Source);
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

    public sealed class StoreTemplate<T> : IOpenGenericFactory<Store<T>, Singleton>
    {
        public ServiceFactory<Store<T>, Singleton> Bind(ServiceKey<Store<T>, Singleton> key) =>
            key.Bind(() => new Store<T>("root"));
    }

    public sealed class ReplacementStoreTemplate<T> : IOpenGenericFactory<Store<T>, Singleton>
    {
        public ServiceFactory<Store<T>, Singleton> Bind(ServiceKey<Store<T>, Singleton> key) =>
            key.Bind(() => new Store<T>("child"));
    }

    public sealed class ReferenceStoreTemplate<T> : IOpenGenericFactory<Store<T>, Singleton> where T : class
    {
        public ServiceFactory<Store<T>, Singleton> Bind(ServiceKey<Store<T>, Singleton> key) =>
            key.Bind(() => new Store<T>("root"));
    }

    public sealed class SingletonRepositoryTemplate<T> : IOpenGenericFactory<Repository<T>, Singleton>
    {
        public ServiceFactory<Repository<T>, Singleton> Bind(ServiceKey<Repository<T>, Singleton> key) =>
            key.Bind(Stores.Close<Store<T>>(), store => new Repository<T>(store));
    }

    public sealed class ScopedRepositoryTemplate<T> : IOpenGenericFactory<Repository<T>, Scoped>
    {
        public ServiceFactory<Repository<T>, Scoped> Bind(ServiceKey<Repository<T>, Scoped> key) =>
            key.Bind(Stores.Close<Store<T>>(), store => new Repository<T>(store));
    }
}
