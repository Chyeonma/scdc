using System.Text.Json;
using Npgsql;
using SCDC.Media.Domain;
using SCDC.Media.Infrastructure;

namespace SCDC.Media.Tests;

public sealed class GroupCallsTests
{
    private readonly DateTimeOffset now = DateTimeOffset.UtcNow;
    private static MediaActor Actor(string name)
    {
        var id = Guid.NewGuid();
        return new(id, Guid.NewGuid(), Guid.NewGuid(), Guid.NewGuid(), new(id, name, name), DateTimeOffset.UtcNow.AddMinutes(10));
    }
    private readonly MediaActor a = Actor("An"), b = Actor("Bình"), c = Actor("Chi");
    private CallRecord Ring() => new(Guid.CreateVersion7(), a.UserId, b.UserId, a.SessionId, a.InstanceId,
        null, null, "An", "Bình", "ringing", null, 1, "test-room", now, now.AddSeconds(30), false, now,
        Guid.NewGuid(), "Nhóm", [GroupMember.Joined(a, now), new(b.UserId, "Bình", "invited"), new(c.UserId, "Chi", "invited")]);

    [Fact]
    public void Simultaneous_answers_and_initiator_departure_keep_the_room_open()
    {
        var first = GroupCalls.Act(Ring(), b, "accept", "1", now) with { Version = 2 };
        Assert.Equal("active", first.Snapshot(b).Status);
        Assert.Equal("ringing", first.Snapshot(c).Status);
        var all = GroupCalls.Act(first, c, "accept", "1", now);
        Assert.True(all.Owns(c));
        var pair = GroupCalls.Act(all, a, "end", "2", now);
        Assert.Equal("ended", pair.Snapshot(a).Status);
        Assert.Equal("active", pair.Snapshot(c).Status);
        Assert.Equal(2, pair.Snapshot(c).Participants!.Length);
        Assert.Equal("ended", GroupCalls.Act(pair, b, "end", "2", now).Status);
    }

    [Fact]
    public void Declining_does_not_cancel_other_invitations()
    {
        var next = GroupCalls.Act(Ring(), b, "reject", "1", now);
        Assert.Equal("ringing", next.Status);
        Assert.Equal("ended", next.Snapshot(b).Status);
        Assert.Equal("rejected", GroupCalls.Act(next, c, "reject", "1", now).EndReason);
        Assert.Equal("active", GroupCalls.Act(next, c, "accept", "1", now).Status);
    }

    [Fact]
    public void Group_checks_membership_device_deadline_and_private_fields()
    {
        Assert.Throws<MediaProblem>(() => GroupCalls.Act(Ring(), Actor("Other"), "accept", "1", now));
        Assert.Throws<MediaProblem>(() => GroupCalls.Act(Ring(), b, "accept", "1", now.AddSeconds(30)));
        var active = GroupCalls.Act(Ring(), b, "accept", "1", now);
        Assert.Throws<MediaProblem>(() => GroupCalls.Act(active, b with { InstanceId = Guid.NewGuid() }, "end", "1", now));
        Assert.Throws<MediaProblem>(() => GroupCalls.Act(active, b, "accept", "1", now));
        var json = JsonSerializer.Serialize(active.Snapshot(c));
        Assert.DoesNotContain(b.SessionId.ToString(), json);
        Assert.DoesNotContain(a.InstanceId.ToString(), json);
    }

    [Fact]
    public async Task Group_store_reserves_invitees_and_supports_late_join_on_isolated_database()
    {
        if (Environment.GetEnvironmentVariable("SCDC_MEDIA_TEST_DB") is not { Length: > 0 } db) return;
        await using var data = NpgsqlDataSource.Create(db);
        var store = new CallStore(data, TimeProvider.System);
        var group = Guid.NewGuid();
        var op = Guid.NewGuid();
        var call = await store.StartGroupAsync(a, group, "Nhóm", [b, c], op, default);
        Assert.Equal(call.Id, (await store.StartGroupAsync(a, group, "Nhóm", [b, c], op, default)).Id);
        Assert.Equal(call.Id, (await store.CurrentAsync(c.UserId, default))!.Id);
        await Assert.ThrowsAsync<MediaProblem>(() => store.CreateAsync(c, Actor("Other"), Guid.NewGuid(), default));
        await store.ActAsync(call.Id, b, "reject", "1", Guid.NewGuid(), default);
        Assert.Null(await store.CurrentAsync(b.UserId, default));
        await store.ActAsync(call.Id, c, "accept", "1", Guid.NewGuid(), default);
        var all = await store.StartGroupAsync(b, group, "Nhóm", [], Guid.NewGuid(), default);
        Assert.Equal(call.Id, all.Id);
        Assert.True(all.Owns(b));
        var pair = await store.ActAsync(call.Id, a, "end", "4", Guid.NewGuid(), default);
        Assert.Equal("active", pair.Status);
        await store.UpdateMemberAsync(call.Id, pair.Member(a.UserId)!, true, default);
        var finished = await store.ActAsync(call.Id, b, "end", "6", Guid.NewGuid(), default);
        Assert.Equal("ended", finished.Status);
        await store.ClosedAsync(call.Id, default);
        var direct = await store.CreateAsync(b, c, Guid.NewGuid(), default);
        Assert.Equal("ringing", direct.Status);
        await store.ActAsync(direct.Id, b, "cancel", "1", Guid.NewGuid(), default);
    }
}
