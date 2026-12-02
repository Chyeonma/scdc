using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Storage;
using Npgsql;
using SCDC.Contracts.Community;
using SCDC.Contracts.Identity;
using SCDC.Messaging.Application;
using SCDC.Messaging.Domain;
using SCDC.Messaging.Infrastructure.Access;

namespace SCDC.Messaging.Infrastructure.Persistence;

internal sealed partial class MessagingData : IChannelHistoryData, IChannelMessageData, IChannelRealtimeData
{
    public Task EnsureChannelAccessAsync(IdentityPermit identityPermit, ChannelAccessPermit communityPermit, CancellationToken ct) =>
        MessagingPersistenceErrors.RunAsync(async () =>
        {
            await channelAccess.EnsureAsync(db, identityPermit, communityPermit, ct);
            return true;
        });

    public Task<IMessagingTransaction> BeginChannelAsync(
        IdentityPermit identityPermit,
        ChannelAccessPermit communityPermit,
        CancellationToken ct) => MessagingPersistenceErrors.RunAsync(async () =>
    {
        var owner = await session.BeginAsync(ct);
        var work = new ChannelWork(db, owner, channelAccess, identityPermit, communityPermit);
        try
        {
            await db.Database.UseTransactionAsync(session.Transaction, ct);
            await channelAccess.AdmitAsync(db, identityPermit, communityPermit, ct);
            return (IMessagingTransaction)work;
        }
        catch
        {
            await work.DisposeAsync();
            throw;
        }
    });

    public Task<ChatSpace?> LockChannelSpaceAsync(Guid serverId, Guid channelId, bool writer, CancellationToken ct) =>
        MessagingPersistenceErrors.RunAsync(async () =>
        {
            var connection = (NpgsqlConnection)db.Database.GetDbConnection();
            var transaction = (NpgsqlTransaction)(db.Database.CurrentTransaction?.GetDbTransaction()
                ?? throw new InvalidOperationException("A local Messaging transaction is required."));

            await using var lockCmd = new NpgsqlCommand(
                $"SELECT space_type, status, deleted_at IS NOT NULL, provision_state, provision_operation_id FROM messaging.spaces WHERE id = @channel FOR {(writer ? "UPDATE" : "SHARE")}",
                connection, transaction);
            lockCmd.Parameters.AddWithValue("channel", channelId);

            Guid? provisionOp;
            await using (var reader = await lockCmd.ExecuteReaderAsync(ct))
            {
                if (!await reader.ReadAsync(ct)) return null;
                var spaceType = reader.GetInt16(0);
                var status = reader.GetInt16(1);
                var isDeleted = reader.GetBoolean(2);
                var provisionState = reader.GetInt16(3);
                provisionOp = reader.IsDBNull(4) ? null : reader.GetGuid(4);
                if (spaceType != 3 || status != 1 || isDeleted || provisionState != 1)
                    return null;
            }

            await using (var provCmd = new NpgsqlCommand("""
                SELECT operation_id, server_id, phase
                FROM messaging.channel_provisions
                WHERE channel_id = @channel
                """, connection, transaction))
            {
                provCmd.Parameters.AddWithValue("channel", channelId);
                await using var provReader = await provCmd.ExecuteReaderAsync(ct);
                if (await provReader.ReadAsync(ct))
                {
                    var opId = provReader.GetGuid(0);
                    var boundServer = provReader.IsDBNull(1) ? Guid.Empty : provReader.GetGuid(1);
                    var phase = provReader.GetInt16(2);
                    if (provisionOp != opId || boundServer != serverId || phase != 1)
                        return null;
                }
                else if (provisionOp is not null)
                {
                    return null;
                }
            }

            return await (writer ? db.Spaces : db.Spaces.AsNoTracking())
                .SingleOrDefaultAsync(s => s.Id == channelId && s.SpaceType == 3 && s.Status == 1 && s.DeletedAt == null, ct);
        });

    private sealed class ChannelWork(
        MessagingDbContext db,
        MessagingSession.Owner owner,
        MessagingChannelAccess channelAccess,
        IdentityPermit identityPermit,
        ChannelAccessPermit communityPermit) : IMessagingTransaction
    {
        private bool disposed;
        public Task CommitAsync(CancellationToken ct) => MessagingPersistenceErrors.RunAsync(async () =>
        {
            await channelAccess.EnsureAsync(db, identityPermit, communityPermit, ct);
            await owner.CommitAsync(ct);
            return true;
        });

        public async ValueTask DisposeAsync()
        {
            if (disposed) return;
            disposed = true;
            await MessagingPersistenceErrors.RunAsync(async () =>
            {
                try { await db.Database.UseTransactionAsync(null, CancellationToken.None); }
                finally { await owner.DisposeAsync(); }
                return true;
            });
        }
    }
}

