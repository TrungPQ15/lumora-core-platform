using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;

namespace Lumora.Core.Infrastructure.Persistence;

public static class LumoraDbContextServiceCollectionExtensions
{
    /// <summary>
    /// Registers the product's database context and exposes it as <see cref="CoreDbContext"/>, so Core
    /// repositories and the product's repositories share one context (and one transaction) per scope.
    /// Every host of a product (API, Functions) registers its context through this method.
    /// </summary>
    public static IServiceCollection AddLumoraDbContext<TDbContext>(
        this IServiceCollection services, Action<DbContextOptionsBuilder> configure)
        where TDbContext : CoreDbContext
    {
        // Background work is announced when a save leaves a waiting row (owner, 2026-11-25: messages, not polling).
        services.AddScoped<Lumora.Core.Infrastructure.Features.Shared.Messaging.BackgroundWorkSaveInterceptor>();
        services.AddDbContext<TDbContext>((provider, options) =>
        {
            configure(options);
            options.AddInterceptors(provider.GetRequiredService<Lumora.Core.Infrastructure.Features.Shared.Messaging.BackgroundWorkSaveInterceptor>());
        });
        services.AddScoped<CoreDbContext>(provider => provider.GetRequiredService<TDbContext>());
        return services;
    }
}
