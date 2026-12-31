using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Storage;
using Npgsql;
using SCDC.Contracts.Identity;
using SCDC.Messaging.Application;
using SCDC.Messaging.Domain;
using SCDC.Messaging.Infrastructure.Access;

namespace SCDC.Messaging.Infrastructure.Persistence;

internal sealed partial class MessagingData(MessagingDbContext db, MessagingSession session, MessagingIdentityAccess access, MessagingChannelAccess channelAccess) : IMessageData, IDirectConversationData, IHistoryData, IInboxData, IConversationData, IGroupData, IGroupMessageData
{
    public Task<IMessagingTransaction> BeginAsync(IdentityPermit permit, CancellationToken ct) => BeginAsync([permit], ct);
    public Task<IMessagingTransaction> BeginAsync(IReadOnlyList<IdentityPermit> permits, CancellationToken ct) => MessagingPersistenceErrors.RunAsync(async () =>
    {
        var owner = await session.BeginAsync(ct);
        var work = new Work(db, owner, access, permits);
        try
        {
            await db.Database.UseTransactionAsync(session.Transaction, ct);
            await access.AdmitAsync(db, permits, ct);
            return (IMessagingTransaction)work;
        }
        catch { await work.DisposeAsync(); throw; }
    });
    public Task SaveAsync(CancellationToken ct) => MessagingPersistenceErrors.RunAsync(async () =>
    {
        try { await db.SaveChangesAsync(ct); }
        catch (DbUpdateException error) when (error.InnerException is PostgresException { SqlState: PostgresErrorCodes.UniqueViolation, ConstraintName: "ux_direct_conversations_pair" })
        { throw new DirectConversationRaceException(error); }
        return true;
    });
    public void ClearChanges() => db.ChangeTracker.Clear();
    public void AddMembers(params SpaceMember[] members) => db.SpaceMembers.AddRange(members);
    public Task LockSpaceAsync(Guid space, bool writer, CancellationToken ct) => MessagingPersistenceErrors.RunAsync(async () =>
    {
        if (writer) await db.Database.SqlQuery<Guid>($"SELECT id AS \"Value\" FROM messaging.spaces WHERE id={space} FOR UPDATE").ToListAsync(ct);
        else await db.Database.SqlQuery<Guid>($"SELECT id AS \"Value\" FROM messaging.spaces WHERE id={space} FOR SHARE").ToListAsync(ct);
        return true;
    });
    public void Add(TextMessage value) => db.Set<TextMessage>().Add(value);
    public void Add(SendOperation value) => db.Set<SendOperation>().Add(value);
    public void Add(MessageOutbox value) => db.Set<MessageOutbox>().Add(value);
    public void Add(ChatSpace value) => db.Set<ChatSpace>().Add(value);
    public void Add(DirectConversation value) => db.Set<DirectConversation>().Add(value);

    public Task<DirectConversation?> ReadPairAsync(Guid space, CancellationToken cancellationToken) => MessagingPersistenceErrors.RunAsync(() =>
        db.DirectConversations.AsNoTracking().SingleOrDefaultAsync(p => p.SpaceId == space, cancellationToken));

    public Task<bool> HasSendOperationAsync(Guid space, Guid actor, Guid client, CancellationToken cancellationToken) => MessagingPersistenceErrors.RunAsync(() =>
        db.SendOperations.AsNoTracking().AnyAsync(o => o.SpaceId == space && o.AuthorUserId == actor && o.ClientMessageId == client, cancellationToken));

    public Task<ChatSpace?> TrackActiveSpaceAsync(Guid space, CancellationToken cancellationToken) => MessagingPersistenceErrors.RunAsync(() =>
        db.Spaces.SingleOrDefaultAsync(s => s.Id == space
                    && s.SpaceType == 1 && s.Status != 3 && s.DeletedAt == null, cancellationToken));

    public Task<List<Guid>> ReadMembersAsync(Guid space, CancellationToken cancellationToken) => MessagingPersistenceErrors.RunAsync(() =>
        db.SpaceMembers.AsNoTracking().Where(m => m.SpaceId == space
                    && m.MembershipStatus == 1 && m.LeftAt == null).Select(m => m.UserId).ToListAsync(cancellationToken));

