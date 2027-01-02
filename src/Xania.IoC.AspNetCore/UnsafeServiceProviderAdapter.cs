using System;
using Microsoft.Extensions.DependencyInjection;

namespace Xania.IoC.AspNetCore;

/// <summary>Allows host code to perform unrestricted lookups in a framework provider.</summary>
/// <remarks>
/// The provider is borrowed. Its owner remains responsible for disposing it.
/// Keep this adapter at the host boundary, outside typed factory declarations.
/// </remarks>
public sealed class UnsafeServiceProviderAdapter
{
    private readonly IServiceProvider provider;

    public UnsafeServiceProviderAdapter(IServiceProvider provider)
    {
        ArgumentNullException.ThrowIfNull(provider);
        this.provider = provider;
    }

    /// <summary>Returns the framework service, or null if the provider cannot resolve its type.</summary>
    public object? GetService(Type serviceType) => provider.GetService(serviceType);

    /// <summary>Creates a framework scope that the caller owns and must dispose.</summary>
    public AsyncServiceScope CreateAsyncScope() => provider.CreateAsyncScope();
}
