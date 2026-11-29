using SCDC.Messaging.Domain;

namespace SCDC.Messaging.Application;

// All membership mutation paths must take the same owner space lock.
internal sealed class PrivateConversationMembership(IConversationData data)
{
    public async Task<Access?> LockAsync(Guid actor, Guid id, ConversationKind? kind, bool write, CancellationToken token)
    {
        var hint = await data.ReadConversationSpaceAsync(id, false, token);
        if (hint is null || kind.HasValue && hint.SpaceType != (short)kind.Value) return null;
        var pair = hint.SpaceType == (short)ConversationKind.Direct ? await data.ReadPairAsync(id, token) : null;
        if (hint.SpaceType == (short)ConversationKind.Direct)
        {
            if (pair is null || pair.UserLowId != actor && pair.UserHighId != actor) return null;
        }
        else if (hint.SpaceType != (short)ConversationKind.Group || !(await data.ReadMembersAsync(id, token)).Contains(actor)) return null;
        await data.LockSpaceAsync(id, write, token);
        var space = await data.ReadConversationSpaceAsync(id, write, token);
        if (space is null || space.SpaceType != hint.SpaceType) return null;
        var members = await data.ReadMembersAsync(id, token);
        if (pair is null)
            return members.Contains(actor) && await data.HasGroupAsync(id, token) ? new Access(space, null) : null;
        return members.Count == 2 && members.Contains(pair.UserLowId) && members.Contains(pair.UserHighId)
            ? new Access(space, pair.UserLowId == actor ? pair.UserHighId : pair.UserLowId) : null;
    }
    internal sealed record Access(ChatSpace Space, Guid? PeerId);
}
