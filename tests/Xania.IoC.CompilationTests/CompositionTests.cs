using System;
using System.IO;
using System.Linq;
using Microsoft.CodeAnalysis;
using Microsoft.CodeAnalysis.CSharp;
using Microsoft.Extensions.DependencyInjection;
using Xania.IoC.AspNetCore;
using Xunit;

namespace Xania.IoC.CompilationTests;

public class CompositionTests
{
    [Fact]
    public void HostCanUseUnsafeAdapter()
    {
        Assert.Empty(CompileWithAdapter("""
            class Host
            {
                void Lookup(IServiceProvider provider)
                {
                    using var scope = new UnsafeServiceProviderAdapter(provider).CreateAsyncScope();
                    _ = new UnsafeServiceProviderAdapter(scope.ServiceProvider).GetService(typeof(string));
                }
            }
            """));
    }

    [Theory]
    [InlineData("Singleton")]
    [InlineData("Scoped")]
    [InlineData("Transient")]
    public void SafeFactoryReceivesNoFrameworkCapabilities(string lifetime)
    {
        var errors = CompileWithAdapter($$"""
            class Factory
            {
                void Bind(ServiceKey<object, {{lifetime}}> key, ServiceKey<string, {{lifetime}}> dependency)
                {
                    key.Bind((IServiceProvider provider) => provider.GetService(typeof(string))!);
                    key.Bind(dependency, (string value, UnsafeServiceProviderAdapter adapter) => adapter.CreateAsyncScope());
                    key.Bind(dependency, value => new UnsafeServiceProviderAdapter(value));
                }

                void Read(IResolver<{{lifetime}}> resolver)
                {
                    _ = resolver.GetService(typeof(string));
                    _ = resolver.CreateAsyncScope();
                    _ = new UnsafeServiceProviderAdapter(resolver);
                }
            }
            """);

        Assert.Equal(["CS1593", "CS1593", "CS1503", "CS1061", "CS1061", "CS1503"],
            errors.Select(error => error.Id));
    }

    [Theory]
    [InlineData("Singleton", "Scoped", false)]
    [InlineData("Singleton", "Transient", false)]
    [InlineData("Scoped", "Transient", false)]
    [InlineData("Scoped", "Singleton", true)]
    public void TypeAndCollectionLookupsObeyFactoryLifetimeConstraints(string consumer, string dependency, bool allowed)
    {
        var errors = Compile($$"""
            interface IHandler<in T> { }
            interface IMarker { }
            class Consumer
            {
                static readonly ServiceKey<object, {{consumer}}> Key = new();
                static object Single() => Key.Bind(ServiceKey<IMarker, {{dependency}}>.ByType(), value => value);
                static object Generic() => Key.Bind(ServiceKey<IHandler<string>, {{dependency}}>.ByType(), value => value);
                static object Collection() => Key.Bind(ServiceKey<IHandler<string>, {{dependency}}>.All(), values => values);
            }
            """);

        if (allowed)
            Assert.Empty(errors);
        else
        {
            Assert.Equal(3, errors.Length);
            Assert.All(errors, error => Assert.Equal("CS0311", error.Id));
        }
    }

    [Theory]
    [InlineData("Singleton", "Singleton", true)]
    [InlineData("Singleton", "Scoped", false)]
    [InlineData("Singleton", "Transient", false)]
    [InlineData("Scoped", "Singleton", true)]
    [InlineData("Scoped", "Scoped", true)]
    [InlineData("Scoped", "Transient", false)]
    [InlineData("Transient", "Singleton", true)]
    [InlineData("Transient", "Scoped", true)]
    [InlineData("Transient", "Transient", true)]
    public void ResolverAndGenericFactoryEnforceTheSameLifetimes(string consumer, string dependency, bool allowed)
    {
        var resolverErrors = Compile($$"""
            class Consumer
            {
                System.Threading.Tasks.ValueTask<string> Read(IResolver<{{consumer}}> resolver, ServiceKey<string, {{dependency}}> key) =>
                    resolver.Resolve(key);
            }
            """);

        var factoryErrors = Compile($$"""
            class Store<T> { }
            class Repository<T>(Store<T> store) { }

            static class Template<T>
            {
                static readonly ServiceKey<Store<T>, {{dependency}}> Store = new();
                static readonly ServiceKey<Repository<T>, {{consumer}}> Repository = new();

                public static ServiceFactory<Repository<T>, {{consumer}}> Declare() =>
                    Repository.Bind(Store, store => new Repository<T>(store));
            }
            """);

        if (allowed)
        {
            Assert.Empty(resolverErrors);
            Assert.Empty(factoryErrors);
        }
        else
        {
            Assert.Equal("CS0311", Assert.Single(resolverErrors).Id);
            Assert.Equal("CS0311", Assert.Single(factoryErrors).Id);
        }
    }