    public Task<SendOperation?> ReadSendOperationAsync(Guid space, Guid actor, Guid client, CancellationToken cancellationToken) => MessagingPersistenceErrors.RunAsync(() =>
        db.SendOperations.AsNoTracking().SingleOrDefaultAsync(o => o.SpaceId == space
                    && o.AuthorUserId == actor && o.ClientMessageId == client, cancellationToken));

    public Task<TextMessage> ReadReplayedMessageAsync(Guid messageId, Guid space, CancellationToken cancellationToken) => MessagingPersistenceErrors.RunAsync(() =>
        db.Messages.AsNoTracking().SingleAsync(m => m.Id == messageId && m.SpaceId == space, cancellationToken));

    public Task<bool> HasActiveSpaceAsync(Guid space, CancellationToken cancellationToken) => MessagingPersistenceErrors.RunAsync(() =>
        db.Spaces.AsNoTracking().AnyAsync(s => s.Id == space && s.SpaceType == 1 && s.Status != 3 && s.DeletedAt == null, cancellationToken));

    public Task<TextMessage?> TrackMessageAsync(Guid message, Guid space, CancellationToken cancellationToken) => MessagingPersistenceErrors.RunAsync(() =>
        db.Messages.SingleOrDefaultAsync(m => m.Id == message && m.SpaceId == space, cancellationToken));

    public Task<DirectConversation?> ReadPairByUsersAsync(Guid low, Guid high, CancellationToken cancellationToken) => MessagingPersistenceErrors.RunAsync(() =>
        db.DirectConversations.AsNoTracking().SingleOrDefaultAsync(d => d.UserLowId == low && d.UserHighId == high, cancellationToken));

    public Task<ChatSpace?> ReadActiveSpaceAsync(Guid space, CancellationToken cancellationToken) => MessagingPersistenceErrors.RunAsync(() =>
        db.Spaces.AsNoTracking().SingleOrDefaultAsync(s => s.Id == space && s.SpaceType == 1 && s.Status != 3 && s.DeletedAt == null, cancellationToken));

