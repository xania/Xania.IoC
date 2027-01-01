using System;
using System.Reflection;
using System.Threading.Tasks;
using Xania.IoC;

internal static class Program
{
    public static async Task Main()
    {
        Console.WriteLine(Assembly.Load("Xania.IoC").FullName);

        var greeting = new ServiceKey<string, Singleton>();
        var name = new ServiceKey<string, Scoped>();
        var message = new ServiceKey<string, Scoped>();
        var factory = message.Bind(greeting, name, (text, recipient) => $"{text}, {recipient}!");

        if (factory.Key != message || factory.Dependencies.Count != 2 ||
            factory.Dependencies[0] != greeting || factory.Dependencies[1] != name)
            throw new InvalidOperationException("The factory must preserve the declared keys in order.");

        var layer = ServiceRegistry.Empty
            .Register(greeting.Bind(() => "Hello"))
            .Register(name.BindAsync(() => new ValueTask<string>("Amsterdam")))
            .Register(factory);
        using (var application = new LifetimeHost().CreateApplication())
        {
            var scope = application.CreateScope();
            try
            {
                if (await scope.Resolve(layer, message) != "Hello, Amsterdam!")
                    throw new InvalidOperationException("The packaged async resolution contract failed.");
            }
            finally
            {
                await scope.DisposeAsync();
            }
        }
    }
}
