using System;
using System.Threading.Tasks;
using Microsoft.Extensions.DependencyInjection;
using Xania.IoC.AspNetCore;
using Xunit;

namespace Xania.IoC.RuntimeTests;

public class UnsafeServiceProviderAdapterTests
{
    [Fact]
    public async Task HostLookupsUseTheBorrowedProvider()
    {
        await using var provider = new ServiceCollection()
            .AddSingleton<Resource>()
            .AddScoped<ScopedResource>()
            .BuildServiceProvider(validateScopes: true);
        var host = new UnsafeServiceProviderAdapter(provider);

        Assert.Same(provider.GetRequiredService<Resource>(), host.GetService(typeof(Resource)));
        Assert.Null(host.GetService(typeof(string)));
        Assert.Throws<InvalidOperationException>(() => host.GetService(typeof(ScopedResource)));
    }

    [Fact]
    public async Task CallerOwnedScopesDisposeTheirResourcesAndLeaveTheHostAlive()
    {
        var provider = new ServiceCollection()
            .AddSingleton<Resource>()
            .AddScoped<ScopedResource>()
            .BuildServiceProvider(validateScopes: true);
        var host = new UnsafeServiceProviderAdapter(provider);
        Resource singleton;
        ScopedResource first;
        await using (provider)
        {
            singleton = Assert.IsType<Resource>(host.GetService(typeof(Resource)));
            await using (var scope = host.CreateAsyncScope())
            {
                var scoped = new UnsafeServiceProviderAdapter(scope.ServiceProvider);
                first = Assert.IsType<ScopedResource>(scoped.GetService(typeof(ScopedResource)));
                Assert.Same(first, scoped.GetService(typeof(ScopedResource)));
                Assert.Same(singleton, scoped.GetService(typeof(Resource)));
                Assert.Equal(0, first.DisposalCount);
            }

            Assert.Equal(1, first.DisposalCount);
            await using (var scope = host.CreateAsyncScope())
            {
                var scoped = new UnsafeServiceProviderAdapter(scope.ServiceProvider);
                Assert.NotSame(first, scoped.GetService(typeof(ScopedResource)));
            }
            Assert.Equal(0, singleton.DisposalCount);
            Assert.Same(singleton, host.GetService(typeof(Resource)));
        }
        Assert.Equal(1, singleton.DisposalCount);
    }

    private class Resource : IAsyncDisposable
    {
        public int DisposalCount { get; private set; }

        public ValueTask DisposeAsync()
        {
            DisposalCount++;
            return default;
        }
    }

    private sealed class ScopedResource : Resource;
}