    public Task<List<InboxRow>> ReadInboxRowsAsync(Guid actor, int limit, InboxPosition? position, CancellationToken cancellationToken)
        => MessagingPersistenceErrors.RunAsync(async () =>
    {
        var query = from member in db.SpaceMembers.AsNoTracking()
                    join space in db.Spaces.AsNoTracking() on member.SpaceId equals space.Id
                    join pair in db.DirectConversations.AsNoTracking() on space.Id equals pair.SpaceId
                    where member.UserId == actor && member.MembershipStatus == 1 && member.LeftAt == null
                        && space.SpaceType == 1 && space.Status != 3 && space.DeletedAt == null
                        && (pair.UserLowId == actor || pair.UserHighId == actor)
                    select new { Space = space, Pair = pair };
        if (position is not null)
        {
            query = position.Activity is null
                ? query.Where(x => x.Space.LastActivityAt == null && x.Space.Id.CompareTo(position.Id) > 0)
                : query.Where(x => x.Space.LastActivityAt == null || x.Space.LastActivityAt < position.Activity
                    || (x.Space.LastActivityAt == position.Activity && x.Space.Id.CompareTo(position.Id) > 0));
        }
        return await query.OrderByDescending(x => x.Space.LastActivityAt != null)
            .ThenByDescending(x => x.Space.LastActivityAt).ThenBy(x => x.Space.Id)
            .Take(limit + 1).Select(x => new InboxRow(x.Space, x.Pair)).ToListAsync(cancellationToken);
    });
    public Task<List<Guid>> ReadVisibleInboxIdsAsync(Guid[] ids, Guid actor, CancellationToken cancellationToken)
        => MessagingPersistenceErrors.RunAsync(async () =>
    {
        await db.Database.SqlQueryRaw<Guid>("SELECT id AS \"Value\" FROM messaging.spaces WHERE id=ANY(@ids) ORDER BY id FOR SHARE",
            new NpgsqlParameter("ids", ids)).ToListAsync(cancellationToken);
        return await db.SpaceMembers.AsNoTracking().Where(m => ids.Contains(m.SpaceId)
            && m.UserId == actor && m.MembershipStatus == 1 && m.LeftAt == null)
            .Join(db.Spaces.Where(s => s.Status != 3 && s.DeletedAt == null), m => m.SpaceId, s => s.Id, (m, s) => s.Id)
            .ToListAsync(cancellationToken);
    });
    public Task<List<HistoryRow>> ReadHistoryRowsAsync(Guid space, long frontier, long position, bool forward, bool hasCursor, int limit, CancellationToken cancellationToken)
        => MessagingPersistenceErrors.RunAsync(async () =>
    {
        var connection = (NpgsqlConnection)db.Database.GetDbConnection();
        var transaction = (NpgsqlTransaction)(db.Database.CurrentTransaction?.GetDbTransaction()
            ?? throw new InvalidOperationException("A local Messaging transaction is required."));

        var sql = forward
            ? """
              SELECT id, space_id, author_user_id, client_message_id, conversation_sequence, version, content, created_at, edited_at, deleted_at, reply_to_message_id, metadata->>'aiAction'
              FROM messaging.messages
              WHERE space_id = @space AND conversation_sequence <= @frontier AND conversation_sequence > @position
              ORDER BY conversation_sequence ASC
              LIMIT @take
              """
            : hasCursor
                ? """
                  SELECT id, space_id, author_user_id, client_message_id, conversation_sequence, version, content, created_at, edited_at, deleted_at, reply_to_message_id, metadata->>'aiAction'
                  FROM messaging.messages
                  WHERE space_id = @space AND conversation_sequence <= @frontier AND conversation_sequence < @position
                  ORDER BY conversation_sequence DESC
                  LIMIT @take
                  """
                : """
                  SELECT id, space_id, author_user_id, client_message_id, conversation_sequence, version, content, created_at, edited_at, deleted_at, reply_to_message_id, metadata->>'aiAction'
                  FROM messaging.messages
                  WHERE space_id = @space AND conversation_sequence <= @frontier
                  ORDER BY conversation_sequence DESC
                  LIMIT @take
                  """;

        await using var command = new NpgsqlCommand(sql, connection, transaction);
        command.Parameters.AddWithValue("space", space);
        command.Parameters.AddWithValue("frontier", frontier);
        if (forward || hasCursor) command.Parameters.AddWithValue("position", position);
        command.Parameters.AddWithValue("take", limit + 1);

        // Nullable column reads fail closed in Application for incompatible legacy/system rows rather than throwing InvalidCastException.
        var rows = new List<HistoryRow>(Math.Min(limit + 1, 101));
        await using var reader = await command.ExecuteReaderAsync(cancellationToken);
        while (await reader.ReadAsync(cancellationToken))
        {
            rows.Add(new HistoryRow(
                reader.GetGuid(0),
                reader.GetGuid(1),
                reader.IsDBNull(2) ? null : reader.GetGuid(2),
                reader.IsDBNull(3) ? null : reader.GetGuid(3),
                reader.GetInt64(4),
                reader.GetInt32(5),
                reader.IsDBNull(6) ? null : db.ContentEncryption.Unprotect(reader.GetString(6)),
                reader.GetFieldValue<DateTimeOffset>(7),
                reader.IsDBNull(8) ? null : reader.GetFieldValue<DateTimeOffset>(8),
                reader.IsDBNull(9) ? null : reader.GetFieldValue<DateTimeOffset>(9),
                reader.IsDBNull(10) ? null : reader.GetGuid(10),
                reader.IsDBNull(11) ? null : reader.GetString(11)));
        }
        return rows;
    });
    private sealed class Work(MessagingDbContext db, MessagingSession.Owner owner, MessagingIdentityAccess access, IReadOnlyList<IdentityPermit> permits) : IMessagingTransaction
    {
        private bool disposed;
        public Task CommitAsync(CancellationToken ct) => MessagingPersistenceErrors.RunAsync(async () =>
        { foreach (var permit in permits) await access.EnsureAsync(db, permit, ct); await owner.CommitAsync(ct); return true; });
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

internal static class MessagingPersistenceErrors
{
    private static bool IsLockTimeout(Exception error)
    {
        for (Exception? cause = error; cause is not null; cause = cause.InnerException)
            if (cause is PostgresException { SqlState: PostgresErrorCodes.LockNotAvailable }) return true;
        return false;
    }
    public static async Task<T> RunAsync<T>(Func<Task<T>> action)
    {
        try { return await action(); }
        catch (Exception error) when (error.GetBaseException() is PostgresException { SqlState: "25P04" })
        {
            throw new MessagingTransactionTimeoutException(error);
        }
        catch (Exception error) when (IsLockTimeout(error)) { throw new MessagingLockContentionException(error); }
        catch (Exception error) when (MessagingFailures.Temporary(error)) { throw new MessagingUnavailableException(error); }
    }
}
