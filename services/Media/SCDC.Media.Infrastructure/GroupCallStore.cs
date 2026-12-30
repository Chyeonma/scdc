using System.Text.Json;
using Npgsql;
using SCDC.Media.Domain;

namespace SCDC.Media.Infrastructure;

public sealed partial class CallStore
{
    public async Task<CallRecord> StartGroupAsync(MediaActor actor, Guid group, string name,
        IReadOnlyList<MediaActor> peers, Guid operation, CancellationToken ct)
    {
        CallRules.Uuid4(operation);
        var hash = Fingerprint(new { group, actor.InstanceId, actor.SessionId });
        await using var db = await data.OpenConnectionAsync(ct);
        await using var tx = await db.BeginTransactionAsync(ct);
        await Lock(db, tx, ct);
        if (await Replay(db, tx, actor, operation, "group", hash, ct) is { } replay) return replay;
        var current = await Read(Command(db, tx,
            "SELECT row_to_json(c)::text FROM media.calls c WHERE group_id=@group AND status<>'ended'", ("group", group)), ct);
        var busy = new HashSet<Guid>();
        await using (var query = Command(db, tx, "SELECT user_id FROM media.user_claims WHERE user_id=ANY(@users)",
            ("users", peers.Select(p => p.UserId).Append(actor.UserId).ToArray())))
        await using (var reader = await query.ExecuteReaderAsync(ct))
            while (await reader.ReadAsync(ct)) busy.Add(reader.GetGuid(0));
        if (busy.Contains(actor.UserId)) throw new MediaProblem(409, "Media.PeerBusy", "Already in a call.");
        var now = clock.GetUtcNow();
        var id = current?.Id ?? Guid.CreateVersion7();
        if (current != null)
        {
            if (current.Status != "active" || current.Members!.Count(m => m.State != "left") >= 10)
                throw new MediaProblem(409, "Media.PeerBusy", "Call is still ringing or full.");
            await Capacity(db, tx, current, ct, 1);
            await Write(Command(db, tx, "INSERT INTO media.user_claims VALUES(@user,@id)",
                ("user", actor.UserId), ("id", id)), ct);
            await SaveGroup(db, tx, current, GroupCalls.Change(current, GroupMember.Joined(actor, now), now), ct);
        }
        else
        {
            var available = peers.Where(p => !busy.Contains(p.UserId) && p.UserId != actor.UserId).DistinctBy(p => p.UserId).ToArray();
            if (available.Length == 0) throw new MediaProblem(409, "Media.PeerUnavailable", "No available group members.");
            var members = available.Select(p => new GroupMember(p.UserId, p.User.DisplayName, "invited"))
                .Prepend(GroupMember.Joined(actor, now)).ToArray();
            await Write(Command(db, tx, """
                INSERT INTO media.calls(id,caller_id,peer_id,caller_session_id,caller_instance_id,caller_name,peer_name,
                    status,room_name,created_at,ring_expires_at,group_id,group_name,members)
                VALUES(@id,@user,@peer,@session,@instance,@callerName,@peerName,'ringing',@room,@now,@expires,@group,@name,@members::jsonb);
                INSERT INTO media.user_claims(user_id,call_id) SELECT unnest(@users),@id
                """, ("id",id), ("user",actor.UserId), ("peer",available[0].UserId), ("session",actor.SessionId),
                ("instance",actor.InstanceId), ("callerName",actor.User.DisplayName), ("peerName",available[0].User.DisplayName),
                ("room","call-"+id.ToString("N")), ("now",now), ("expires",now.AddSeconds(30)), ("group",group),
                ("name",name), ("members",JsonSerializer.Serialize(members,Json)), ("users",members.Select(m=>m.UserId).ToArray())), ct);
        }
        await Receipt(db, tx, actor, operation, "group", hash, id, ct);
        var result = (await Read(db, tx, id, ct))!;
        await tx.CommitAsync(ct);
        return result;
    }

    private static async Task Capacity(NpgsqlConnection db, NpgsqlTransaction tx, CallRecord call, CancellationToken ct, int additional = 0)
    {
        await using var query = Command(db, tx, """
            SELECT count(*) FROM media.user_claims u JOIN media.calls c ON c.id=u.call_id
            WHERE c.status='active' OR c.status='ended' AND NOT c.provider_closed OR c.id=@id
            """, ("id",call.Id));
        if ((long)(await query.ExecuteScalarAsync(ct))! + additional > 20)
            throw new MediaProblem(409, "Media.SystemFull", "Media capacity is full.");
    }

    private static async Task SaveGroup(NpgsqlConnection db, NpgsqlTransaction tx, CallRecord call, CallRecord next, CancellationToken ct)
    {
        await Write(Command(db, tx, """
            UPDATE media.calls SET members=@members::jsonb, peer_id=@peer, peer_name=@name,
                peer_session_id=@session,peer_instance_id=@instance WHERE id=@id
            """, ("members", JsonSerializer.Serialize(next.Members,Json)), ("peer",next.PeerId), ("name",next.PeerName),
            ("session",next.PeerSessionId), ("instance",next.PeerInstanceId), ("id",call.Id)), ct);
        if (next.Status == "ended")
        {
            await Finish(db, tx, call, next.EndReason!, ct);
            return;
        }
        await Write(Command(db, tx, """
            UPDATE media.calls SET status=@status,version=version+1,updated_at=clock_timestamp() WHERE id=@id;
            DELETE FROM media.user_claims WHERE call_id=@id AND user_id=ANY(@released)
            """, ("status",next.Status), ("id",call.Id),
            ("released",next.Members!.Where(m=>m.State=="left").Select(m=>m.UserId).ToArray())), ct);
    }

    public async Task<CallRecord> UpdateMemberAsync(Guid id, GroupMember member, bool removed, CancellationToken ct)
    {
        await using var db = await data.OpenConnectionAsync(ct);
        await using var tx = await db.BeginTransactionAsync(ct);
        await Lock(db, tx, ct);
        var call = (await Read(db, tx, id, ct))!;
        if (call.Status == "ended" || call.Member(member.UserId) != member) return call;
        var state = member.State == "joined" && !removed ? "leaving" : "left";
        await SaveGroup(db, tx, call, GroupCalls.Change(call, member with { State = state }, clock.GetUtcNow()), ct);
        var result = (await Read(db, tx, id, ct))!;
        await tx.CommitAsync(ct);
        return result;
    }
}
