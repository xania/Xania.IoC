using System;
using System.Reflection;
using Microsoft.AspNetCore.Builder;

Console.WriteLine(typeof(WebApplication).Assembly.FullName);
Console.WriteLine(Assembly.Load("Xania.IoC.AspNetCore").FullName);
Console.WriteLine(Assembly.Load("Xania.IoC").FullName);
