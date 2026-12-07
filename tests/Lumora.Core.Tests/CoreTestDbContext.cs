using Lumora.Core.Infrastructure.Persistence;
using Microsoft.EntityFrameworkCore;

namespace Lumora.Core.Tests;

/// <summary>The Core model alone, as a product context sees it before adding its own tables.</summary>
public class CoreTestDbContext : CoreDbContext
{
    public CoreTestDbContext(DbContextOptions<CoreTestDbContext> options) : base(options)
    {
    }
}
