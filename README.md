# Xania.IoC

Inversion of control and dependency injection for .NET.

## Typed factory declarations

Each `ServiceKey<T, TLifetime>` instance identifies a different service. Keep
the key and reuse it when declaring dependencies. `Bind` accepts zero, one or
two dependency keys and passes their values to the factory in that order.

A generic declaration can use the same keys for every use of a closed type.
For example, given a `Repository<T>` that takes a `Store<T>` in its constructor,
the compiler checks this dependency for every `T`.

```csharp
using Xania.IoC;

static class Template<T>
{
    public static readonly ServiceKey<Store<T>, Singleton> Store = new();
    public static readonly ServiceKey<Repository<T>, Scoped> Repository = new();

    public static ServiceFactory<Repository<T>, Scoped> Declare() =>
        Repository.Bind(Store, store => new Repository<T>(store));
}
```

Changing the store to `Transient` would fail compilation. A singleton can
depend only on singletons, a scoped service on scoped services and singletons,
and a transient on all three. The same rules apply to `IResolver<TLifetime>`.
Host code creates lifetimes through `ILifetimeHost` and `IApplicationLifetime`.
Each factory exposes a read-only list of its declared dependency keys, in
argument order. The erased key metadata identifies the service type,
lifetime type and original key identity without executing any factory.
It does not grant an untyped resolver or change the lifetime checks.
Factory delegates receive only the declared values. Anything captured from
outside a factory is beyond these checks.

## Resolution and disposal

Await `Resolve`, `Initialize`, or `ResolveOwned`. Resolution returns a
`ValueTask` and can complete immediately when every factory completes
synchronously. Use `BindAsync` for factories returning `ValueTask<T>`. Both
binding methods can participate in the same dependency graph.

Await `ResolveOwned(layer, key)` on the application or an active scope and
read the instance through `Value`. Each call activates a fresh transient
graph using the requesting layer. If the graph needs a scoped dependency,
resolve it through a scope.

```csharp
await using var owned = await scope.ResolveOwned(layer, transientKey);
var service = owned.Value;
```

The wrapper owns only the transient resources created during its resolution.
The scope and application retain ownership of their own resources. Each owner
disposes its resources once, with no guaranteed disposal order. A component's
cleanup must be idempotent and must work even if its dependencies have already
been disposed.

Use `DisposeAsync` or `await using` to prefer asynchronous cleanup where available.
`Dispose` rejects owners with async-only resources before starting cleanup, so
the caller can retry with `DisposeAsync`. Serialize scope and wrapper operations
through completion of any await. Repeated disposal calls are no-ops.
Transient factories should create a new instance each time and transfer
ownership of disposable reference types they create and return. Transient
resolution rejects disposable structs, including structs returned as
`object` or through an interface, because copying and boxing can hide
aliases to the same resource. To transfer ownership of a newly created
disposable struct, store it in a disposable reference type that owns it.

## Open generic registrations

An open key identifies a family of services with one lifetime. Only scoped or transient open registrations are supported; explicitly closed singleton services use the regular typed registration. Implement
`IOpenGenericFactory<TService, TLifetime>` on an open generic class with a
public parameterless constructor. Use the regular typed `Bind` overloads
to declare dependencies for each closure.

```csharp
using Xania.IoC;

public sealed class Store<T> { }
public sealed record Repository<T>(Store<T> Store);

public sealed class StoreTemplate<T> : IOpenGenericFactory<Store<T>, Scoped>
{
    public ServiceFactory<Store<T>, Scoped> Bind(ServiceKey<Store<T>, Scoped> key) =>
        key.Bind(() => new Store<T>());
}

public sealed class RepositoryTemplate<T> : IOpenGenericFactory<Repository<T>, Scoped>
{
    public ServiceFactory<Repository<T>, Scoped> Bind(ServiceKey<Repository<T>, Scoped> key) =>
        key.Bind(OpenKeys.Store.Close<Store<T>>(), store => new Repository<T>(store));
}

public static class OpenKeys
{
    public static readonly OpenGenericKey<Scoped> Store = new(typeof(Store<>));
    public static readonly OpenGenericKey<Scoped> Repository = new(typeof(Repository<>));

    public static ServiceRegistry Register() => ServiceRegistry.Empty
        .Register(Store, typeof(StoreTemplate<>))
        .Register(Repository, typeof(RepositoryTemplate<>));
}
```

Resolve `OpenKeys.Repository.Close<Repository<int>>()` through a scope.
Closing a key again for the same service type refers to the same service.
The registry passes the closed service's type arguments to the template
in order. Template constraints and its factory interface are checked when
the registry needs that closure. Registry validation inspects closures
reachable from regular registrations through their declared dependencies.

## Build and test

Use the .NET 10 SDK. From the repository root, run `dotnet build` and
`dotnet test`. Core targets `netstandard2.0` and `net10.0`. The ASP.NET Core
integration targets `net10.0`.

ObjectMapper is pinned at `external/ObjectMapper` and is outside the solution.
Neither building nor running the .NET tests requires it. To verify the pin
and run the Release build, tests and package checks, use PowerShell after a recursive clone
or initialize the submodule in an existing checkout.

```powershell
git submodule update --init --recursive
./verify.ps1
```

Verification packs both libraries into a temporary feed and runs fresh
[package consumers](docs/usage.md) with separate NuGet caches. Nothing is
published. NuGet.org supplies external dependencies.
