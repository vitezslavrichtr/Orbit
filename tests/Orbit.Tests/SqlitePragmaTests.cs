using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;
using Orbit.Data;

namespace Orbit.Tests;

/// <summary>
/// Pins the connection-level PRAGMAs the runtime DI path applies. Under a 24/7 scanner the default
/// rollback journal + zero busy_timeout was the direct cause of "database is locked" errors when
/// the scan loop's writes contended with the Discord bot's / UI's reads; WAL + a 5s busy_timeout
/// turn those into brief waits instead of thrown exceptions.
/// </summary>
public sealed class SqlitePragmaTests : IDisposable
{
    private readonly string _path = Path.Combine(Path.GetTempPath(), $"orbit-pragma-{Guid.NewGuid():N}.db");

    public void Dispose()
    {
        Microsoft.Data.Sqlite.SqliteConnection.ClearAllPools();
        try { File.Delete(_path); } catch (IOException) { /* temp */ }
        try { File.Delete(_path + "-wal"); } catch (IOException) { /* temp */ }
        try { File.Delete(_path + "-shm"); } catch (IOException) { /* temp */ }
    }

    [Fact]
    public async Task AddOrbitData_OpensConnectionsInWalModeWithA5sBusyTimeout()
    {
        var services = new ServiceCollection();
        services.AddOrbitData(_path);
        await using var provider = services.BuildServiceProvider();
        var factory = provider.GetRequiredService<IDbContextFactory<OrbitDbContext>>();

        await using var db = await factory.CreateDbContextAsync();

        // Open through EF so the ConnectionOpened interceptor fires on this connection (busy_timeout
        // is per-connection and not persisted, so it must be observed on an intercepted open).
        await db.Database.OpenConnectionAsync();
        try
        {
            var connection = db.Database.GetDbConnection();

            await using var journalCmd = connection.CreateCommand();
            journalCmd.CommandText = "PRAGMA journal_mode;";
            var journalMode = (string?)await journalCmd.ExecuteScalarAsync();

            await using var timeoutCmd = connection.CreateCommand();
            timeoutCmd.CommandText = "PRAGMA busy_timeout;";
            var busyTimeout = Convert.ToInt32(await timeoutCmd.ExecuteScalarAsync());

            Assert.Equal("wal", journalMode, ignoreCase: true);
            Assert.Equal(5000, busyTimeout);
        }
        finally
        {
            await db.Database.CloseConnectionAsync();
        }
    }
}
