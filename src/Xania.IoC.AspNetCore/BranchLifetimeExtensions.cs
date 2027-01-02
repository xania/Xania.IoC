using System;
using Microsoft.AspNetCore.Builder;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.DependencyInjection.Extensions;

namespace Xania.IoC.AspNetCore;

public static class BranchLifetimeExtensions
{
    /// <summary>Registers a Xania application lifetime owned by the ASP.NET Core host.</summary>
    public static IServiceCollection AddXaniaApplication(this IServiceCollection services)
    {
        services.TryAddSingleton(_ => new LifetimeHost().CreateApplication());
        return services;
    }

    /// <summary>Creates a request lifetime using the immutable registrations for this pipeline branch.</summary>
    public static IApplicationBuilder UseXaniaBranch(this IApplicationBuilder branch, ServiceRegistry registrations)
    {
        ArgumentNullException.ThrowIfNull(branch);
        ArgumentNullException.ThrowIfNull(registrations);

        var application = branch.ApplicationServices.GetRequiredService<ApplicationLifetime>();
        return branch.Use(next => async context =>
        {
            await using var scope = application.CreateScope();
            var previous = context.Features.Get<XaniaRequestLifetime>();
            context.Features.Set(new XaniaRequestLifetime(registrations, scope));
            try
            {
                await next(context);
            }
            finally
            {
                context.Features.Set(previous);
            }
        });
    }
}
