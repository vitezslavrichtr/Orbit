using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Design;

namespace Orbit.Data;

/// <summary>Used by `dotnet ef migrations` at design time only.</summary>
public sealed class OrbitDbContextFactory : IDesignTimeDbContextFactory<OrbitDbContext>
{
    public OrbitDbContext CreateDbContext(string[] args)
    {
        var builder = new DbContextOptionsBuilder<OrbitDbContext>();
        builder.UseSqlite($"Data Source={OrbitDbContext.GetDefaultDbPath()}");
        return new OrbitDbContext(builder.Options);
    }
}
