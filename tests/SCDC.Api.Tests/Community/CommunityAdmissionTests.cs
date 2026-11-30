using System.Net;
using System.Text.Json;

namespace SCDC.Api.Tests.Community;

public sealed partial class CommunityApiTests
{
    private async Task<JsonElement> ApprovalServerAsync()
    {
        var created = await JsonAsync(await CreateAsync());
        var id = created.GetProperty("id").GetGuid();
        var response = await SendAsync(HttpMethod.Patch, $"/api/v1/servers/{id}/join-mode", _owner,
            new { expectedVersion = created.GetProperty("version").GetString(), joinMode = "approval" });
        Assert.Equal(HttpStatusCode.OK, response.StatusCode);
        return await JsonAsync(response);
    }
    private Task<HttpResponseMessage> MyRequestAsync(Guid server, Actor? actor = null)
        => SendAsync(HttpMethod.Get, $"/api/v1/servers/{server}/join-requests/me", actor ?? _other);
    private Task<HttpResponseMessage> ReviewAsync(Guid server, Guid request, string decision = "approve", string version = "1", Actor? actor = null)
        => SendAsync(HttpMethod.Post, $"/api/v1/servers/{server}/join-requests/{request}/{decision}", actor ?? _owner, new { expectedVersion = version });

    [Fact]
    public async Task Server_metadata_is_owner_only_with_unicode_CAS_noop_and_current_search_projection()
    {
        var server = await JsonAsync(await CreateAsync()); var id = server.GetProperty("id").GetGuid();
        (await JoinAsync(id)).EnsureSuccessStatusCode();
        server = await JsonAsync(await SendAsync(HttpMethod.Get, $"/api/v1/servers/{id}", _owner));
        var body = new { expectedVersion = server.GetProperty("version").GetString(), name = "  Cộng đồng mới 😀  ", description = "Dòng 1\r\nDòng 2" };
        await AssertErrorAsync(await SendAsync(HttpMethod.Patch, $"/api/v1/servers/{id}", _other, body), HttpStatusCode.Forbidden, "PERMISSION_DENIED");
        var response = await SendAsync(HttpMethod.Patch, $"/api/v1/servers/{id}", _owner, body);
        Assert.Equal(HttpStatusCode.OK, response.StatusCode);
        var updated = await JsonAsync(response);
        Assert.Equal("Cộng đồng mới 😀", updated.GetProperty("name").GetString());
        Assert.Equal("Dòng 1\nDòng 2", updated.GetProperty("description").GetString());
        Assert.Contains(id, SearchIds(await JsonAsync(await SearchAsync("Cộng đồng mới"))));
        await AssertErrorAsync(await SendAsync(HttpMethod.Patch, $"/api/v1/servers/{id}", _owner, body), HttpStatusCode.Conflict, "VERSION_CONFLICT");
        var unchanged = await SendAsync(HttpMethod.Patch, $"/api/v1/servers/{id}", _owner,
            new { expectedVersion = updated.GetProperty("version").GetString(), name = updated.GetProperty("name").GetString() });
        Assert.Equal(updated.GetProperty("version").GetString(), (await JsonAsync(unchanged)).GetProperty("version").GetString());
        Assert.Equal(1L, await SqlAsync("SELECT count(*) FROM community.outbox_events WHERE aggregate_id=@id AND event_type='Community.ServerChanged.v1'", ("id", id)));
    }

    [Theory]
    [InlineData("")]
    [InlineData("a")]
    [InlineData("\u200b")]
    [InlineData("line\nline")]
    public async Task Server_metadata_rejects_invalid_names_without_a_partial_update(string name)
    {
        var id = (await JsonAsync(await CreateAsync())).GetProperty("id").GetGuid();
        await AssertErrorAsync(await SendAsync(HttpMethod.Patch, $"/api/v1/servers/{id}", _owner,
            new { expectedVersion = "1", name, description = "must not be saved" }), HttpStatusCode.BadRequest, "VALIDATION_FAILED");
        Assert.Equal("Test community", await SqlAsync("SELECT name FROM community.servers WHERE id=@id", ("id", id)));
    }

