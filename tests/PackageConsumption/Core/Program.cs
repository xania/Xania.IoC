using System;
using System.Reflection;
using Xania.IoC;

internal static class Program
{
    public static void Main()
    {
        Console.WriteLine(Assembly.Load("Xania.IoC").FullName);

        var greeting = new ServiceKey<string, Singleton>();
        var name = new ServiceKey<string, Scoped>();
        var message = new ServiceKey<string, Scoped>();
        var factory = message.Bind(greeting, name, (text, recipient) => $"{text}, {recipient}!");

        if (factory.Key != message || factory.Dependencies.Count != 2 ||
            factory.Dependencies[0] != greeting || factory.Dependencies[1] != name)
            throw new InvalidOperationException("The factory must preserve the declared keys in order.");
    }
}
