using System.Data.Common;
using Microsoft.EntityFrameworkCore.Diagnostics;

namespace PixivBookmarkManager.Core.Data;

/// <summary>
/// Applies connection-scoped SQLite pragmas (busy_timeout, synchronous, foreign_keys)
/// every time a SQLite connection is opened, since these pragmas are not persisted in the DB header.
/// </summary>
public sealed class SqlitePragmaConnectionInterceptor : DbConnectionInterceptor
{
    private const string PragmaSql =
        "PRAGMA busy_timeout=5000; PRAGMA synchronous=NORMAL; PRAGMA foreign_keys=ON;";

    public override void ConnectionOpened(DbConnection connection, ConnectionEndEventData eventData)
    {
        ApplyPragmas(connection);
        base.ConnectionOpened(connection, eventData);
    }

    public override async Task ConnectionOpenedAsync(
        DbConnection connection,
        ConnectionEndEventData eventData,
        CancellationToken cancellationToken = default)
    {
        await ApplyPragmasAsync(connection, cancellationToken);
        await base.ConnectionOpenedAsync(connection, eventData, cancellationToken);
    }

    private static void ApplyPragmas(DbConnection connection)
    {
        try
        {
            using var cmd = connection.CreateCommand();
            cmd.CommandText = PragmaSql;
            cmd.ExecuteNonQuery();
        }
        catch
        {
            // Ignore pragma failures on constrained/non-SQLite connections.
        }
    }

    private static async Task ApplyPragmasAsync(DbConnection connection, CancellationToken ct)
    {
        try
        {
            await using var cmd = connection.CreateCommand();
            cmd.CommandText = PragmaSql;
            await cmd.ExecuteNonQueryAsync(ct);
        }
        catch
        {
            // Ignore pragma failures on constrained/non-SQLite connections.
        }
    }
}