    [Fact]
    public async Task Join_mode_manager_cannot_edit_owner_metadata_and_requires_current_membership_epoch()
    {
        var id = (await JsonAsync(await CreateAsync())).GetProperty("id").GetGuid();
        var membership = await JsonAsync(await JoinAsync(id));
        var role = await JsonAsync(await RoleCreateAsync(id, permissions: ["manage_join_mode"]));
        (await RoleSetAsync(id, membership, [role.GetProperty("id").GetGuid()])).EnsureSuccessStatusCode();
        var current = await JsonAsync(await SendAsync(HttpMethod.Get, $"/api/v1/servers/{id}", _owner));
        var body = new { expectedVersion = current.GetProperty("version").GetString(), joinMode = "approval" };
        await AssertErrorAsync(await SendAsync(HttpMethod.Patch, $"/api/v1/servers/{id}/join-mode", _other, body,
            actorMembershipId: Guid.NewGuid()), HttpStatusCode.Conflict, "MEMBERSHIP_CHANGED");
        var response = await SendAsync(HttpMethod.Patch, $"/api/v1/servers/{id}/join-mode", _other, body);
        Assert.Equal(HttpStatusCode.OK, response.StatusCode);
        current = await JsonAsync(response);
        await AssertErrorAsync(await SendAsync(HttpMethod.Patch, $"/api/v1/servers/{id}", _other,
            new { expectedVersion = current.GetProperty("version").GetString(), visibility = "private" }), HttpStatusCode.Forbidden, "PERMISSION_DENIED");
    }

    [Fact]
    public async Task Approval_join_is_unique_visible_to_sender_and_reviewers_and_grants_no_early_access()
    {
        var server = await ApprovalServerAsync(); var id = server.GetProperty("id").GetGuid();
        Assert.Equal(JsonValueKind.Null, (await JsonAsync(await MyRequestAsync(id))).GetProperty("request").ValueKind);
        var responses = await Task.WhenAll(JoinAsync(id), JoinAsync(id));
        foreach (var response in responses) Assert.Equal(HttpStatusCode.Accepted, response.StatusCode);
        var request = await JsonAsync(responses[0]); var requestId = request.GetProperty("id").GetGuid();
        Assert.Equal(requestId, (await JsonAsync(responses[1])).GetProperty("id").GetGuid());
        Assert.Equal(requestId, (await JsonAsync(await MyRequestAsync(id))).GetProperty("request").GetProperty("id").GetGuid());
        Assert.Equal(0L, await OtherMembershipsAsync(id));
        await AssertErrorAsync(await SendAsync(HttpMethod.Get, $"/api/v1/servers/{id}/channels", _other), HttpStatusCode.NotFound, "RESOURCE_NOT_FOUND");
        await AssertErrorAsync(await SendAsync(HttpMethod.Get, $"/api/v1/servers/{id}/join-requests", _other), HttpStatusCode.NotFound, "RESOURCE_NOT_FOUND");
        var list = await JsonAsync(await SendAsync(HttpMethod.Get, $"/api/v1/servers/{id}/join-requests?status=pending", _owner));
        Assert.Single(list.GetProperty("items").EnumerateArray());
        var approved = await ReviewAsync(id, requestId);
        Assert.Equal(HttpStatusCode.OK, approved.StatusCode);
        var result = await JsonAsync(approved);
        Assert.Equal("approved", result.GetProperty("status").GetString());
        Assert.Equal("reviewer_approved", result.GetProperty("reason").GetString());
        Assert.Equal(1L, await OtherMembershipsAsync(id)); Assert.Equal(1L, await JoinedEventsAsync(id));
        Assert.Equal(result.GetProperty("membershipId").GetGuid(), (await JsonAsync(await JoinAsync(id))).GetProperty("membershipId").GetGuid());
        await AssertErrorAsync(await ReviewAsync(id, requestId), HttpStatusCode.Conflict, "VERSION_CONFLICT");
    }

    [Fact]
    public async Task Cancel_reject_and_resubmit_preserve_terminal_history_and_sender_ownership()
    {
        var id = (await ApprovalServerAsync()).GetProperty("id").GetGuid();
        var request = await JsonAsync(await JoinAsync(id)); var first = request.GetProperty("id").GetGuid();
        await AssertErrorAsync(await SendAsync(HttpMethod.Delete, $"/api/v1/servers/{id}/join-requests/{first}?expectedVersion=1", _owner), HttpStatusCode.NotFound, "RESOURCE_NOT_FOUND");
        var cancelled = await SendAsync(HttpMethod.Delete, $"/api/v1/servers/{id}/join-requests/{first}?expectedVersion=1", _other);
        Assert.Equal("sender_cancelled", (await JsonAsync(cancelled)).GetProperty("reason").GetString());
        var second = (await JsonAsync(await JoinAsync(id))).GetProperty("id").GetGuid(); Assert.NotEqual(first, second);
        var rejected = await ReviewAsync(id, second, "reject");
        Assert.Equal("rejected", (await JsonAsync(rejected)).GetProperty("status").GetString());
        var third = (await JsonAsync(await JoinAsync(id))).GetProperty("id").GetGuid(); Assert.NotEqual(second, third);
        Assert.Equal(3L, await SqlAsync("SELECT count(*) FROM community.join_requests WHERE server_id=@id AND user_id=@user", ("id", id), ("user", _other.UserId)));
        Assert.Equal(0L, await OtherMembershipsAsync(id));
    }