    [Theory]
    [InlineData("Singleton", "Singleton", true)]
    [InlineData("Singleton", "Scoped", false)]
    [InlineData("Singleton", "Transient", false)]
    [InlineData("Scoped", "Singleton", true)]
    [InlineData("Scoped", "Scoped", true)]
    [InlineData("Scoped", "Transient", false)]
    [InlineData("Transient", "Singleton", true)]
    [InlineData("Transient", "Scoped", true)]
    [InlineData("Transient", "Transient", true)]
    public void OpenTemplateChecksDeclaredDependencyLifetime(string consumer, string dependency, bool allowed)
    {
        var errors = Compile($$"""
            class Store<T> { }
            class Repository<T>(Store<T> store) { }

            class Template<T> : IOpenGenericFactory<Repository<T>, {{consumer}}>
            {
                private static readonly OpenGenericKey<{{dependency}}> Store = new(typeof(Store<>));

                public ServiceFactory<Repository<T>, {{consumer}}> Bind(ServiceKey<Repository<T>, {{consumer}}> key) =>
                    key.Bind(Store.Close<Store<T>>(), store => new Repository<T>(store));
            }
            """);

        if (allowed)
            Assert.Empty(errors);
        else
            Assert.Equal("CS0311", Assert.Single(errors).Id);
    }

    [Theory]
    [InlineData("Singleton", false)]
    [InlineData("Scoped", true)]
    [InlineData("Transient", true)]
    public void OpenRegistrationRejectsSingletonLifetimeAtCompilation(string lifetime, bool allowed)
    {
        var errors = Compile($$"""
            class Store<T> { }
            class Template<T> : IOpenGenericFactory<Store<T>, {{lifetime}}>
            {
                public ServiceFactory<Store<T>, {{lifetime}}> Bind(ServiceKey<Store<T>, {{lifetime}}> key) =>
                    key.Bind(() => new Store<T>());
            }
            class Registration
            {
                ServiceRegistry Register(OpenGenericKey<{{lifetime}}> key) =>
                    ServiceRegistry.Empty.Register(key, typeof(Template<>));
                ServiceRegistry Override(OpenGenericKey<{{lifetime}}> key) =>
                    ServiceRegistry.Empty.Override(key, typeof(Template<>));
            }
            """);
        if (allowed)
            Assert.Empty(errors);
        else
        {
            Assert.Equal(2, errors.Length);
            Assert.All(errors, error => Assert.Equal("CS1503", error.Id));
        }
    }

    [Theory]
    [InlineData("Singleton")]
    [InlineData("Scoped")]
    [InlineData("Transient")]
    public void ActivationHasNoUntypedResolutionOrLifetimeCreation(string lifetime)
    {
        var errors = Compile($$"""
            class Consumer
            {
                void Activate(IResolver<{{lifetime}}> resolver)
                {
                    resolver.Resolve(typeof(string));
                    resolver.GetService(typeof(string));
                    resolver.CreateApplication();
                    resolver.CreateScope();
                    resolver.ResolveOwned(default, new ServiceKey<string, Transient>());
                }
            }
            """);

        Assert.Equal(["CS0411", "CS1061", "CS1061", "CS1061", "CS1061"], errors.Select(e => e.Id));
    }

    [Theory]
    [InlineData("Singleton", "Scoped")]
    [InlineData("Transient", "Singleton")]
    public void SingletonRejectsAShorterLifetimeInEitherPosition(string first, string second)
    {
        var errors = Compile($$"""
            class Consumer
            {
                void Declare(ServiceKey<string, Singleton> key,
                    ServiceKey<int, {{first}}> first, ServiceKey<int, {{second}}> second) =>
                    key.Bind(first, second, (x, y) => (x + y).ToString());
            }
            """);

        Assert.Equal("CS0311", Assert.Single(errors).Id);
    }

