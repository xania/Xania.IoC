# Package Usage

The **Xania.IoC** library provides a lightweight dependency injection container that supports module registration, lifetime scopes, and compile-time restrictions. Below is a quick start guide.

## Installing the Package

From a clean checkout you can reference the locally produced NuGet package:

`powershell
# Build the library and pack the packages
# (Assumes you are in the repository root)
dotnet pack src/Xania.IoC/Xania.IoC.csproj -c Release -o ./nupkg

# Add the local feed
nuget add ./nupkg/Xania.IoC.*.nupkg -Source "LocalPackages"
`

Alternatively, add a project reference directly in your consumer project.

## Registering Modules

`csharp
using Xania.IoC;

var services = new ServiceCollection();
services.RegisterModule<MyModule>();
`

MyModule must implement IModule and optionally IHostedService if you want background services.

## Lifetime Scopes

The container supports *Transient*, *Singleton*, and *Scoped* lifetimes:

`csharp
services.RegisterSingleton<IBar, BarImpl>();
services.RegisterTransient<IBaz, BazImpl>();
services.RegisterScoped<IQux, QuxImpl>();
`

When building the container, you can then resolve services as needed:

`csharp
var provider = services.BuildServiceProvider();
var bar = provider.GetRequiredService<IBar>();
`

## Compile-time Restrictions

The library enforces compile-time safety by generating diagnostics when you attempt to resolve an unregistered service or request an incompatible lifetime. These diagnostics are surfaced during the build of your consumer project. Example:

`csharp
// This will trigger a compile-time error if IUnregisteredService is not registered.
var unreg = provider.GetRequiredService<IUnregisteredService>();
`

This helps catch configuration errors early.

## Example Consumer

For a complete example, see the samples/Consumer folder (add if you wish). It demonstrates a console app that registers services, resolves them, and runs.

---

For more details, refer to the API reference in the src/Xania.IoC project.
