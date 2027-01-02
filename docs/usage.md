# Using the local packages

From the repository root with the .NET 10 SDK and PowerShell, run

```powershell
git submodule update --init --recursive
./verify.ps1
```

The script checks the ObjectMapper pin, builds the solution in Release and runs
the runtime and compilation tests. It then packs both libraries as
`0.0.0-local` and copies the consumer projects into a temporary directory
outside the solution's test configuration. Each restore starts with an empty
package directory. The [NuGet configuration](../tests/PackageConsumption/NuGet.Config)
maps `Xania.IoC*` to the local feed and uses NuGet.org for other dependencies.
The script removes the temporary feed, consumers and caches when it finishes.

## Core

The [core consumer](../tests/PackageConsumption/Core/Core.csproj) uses this
reference in an SDK project's `ItemGroup` with the verification feed available.

```xml
<PackageReference Include="Xania.IoC" Version="[0.0.0-local]" />
```

Verification builds the consumer for both `netstandard2.0` and `net10.0` and
checks that NuGet selected the matching DLL for each target. Only the .NET 10
build runs as an executable. It loads the core assembly, prints its identity,
and checks the factory's declared keys in argument order without activating it.

## ASP.NET Core

The [.NET 10 integration consumer](../tests/PackageConsumption/AspNetCore/AspNetCore.csproj)
uses just one package reference.

```xml
<PackageReference Include="Xania.IoC.AspNetCore" Version="[0.0.0-local]" />
```

The [program](../tests/PackageConsumption/AspNetCore/Program.cs) uses
`WebApplication` and loads both Xania assemblies. This checks that the ASP.NET
Core framework reference and the dependency on the core package reach the
application without adding direct references to either.

### Branch registrations and request scopes

Call `builder.Services.AddXaniaApplication()` before building the host. Derive
each branch's immutable registry from a common registry to share inherited
singleton registrations. Install the request lifetime before downstream
middleware uses it.

```csharp
app.Map("/left", branch =>
{
    branch.UseXaniaBranch(leftRegistrations);
    branch.Run(async context =>
    {
        var request = context.Features.Get<XaniaRequestLifetime>()!;
        var message = await request.Scope.Resolve(request.Registrations, messageKey);
        await context.Response.WriteAsync(message);
    });
});
```

Use the feature's scope serially within a request. Branch middleware disposes the
scope asynchronously when downstream execution ends, including on failure.
ASP.NET Core continues to own its request provider and disposes the Xania
application lifetime with the host. Dispose the host asynchronously when it
owns asynchronous resources.

### Framework service lookup

Keep unrestricted framework service lookup in host code. Pass the framework's
provider to `UnsafeServiceProviderAdapter` from `Xania.IoC.AspNetCore`.

```csharp
using Xania.IoC.AspNetCore;

var host = new UnsafeServiceProviderAdapter(app.Services);
await using var scope = host.CreateAsyncScope();
var services = new UnsafeServiceProviderAdapter(scope.ServiceProvider);
var service = services.GetService(typeof(MyScopedService));
```

The application owns `app.Services`. The caller owns the scope, and disposing it
releases the scoped and disposable transient services the framework created
within it. Typed Xania factories continue to receive their declared dependency
values.

## Typed factories

The [core program](../tests/PackageConsumption/Core/Program.cs) binds a scoped
message to a singleton greeting and a scoped name. All three keys identify
strings. The factory receives the greeting and name as separate arguments.
Changing the message lifetime to `Singleton` would fail compilation because
the name is scoped.

The [generic example](../README.md#typed-factory-declarations) shows how the
same lifetime checks apply to every type argument.
