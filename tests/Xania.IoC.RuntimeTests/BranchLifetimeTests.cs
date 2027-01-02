using System;
using System.Threading.Tasks;
using Microsoft.AspNetCore.Builder;
using Microsoft.AspNetCore.Http;
using Xania.IoC.AspNetCore;
using Xunit;

namespace Xania.IoC.RuntimeTests;

public class BranchLifetimeTests
{
    [Fact]
    public async Task ConcurrentBranchesIsolateRequestsAndShareTheHostOwnedSingleton()
    {
        var name = new ServiceKey<string, Scoped>();
        var singleton = new ServiceKey<ApplicationService, Singleton>();
        var request = new ServiceKey<RequestService, Scoped>();
        var root = ServiceRegistry.Empty
            .Register(name.Bind(() => "root"))
            .Register(singleton.Bind(() => new ApplicationService()))
            .Register(request.Bind(name, singleton, (value, shared) => new RequestService(value, shared)));
        var left = root.Override(name, name.Bind(() => "left"));
        var right = root.Override(name, name.Bind(() => "right"));

        var builder = WebApplication.CreateBuilder();
        builder.Services.AddXaniaApplication();
        RequestService leftService;
        RequestService rightService;
        var failure = new InvalidOperationException("Request failed.");

        await using (var host = builder.Build())
        {
            var pipeline = new ApplicationBuilder(host.Services);
            pipeline.Map("/left", branch => Configure(branch, left));
            pipeline.Map("/right", branch => Configure(branch, right));
            var send = pipeline.Build();
            var leftContext = new DefaultHttpContext();
            leftContext.Request.Path = "/left";
            var rightContext = new DefaultHttpContext();
            rightContext.Request.Path = "/right";
            var resume = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
            leftContext.Items[typeof(Task)] = resume.Task;
            rightContext.Items[typeof(Task)] = resume.Task;
            var leftResponse = send(leftContext);
            var rightResponse = send(rightContext);
            try
            {
                leftService = Assert.IsType<RequestService>(leftContext.Items[request]);
                rightService = Assert.IsType<RequestService>(rightContext.Items[request]);
                Assert.False(leftResponse.IsCompleted);
                Assert.False(rightResponse.IsCompleted);
                Assert.Equal("left", leftService.Name);
                Assert.Equal("right", rightService.Name);
                Assert.Same(leftService.Shared, rightService.Shared);
                Assert.Equal(0, leftService.DisposeCount);
                Assert.Equal(0, rightService.DisposeCount);
            }
            finally
            {
                resume.SetResult();
                await leftResponse;
                Assert.Same(failure, await Assert.ThrowsAsync<InvalidOperationException>(() => rightResponse));
            }

            Assert.Null(leftContext.Features.Get<XaniaRequestLifetime>());
            Assert.Null(rightContext.Features.Get<XaniaRequestLifetime>());
            Assert.Equal(1, leftService.DisposeCount);
            Assert.Equal(1, rightService.DisposeCount);
            Assert.Equal(0, leftService.Shared.DisposeCount);

            var later = new DefaultHttpContext();
            later.Request.Path = "/left";
            later.Items[typeof(Task)] = Task.CompletedTask;
            await send(later);
            var laterService = Assert.IsType<RequestService>(later.Items[request]);
            Assert.NotSame(leftService, laterService);
            Assert.Same(leftService.Shared, laterService.Shared);
            Assert.Equal(1, laterService.DisposeCount);
            Assert.Equal(0, laterService.Shared.DisposeCount);
        }

        Assert.Equal(1, leftService.Shared.DisposeCount);

        void Configure(IApplicationBuilder branch, ServiceRegistry registrations)
        {
            branch.UseXaniaBranch(registrations);
            branch.Run(async context =>
            {
                var lifetime = Assert.IsType<XaniaRequestLifetime>(context.Features.Get<XaniaRequestLifetime>());
                var instance = await lifetime.Scope.Resolve(lifetime.Registrations, request);
                Assert.Same(instance, await lifetime.Scope.Resolve(lifetime.Registrations, request));
                context.Items[request] = instance;
                await (Task)context.Items[typeof(Task)]!;
                if (registrations == right)
                    throw failure;
            });
        }
    }

    private sealed class ApplicationService : IAsyncDisposable
    {
        public int DisposeCount { get; private set; }

        public async ValueTask DisposeAsync()
        {
            await Task.Yield();
            DisposeCount++;
        }
    }

    private sealed class RequestService(string name, ApplicationService shared) : IAsyncDisposable
    {
        public string Name { get; } = name;
        public ApplicationService Shared { get; } = shared;
        public int DisposeCount { get; private set; }

        public async ValueTask DisposeAsync()
        {
            await Task.Yield();
            DisposeCount++;
        }
    }
}
