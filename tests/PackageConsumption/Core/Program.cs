using System;
using System.Reflection;

internal static class Program
{
    public static void Main() => Console.WriteLine(Assembly.Load("Xania.IoC").FullName);
}