    [Fact]
    public void FactoryCannotRequestAnExtraActivationParameter()
    {
        var errors = Compile("""
            class Consumer
            {
                void Declare(ServiceKey<string, Singleton> key, ServiceKey<int, Singleton> number)
                {
                    key.Bind(resolver => "value");
                    key.Bind(number, (value, resolver) => value.ToString());
                    _ = new ServiceFactory<string, Singleton>(key, resolver => "value");
                }
            }
            """);

        Assert.Equal(["CS1593", "CS1593", "CS1729"], errors.Select(e => e.Id));
    }

    [Fact]
    public void KeyCannotBeRelabeledWithADifferentLifetime()
    {
        var errors = Compile("""
            class Consumer
            {
                ServiceKey<string, Singleton> Promote(ServiceKey<string, Scoped> key) => key;
                ServiceKey<string, Scoped> Demote(ServiceKey<string, Singleton> key) => key;
            }
            """);

        Assert.Equal(["CS0029", "CS0029"], errors.Select(e => e.Id));
    }

    [Fact]
    public void HostCanCreateLifetimes()
    {
        Assert.Empty(Compile("""
            class Consumer
            {
                async System.Threading.Tasks.Task Run(ILifetimeHost host)
                {
                    using var application = host.CreateApplication();
                    using var scope = application.CreateScope();
                    var key = new ServiceKey<string, Transient>();
                    var layer = ServiceRegistry.Empty.Register(key.Bind(() => "value"));
                    using var applicationValue = await application.ResolveOwned(layer, key);
                    using var scopedValue = await scope.ResolveOwned(layer, key);
                }
            }
            """));
    }

    [Fact]
    public void ErasedMetadataDoesNotPermitResolution()
    {
        var errors = Compile("""
            class Consumer
            {
                System.Threading.Tasks.ValueTask<string> Resolve(IResolver<Singleton> resolver, ServiceKey metadata) =>
                    resolver.Resolve(metadata);
            }
            """);

        Assert.Equal("CS0411", Assert.Single(errors).Id);
    }

    [Theory]
    [InlineData("Singleton", "Scoped")]
    [InlineData("Scoped", "Singleton")]
    public void OverrideCannotChangeTheLifetime(string original, string replacement)
    {
        var errors = Compile($$"""
            class Consumer
            {
                ServiceRegistry Replace(ServiceRegistry registry, ServiceKey<string, {{original}}> key,
                    ServiceFactory<string, {{replacement}}> replacement) =>
                    registry.Override(key, replacement);
            }
            """);

        // The open-registration overloads change overload-resolution diagnostics, but the invalid closed override still must not compile.
        Assert.Equal(2, errors.Length);
        Assert.All(errors, error => Assert.Equal("CS1503", error.Id));
    }

    private static readonly string Runtime = Path.GetDirectoryName(typeof(object).Assembly.Location)!;
    private static readonly CSharpCompilation Consumer = CSharpCompilation.Create("Consumer",
        references: [
            MetadataReference.CreateFromFile(typeof(object).Assembly.Location),
            MetadataReference.CreateFromFile(Path.Combine(Runtime, "System.Runtime.dll")),
            MetadataReference.CreateFromFile(Path.Combine(Runtime, "netstandard.dll")),
            MetadataReference.CreateFromFile(Path.Combine(Runtime, "System.Threading.Tasks.Extensions.dll")),
            MetadataReference.CreateFromFile(Path.Combine(AppContext.BaseDirectory, "References", "Microsoft.Bcl.AsyncInterfaces.dll")),
            MetadataReference.CreateFromFile(Path.Combine(AppContext.BaseDirectory, "Xania.IoC.dll"))
        ],
        options: new CSharpCompilationOptions(OutputKind.DynamicallyLinkedLibrary));

    private static Diagnostic[] Compile(string source) =>
        Consumer.AddSyntaxTrees(CSharpSyntaxTree.ParseText("using Xania.IoC;\n" + source))
            .GetDiagnostics().Where(d => d.Severity == DiagnosticSeverity.Error).ToArray();

    private static Diagnostic[] CompileWithAdapter(string source) =>
        Consumer.AddReferences(
                MetadataReference.CreateFromFile(typeof(IServiceProvider).Assembly.Location),
                MetadataReference.CreateFromFile(typeof(UnsafeServiceProviderAdapter).Assembly.Location),
                MetadataReference.CreateFromFile(typeof(AsyncServiceScope).Assembly.Location))
            .AddSyntaxTrees(CSharpSyntaxTree.ParseText("using System; using Xania.IoC; using Xania.IoC.AspNetCore;\n" + source))
            .GetDiagnostics().Where(d => d.Severity == DiagnosticSeverity.Error).ToArray();
}