    [Fact]
    public async Task Switching_private_cancels_pending_atomically_and_sender_can_read_reason_without_private_metadata()
    {
        var server = await ApprovalServerAsync(); var id = server.GetProperty("id").GetGuid();
        var requestId = (await JsonAsync(await JoinAsync(id))).GetProperty("id").GetGuid();
        var changed = await SendAsync(HttpMethod.Patch, $"/api/v1/servers/{id}", _owner,
            new { expectedVersion = server.GetProperty("version").GetString(), visibility = "private" });
        Assert.Equal(HttpStatusCode.OK, changed.StatusCode);
        var mine = (await JsonAsync(await MyRequestAsync(id))).GetProperty("request");
        Assert.Equal("cancelled", mine.GetProperty("status").GetString()); Assert.Equal("server_private", mine.GetProperty("reason").GetString());
        Assert.False(mine.TryGetProperty("server", out _));
        await AssertErrorAsync(await SendAsync(HttpMethod.Get, $"/api/v1/servers/{id}", _other), HttpStatusCode.NotFound, "RESOURCE_NOT_FOUND");
        Assert.DoesNotContain(id, SearchIds(await JsonAsync(await SearchAsync("Test community"))));
        var stranger = await RegisterAsync();
        await AssertErrorAsync(await MyRequestAsync(id, stranger), HttpStatusCode.NotFound, "RESOURCE_NOT_FOUND");
        await AssertErrorAsync(await ReviewAsync(id, requestId), HttpStatusCode.Conflict, "VERSION_CONFLICT");
    }

    [Fact]
    public async Task Approve_and_cancel_race_has_one_terminal_decision_and_matching_membership()
    {
        var id = (await ApprovalServerAsync()).GetProperty("id").GetGuid();
        var request = (await JsonAsync(await JoinAsync(id))).GetProperty("id").GetGuid();
        var responses = await Task.WhenAll(ReviewAsync(id, request),
            SendAsync(HttpMethod.Delete, $"/api/v1/servers/{id}/join-requests/{request}?expectedVersion=1", _other));
        Assert.Single(responses, r => r.StatusCode == HttpStatusCode.OK);
        Assert.Single(responses, r => r.StatusCode == HttpStatusCode.Conflict);
        var state = (await JsonAsync(await MyRequestAsync(id))).GetProperty("request");
        Assert.Equal(state.GetProperty("status").GetString() == "approved" ? 1L : 0L, await OtherMembershipsAsync(id));
    }

    [Fact]
    public async Task Target_account_must_still_be_verified_when_approval_is_committed()
    {
        var id = (await ApprovalServerAsync()).GetProperty("id").GetGuid();
        var request = (await JsonAsync(await JoinAsync(id))).GetProperty("id").GetGuid();
        await SqlAsync("UPDATE identity.user_emails SET verified_at=NULL WHERE user_id=@user", ("user", _other.UserId));
        await AssertErrorAsync(await ReviewAsync(id, request), HttpStatusCode.NotFound, "RESOURCE_NOT_FOUND");
        Assert.Equal("pending", await SqlAsync("SELECT status FROM community.join_requests WHERE id=@id", ("id", request)));
        Assert.Equal(0L, await OtherMembershipsAsync(id));
    }

    [Fact]
    public async Task Immediate_join_after_mode_change_finishes_pending_as_joined_elsewhere()
    {
        var server = await ApprovalServerAsync(); var id = server.GetProperty("id").GetGuid();
        (await JoinAsync(id)).EnsureSuccessStatusCode();
        (await SendAsync(HttpMethod.Patch, $"/api/v1/servers/{id}/join-mode", _owner,
            new { expectedVersion = server.GetProperty("version").GetString(), joinMode = "immediate" })).EnsureSuccessStatusCode();
        var membership = await JsonAsync(await JoinAsync(id));
        var request = (await JsonAsync(await MyRequestAsync(id))).GetProperty("request");
        Assert.Equal("approved", request.GetProperty("status").GetString()); Assert.Equal("joined_elsewhere", request.GetProperty("reason").GetString());
        Assert.Equal(membership.GetProperty("membershipId").GetGuid(), request.GetProperty("membershipId").GetGuid());
    }
}
