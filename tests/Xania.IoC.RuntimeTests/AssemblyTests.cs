using System.Reflection;
using Xunit;

namespace Xania.IoC.RuntimeTests;

public class AssemblyTests
{
    [Theory]
    [InlineData("Xania.IoC")]
    [InlineData("Xania.IoC.AspNetCore")]
    public void IntegrationLoadsNet10AssembliesWithoutMapper(string name)
    {
        var assembly = Assembly.Load(name);
        var references = assembly.GetReferencedAssemblies();
        Assert.Contains(references, reference => reference.Name == "System.Runtime" && reference.Version?.Major == 10);
        Assert.DoesNotContain(references,
            reference => reference.Name?.Contains("ObjectMapper") == true);
    }
}
