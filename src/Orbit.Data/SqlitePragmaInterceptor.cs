using System.Data.Common;
using Microsoft.EntityFrameworkCore.Diagnostics;

namespace Orbit.Data;

/// <summary>
/// Applies the connection-level PRAGMAs that make a single SQLite file safe for Orbit's
/// concurrency shape: a long-lived background scan loop writing snapshots, the Discord bot's
/// background tasks reading stats, and many activity-log writes — all against one file, for days.
///
/// - <c>journal_mode=WAL</c>: writers no longer block readers (and vice-versa), which is the
///   default rollback journal's behaviour and the direct cause of "database is locked" errors
///   under the concurrent reader/writer load above. WAL is persisted on the DB file, so running
///   it every open is idempotent.
/// - <c>busy_timeout=5000</c>: when two connections DO contend (unavoidable during a WAL
///   checkpoint), wait up to 5s for the lock instead of throwing SQLITE_BUSY immediately. This is
///   per-connection, so it must be set on every open.
///
/// NOTE: this does NOT make two separate Orbit processes safe — that is what the single-instance
/// guard in App.OnStartup is for. WAL only coordinates connections within (and across) processes
/// at the SQLite level; it cannot coordinate the app's per-process money-safety state.
/// </summary>
public sealed class SqlitePragmaInterceptor : DbConnectionInterceptor
{
    public override void ConnectionOpened(DbConnection connection, ConnectionEndEventData eventData)
    {
        Apply(connection);
        base.ConnectionOpened(connection, eventData);
    }

    public override async Task ConnectionOpenedAsync(
        DbConnection connection, ConnectionEndEventData eventData, CancellationToken cancellationToken = default)
    {
        Apply(connection);
        await base.ConnectionOpenedAsync(connection, eventData, cancellationToken);
    }

    private static void Apply(DbConnection connection)
    {
        using var command = connection.CreateCommand();
        command.CommandText = "PRAGMA journal_mode=WAL; PRAGMA busy_timeout=5000;";
        command.ExecuteNonQuery();
    }
}
