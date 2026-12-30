namespace SCDC.Media.Domain;

public sealed record GroupMember(Guid UserId, string Name, string State,
    Guid? SessionId = null, Guid? InstanceId = null, DateTimeOffset? JoinedAt = null)
{
    public static GroupMember Joined(MediaActor actor, DateTimeOffset now) =>
        new(actor.UserId, actor.User.DisplayName, "joined", actor.SessionId, actor.InstanceId, now);

    public bool Owns(MediaActor actor) => State == "joined" && UserId == actor.UserId
        && InstanceId == actor.InstanceId && SessionId == actor.SessionId;
}

public static class GroupCalls
{
    public static CallRecord Act(CallRecord call, MediaActor actor, string action, string version, DateTimeOffset now)
    {
        var member = call.Member(actor.UserId) ?? throw new MediaProblem(404, "Media.NotFound", "Call unavailable.");
        if (call.Status == "ended" || member.State == "invited" && now >= call.RingExpiresAt)
            throw new MediaProblem(409, "Media.Expired", "Invitation expired.");
        // Other members answering concurrently should not invalidate this user's outstanding invitation.
        var expected = CallRules.Version(version);
        if (expected > call.Version || action == "cancel" && expected != call.Version)
            throw new MediaProblem(409, "Media.VersionConflict", "Reload the call.");
        return action switch
        {
            "accept" when member.State == "invited" => Change(call, GroupMember.Joined(actor, now), now),
            "reject" when member.State == "invited" => Change(call, member with { State = "left" }, now),
            "cancel" when call.Status == "ringing" && member.Owns(actor) && actor.UserId == call.CallerId =>
                call with { Status = "ended", EndReason = "cancelled" },
            "end" when call.Status == "active" && member.Owns(actor) =>
                Change(call, member with { State = "leaving" }, now),
            _ => throw new MediaProblem(409, "Media.InvalidState", "This tab cannot perform this action.")
        };
    }

    public static CallRecord Change(CallRecord call, GroupMember changed, DateTimeOffset now)
    {
        var members = call.Members!.Where(m => m.UserId != changed.UserId).Append(changed).ToArray();
        var joined = members.Where(m => m.State == "joined").ToArray();
        var updated = call with { Members = members };
        if (call.Status == "ringing" && joined.Length >= 2)
            return updated with { Status = "active", PeerId = changed.UserId, PeerName = changed.Name,
                Members = members.Select(m => m.State == "joined" ? m with { JoinedAt = now } : m).ToArray(),
                PeerSessionId = changed.SessionId, PeerInstanceId = changed.InstanceId };
        if (joined.Length == 0 || joined.Length == 1 && (now >= call.RingExpiresAt || !members.Any(m => m.State == "invited")))
            return updated with { Status = "ended", EndReason = call.Status == "active" ? "ended"
                : now >= call.RingExpiresAt ? "no_answer" : "rejected" };
        return updated;
    }
}
