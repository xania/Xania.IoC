using System;
using System.IO;
using System.Linq;
using Microsoft.CodeAnalysis;
using Microsoft.CodeAnalysis.CSharp;
using Xunit;

namespace Xania.IoC.CompilationTests;

public class CoreReferenceTests
{
    [Fact]
    public void CompilerCanReadNetStandardCoreWithoutMapper()
    {
        var core = MetadataReference.CreateFromFile(Path.Combine(AppContext.BaseDirectory, "Xania.IoC.dll"));
        var compilation = CSharpCompilation.Create("Consumer", references: [core]);
        var assembly = Assert.IsAssignableFrom<IAssemblySymbol>(compilation.GetAssemblyOrModuleSymbol(core));

        Assert.Equal("Xania.IoC", assembly.Name);
        var references = assembly.Modules.Single().ReferencedAssemblies;
        Assert.Contains(references, reference => reference.Name == "netstandard" && reference.Version.Major == 2
            && reference.Version.Minor == 0);
        Assert.DoesNotContain(references, reference => reference.Name.Contains("ObjectMapper"));
    }
}
