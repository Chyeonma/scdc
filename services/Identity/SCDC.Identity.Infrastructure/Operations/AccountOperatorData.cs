using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Storage;
using Npgsql;
using SCDC.Modules.Identity.Application;
using SCDC.Modules.Identity.Domain;
using SCDC.Modules.Identity.Infrastructure.Persistence;

namespace SCDC.Modules.Identity.Infrastructure.Services;

internal sealed class AccountOperatorData(IdentityDbContext db) : IAccountOperatorData
{
    public async Task<IIdentityTransaction> BeginAsync(Guid userId, CancellationToken ct)
    {
        var tx = await db.Database.BeginTransactionAsync(ct);
        try { await db.LockUserAsync(userId, ct, allowPending: true); return new IdentityAccountTransaction(db, tx); }
        catch { await tx.DisposeAsync(); throw; }
    }
    public Task<User?> LoadAsync(Guid userId, CancellationToken ct, bool includeSessions = false)
    {
        IQueryable<User> query = db.Users.Include(u => u.Emails).Include(u => u.SecurityState);
        if (includeSessions) query = query.Include(u => u.Sessions);
        return query.SingleOrDefaultAsync(u => u.Id == userId, ct);
    }
    public Task<bool> HasPendingAsync(Guid userId, CancellationToken ct) => db.Database.SqlQuery<Guid>($"SELECT operation_id AS \"Value\" FROM identity.access_changes WHERE user_id={userId} AND phase=0").AnyAsync(ct);
    public async Task<OperatorReceipt?> ReadAsync(Guid operationId, CancellationToken ct)
    {
        var connection = (NpgsqlConnection)db.Database.GetDbConnection();
        if (connection.State != System.Data.ConnectionState.Open) await db.Database.OpenConnectionAsync(ct);
        await using var cmd = new NpgsqlCommand("""
            SELECT r.user_id,r.fingerprint,c.phase,c.version FROM identity.operator_requests r
            JOIN identity.access_changes c USING(operation_id) WHERE r.operation_id=@operation
            """, connection, (NpgsqlTransaction?)db.Database.CurrentTransaction?.GetDbTransaction());
        cmd.Parameters.AddWithValue("operation", operationId);
        await using var row = await cmd.ExecuteReaderAsync(ct);
        return await row.ReadAsync(ct) ? new(row.GetGuid(0), row.GetString(1),
            new(operationId, row.GetInt16(2) == 1 ? "committed" : row.GetInt16(2) == 0 ? "fencing" : "aborted", row.GetInt64(3))) : null;
    }
    public async Task<bool> AcceptAsync(AccountOperation command, string fingerprint, CancellationToken ct)
    {
        await using var cmd = new NpgsqlCommand("""
            INSERT INTO identity.operator_requests(operation_id,user_id,fingerprint)
            VALUES(@operation,@user,@fingerprint) ON CONFLICT DO NOTHING RETURNING true
            """, (NpgsqlConnection)db.Database.GetDbConnection(), (NpgsqlTransaction)db.Database.CurrentTransaction!.GetDbTransaction());
        cmd.Parameters.AddWithValue("operation", command.OperationId); cmd.Parameters.AddWithValue("user", command.UserId);
        cmd.Parameters.AddWithValue("fingerprint", fingerprint);
        return await cmd.ExecuteScalarAsync(ct) is true;
    }
}
