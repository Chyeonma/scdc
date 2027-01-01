using System.Globalization;
using Microsoft.EntityFrameworkCore;
using SCDC.Messaging.Application;
using SCDC.Messaging.Domain;
using SCDC.Messaging.Infrastructure.Access;

namespace SCDC.Messaging.Infrastructure.Persistence;

internal sealed partial class MessagingData : IMessageReactionData
{
    public Task<bool> IsOwnedGroupAsync(Guid id, Guid actor, CancellationToken token) => MessagingPersistenceErrors.RunAsync(() =>
        db.GroupConversations.AsNoTracking().AnyAsync(g => g.SpaceId == id && g.OwnerUserId == actor, token));
    public Task<bool> TryInsertGroupSpaceAsync(Guid id, Guid actor, DateTimeOffset now, CancellationToken token) => MessagingPersistenceErrors.RunAsync(async () =>
        await db.Database.ExecuteSqlInterpolatedAsync($"INSERT INTO messaging.spaces (id, space_type, created_by_user_id, created_at) VALUES ({id}, {(short)ConversationKind.Group}, {actor}, {now}) ON CONFLICT (id) DO NOTHING", token) != 0);
    public void Add(GroupConversation group) => db.GroupConversations.Add(group);
    public Task RenameAsync(Guid id, string name, CancellationToken token) => MessagingPersistenceErrors.RunAsync(() =>
        db.GroupConversations.Where(group => group.SpaceId == id).ExecuteUpdateAsync(
            setters => setters.SetProperty(group => group.Name, name), token));
    public Task<GroupSummary?> ReadMemberGroupAsync(Guid actor, Guid id, CancellationToken token) => MessagingPersistenceErrors.RunAsync(async () =>
    {
        var row = await MemberGroups(actor, only: id).SingleOrDefaultAsync(token);
        return row is null ? null : ToSummary(row);
    });
    public Task<List<Guid>> ReadActiveMembersAsync(Guid id, CancellationToken token) => MessagingPersistenceErrors.RunAsync(() =>
        db.SpaceMembers.AsNoTracking().Where(m => m.SpaceId == id && m.MembershipStatus == 1 && m.LeftAt == null)
            .Select(m => m.UserId).ToListAsync(token));
    public Task<List<Guid>> ReadAllMembersAsync(Guid id, CancellationToken token) => MessagingPersistenceErrors.RunAsync(() =>
        db.SpaceMembers.AsNoTracking().Where(m => m.SpaceId == id).Select(m => m.UserId).ToListAsync(token));
    public Task<List<GroupSummary>> ListMemberGroupsAsync(Guid actor, Guid? after, int count, CancellationToken token) => MessagingPersistenceErrors.RunAsync(async () =>
        (await MemberGroups(actor, after: after).Take(count).ToListAsync(token)).Select(ToSummary).ToList());
    public Task<ChatSpace?> LockGroupAsync(Guid actor, Guid space, bool write, CancellationToken token) => MessagingPersistenceErrors.RunAsync(async () =>
        (await new PrivateConversationMembership(this).LockAsync(actor, space, ConversationKind.Group, write, token))?.Space);
    public Task<bool> LockGroupMemberAsync(Guid actor, Guid space, bool write, CancellationToken token) => MessagingPersistenceErrors.RunAsync(async () =>
        await LockGroupAsync(actor, space, write, token) is not null);
    public Task<Guid?> ReadLiveAuthorAsync(Guid space, Guid message, CancellationToken token) => MessagingPersistenceErrors.RunAsync(() =>
        db.Messages.AsNoTracking().Where(m => m.SpaceId == space && m.Id == message && m.DeletedAt == null)
            .Select(m => (Guid?)m.AuthorUserId).SingleOrDefaultAsync(token));
    public Task SetReactionAsync(Guid message, Guid actor, string emoji, bool added, CancellationToken token) => MessagingPersistenceErrors.RunAsync(async () =>
    {
        if (added) await db.Database.ExecuteSqlInterpolatedAsync($"INSERT INTO messaging.reactions (message_id,user_id,reaction_key) VALUES ({message},{actor},{emoji}) ON CONFLICT (message_id,user_id,reaction_key) DO NOTHING", token);
        else await db.Database.ExecuteSqlInterpolatedAsync($"DELETE FROM messaging.reactions WHERE message_id={message} AND user_id={actor} AND reaction_key={emoji}", token);
        return true;
    });
    public Task<Dictionary<Guid, MessageReaction[]>> ReadReactionsAsync(Guid space, Guid[] ids, Guid actor, CancellationToken token) =>
        MessagingPersistenceErrors.RunAsync(async () =>
        {
            var rows = await db.Database.SqlQuery<ReactionRow>($"""
                SELECT r.message_id AS "MessageId", r.reaction_key AS "Emoji", count(*)::integer AS "Count",
                    bool_or(r.user_id={actor}) AS "ReactedByMe"
                FROM messaging.reactions r JOIN messaging.messages m ON m.id=r.message_id
                WHERE m.space_id={space} AND m.deleted_at IS NULL AND m.id=ANY({ids}) AND r.user_id<>m.author_user_id
                GROUP BY r.message_id, r.reaction_key ORDER BY r.reaction_key
                """).ToListAsync(token);
            return rows.GroupBy(r => r.MessageId)
                .ToDictionary(g => g.Key, g => g.Select(r => new MessageReaction(r.Emoji, r.Count, r.ReactedByMe)).ToArray());
        });
    private sealed record ReactionRow(Guid MessageId, string Emoji, int Count, bool ReactedByMe);
    public Task<Dictionary<Guid, MessageReply>> ReadRepliesAsync(Guid space, Guid[] ids, CancellationToken token) =>
        MessagingPersistenceErrors.RunAsync(() => ReplyPreviews.ReadAsync(db, space, ids, token));
    public Task<Dictionary<Guid, MessageLikes>> ReadLikesAsync(Guid[] messages, Guid actor, CancellationToken token) => MessagingPersistenceErrors.RunAsync(async () =>
    {
        if (messages.Length == 0) return new Dictionary<Guid, MessageLikes>();
        var rows = await db.Database.SqlQuery<LikeRow>($"SELECT r.message_id AS \"MessageId\", count(*)::integer AS \"Count\", bool_or(r.user_id={actor}) AS \"LikedByMe\" FROM messaging.reactions r JOIN messaging.messages m ON m.id=r.message_id WHERE r.reaction_key={"👍"} AND r.message_id=ANY({messages}) AND r.user_id<>m.author_user_id GROUP BY r.message_id").ToListAsync(token);
        return rows.ToDictionary(r => r.MessageId, r => new MessageLikes(r.Count, r.LikedByMe));
    });
    private sealed record LikeRow(Guid MessageId, int Count, bool LikedByMe);
    private IQueryable<GroupRow> MemberGroups(Guid actorId, Guid? only = null, Guid? after = null) =>
        from groupRow in db.GroupConversations.AsNoTracking()
        join space in db.Spaces.AsNoTracking() on groupRow.SpaceId equals space.Id
        join member in db.SpaceMembers.AsNoTracking() on space.Id equals member.SpaceId
        where member.UserId == actorId && member.MembershipStatus == 1 && member.LeftAt == null
            && space.SpaceType == (short)ConversationKind.Group && space.Status != 3 && space.DeletedAt == null
            && (!only.HasValue || space.Id == only.Value) && (!after.HasValue || space.Id.CompareTo(after.Value) > 0)
        orderby space.Id
        select new GroupRow(space.Id, groupRow.Name, groupRow.OwnerUserId,
            db.SpaceMembers.Count(m => m.SpaceId == space.Id && m.MembershipStatus == 1 && m.LeftAt == null),
            space.CreatedAt, space.LastMessageSequence ?? 0, space.LastActivityAt);

    private static GroupSummary ToSummary(GroupRow row) => new(row.Id, row.Name, row.OwnerUserId, row.MemberCount,
        row.CreatedAt, row.LastSequence.ToString(CultureInfo.InvariantCulture), row.LastActivityAt);

    private sealed record GroupRow(Guid Id, string Name, Guid OwnerUserId, int MemberCount,
        DateTimeOffset CreatedAt, long LastSequence, DateTimeOffset? LastActivityAt);
}
