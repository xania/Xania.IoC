# Xania.IoC

Inversion of control and dependency injection for .NET.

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
