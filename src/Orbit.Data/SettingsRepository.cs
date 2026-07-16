using Microsoft.EntityFrameworkCore;

namespace Orbit.Data;

/// <summary>Key-value store for non-secret settings only. API keys live in Orbit.Security, never here.</summary>
public sealed class SettingsRepository(IDbContextFactory<OrbitDbContext> contextFactory)
{
    public async Task<string?> GetAsync(string key, CancellationToken ct = default)
    {
        await using var db = await contextFactory.CreateDbContextAsync(ct);
        var entity = await db.Settings.FindAsync([key], ct);
        return entity?.Value;
    }

    public async Task SetAsync(string key, string value, CancellationToken ct = default)
    {
        await using var db = await contextFactory.CreateDbContextAsync(ct);
        var entity = await db.Settings.FindAsync([key], ct);
        if (entity is null)
        {
            db.Settings.Add(new SettingEntity { Key = key, Value = value });
        }
        else
        {
            entity.Value = value;
        }
        await db.SaveChangesAsync(ct);
    }
}
