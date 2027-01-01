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

## Transient resolution

Call `ResolveOwned(layer, key)` on the application or an active scope and
read the instance through `Value`. Each call activates a fresh transient
graph using the requesting layer. If the graph needs a scoped dependency,
resolve it through a scope.

```csharp
using var owned = scope.ResolveOwned(layer, transientKey);
var service = owned.Value;
```

Dispose the wrapper before disposing any scope or application it borrows
from. The wrapper disposes the transient resources in reverse activation
order. The scope and application retain ownership of their own resources.
Transient factories should create a new instance each time and transfer
ownership of disposable reference types they create and return. Transient
resolution rejects disposable structs, including structs returned as
`object` or through an interface, because copying and boxing can hide
aliases to the same resource. To transfer ownership of a newly created
disposable struct, store it in a disposable reference type that owns it.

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
