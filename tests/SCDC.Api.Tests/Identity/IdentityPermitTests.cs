using System.Net.Http.Json;
using System.Text.Json;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.DependencyInjection;
using Npgsql;
using SCDC.Api.Tests.Infrastructure;
using SCDC.Modules.Community.Infrastructure.Persistence;
using SCDC.Contracts.Identity;
using SCDC.Modules.Community.Infrastructure.Access;

namespace SCDC.Api.Tests.Identity;

public sealed class IdentityPermitTests : IAsyncLifetime
{
    private readonly SCDCWebApplicationFactory _factory = new();
    private HttpClient _client = null!;
    private NpgsqlDataSource _source = null!;
    private AccountActor _actor = null!;
    private string _connectionString = null!;

    public async Task InitializeAsync()
    {
        _client = _factory.CreateClient();
        await SCDCWebApplicationFactory.WaitForAccessReadyAsync(_client);
        _connectionString = _factory.Services.GetRequiredService<IConfiguration>().GetConnectionString("TestDatabase")!;
        Assert.EndsWith("_test", new NpgsqlConnectionStringBuilder(_connectionString).Database);
        _source = NpgsqlDataSource.Create(_connectionString);
        _actor = await RegisterActorAsync();
    }

    private async Task<AccountActor> RegisterActorAsync()
    {
        var name = $"guard_{Guid.NewGuid():N}"[..25];
        var registration = await _client.PostAsJsonAsync("/api/v1/auth/register", new
        {
            username = name, displayName = "Guard test", email = $"{name}@example.test", password = "Initial123"
        });
        registration.EnsureSuccessStatusCode();
        var registered = await registration.Content.ReadFromJsonAsync<JsonElement>();
        var verify = await _client.PostAsJsonAsync("/api/v1/auth/verify-email", new
        { token = registered.GetProperty("developmentVerificationToken").GetString() });
        verify.EnsureSuccessStatusCode();
        var login = await _client.PostAsJsonAsync("/api/v1/auth/login", new { login = name, password = "Initial123" });
        login.EnsureSuccessStatusCode();
        var body = await login.Content.ReadFromJsonAsync<JsonElement>();
        var payload = body.GetProperty("accessToken").GetString()!.Split('.')[1].Replace('-', '+').Replace('_', '/');
        using var claims = JsonDocument.Parse(Convert.FromBase64String(payload.PadRight((payload.Length + 3) / 4 * 4, '=')));
        return new(claims.RootElement.GetProperty("sub").GetGuid(), claims.RootElement.GetProperty("sid").GetGuid(),
            claims.RootElement.GetProperty("sst").GetGuid(), DateTimeOffset.FromUnixTimeSeconds(claims.RootElement.GetProperty("exp").GetInt64()));
    }

    [Theory]
    [InlineData("revoked", "Common.Unauthorized")]
    [InlineData("stamp", "Common.Unauthorized")]
    [InlineData("expired", "Common.Unauthorized")]
    [InlineData("unverified", "ACCOUNT_ACCESS_DENIED")]
    [InlineData("inactive", "Common.Unauthorized")]
    public async Task Permit_rechecks_current_account_and_session(string change, string expected)
    {
        var sql = change switch
        {
            "revoked" => "UPDATE identity.auth_sessions SET revoked_at = clock_timestamp() WHERE id = @session",
            "stamp" => "UPDATE identity.user_security_states SET security_stamp = gen_random_uuid() WHERE user_id = @user",
            "expired" => "UPDATE identity.auth_sessions SET created_at = clock_timestamp() - interval '2 days', expires_at = clock_timestamp() - interval '1 day' WHERE id = @session",
            "unverified" => "UPDATE identity.user_emails SET verified_at = NULL WHERE user_id = @user",
            _ => "UPDATE identity.users SET status = 3 WHERE id = @user"
        };
        await using var mutate = _source.CreateCommand(sql);
        mutate.Parameters.AddWithValue("user", _actor.UserId);
        mutate.Parameters.AddWithValue("session", _actor.SessionId);
        await mutate.ExecuteNonQueryAsync();
        using var services = _factory.Services.CreateScope();
        var issuer = services.ServiceProvider.GetRequiredKeyedService<IIdentityPermitIssuer>(AccessOwner.Community);
        var failure = await Assert.ThrowsAsync<AccessCheckException>(() => issuer.AcquireAsync(Request(), default));
        Assert.Equal(expected, failure.Code);
    }

    [Fact]
    public async Task Permit_releases_identity_locks_and_reacquisition_keeps_the_same_epochs()
    {
        using var services = _factory.Services.CreateScope();
        var issuer = services.ServiceProvider.GetRequiredKeyedService<IIdentityPermitIssuer>(AccessOwner.Community);
        var request = Request();
        var first = await issuer.AcquireAsync(request, default);
        Assert.Equal(AccessOwner.Community, first.Owner);
        Assert.True(first.ExpiresAt > DateTimeOffset.UtcNow);

        await using var connection = new NpgsqlConnection(_connectionString);
        await connection.OpenAsync();
        await using var writer = new NpgsqlCommand("SELECT id FROM identity.users WHERE id = @user FOR NO KEY UPDATE", connection)
        { CommandTimeout = 2 };
        writer.Parameters.AddWithValue("user", _actor.UserId);
        Assert.Equal(_actor.UserId, await writer.ExecuteScalarAsync());
        var next = await issuer.AcquireAsync(request, default);
        Assert.Equal(first.Scopes, next.Scopes);
    }

    private PermitRequest Request() => new(new(_actor.UserId, _actor.SessionId, _actor.SecurityStamp, _actor.AccessExpiresAt),
        IdentityPurpose.CommunityWrite, _actor.UserId, Guid.NewGuid());

    [Fact]
    public async Task Community_admission_permit_covers_actor_session_and_target_account_without_target_session()
    {
        var target = await RegisterActorAsync();
        using var scope = _factory.Services.CreateScope();
        var issuer = scope.ServiceProvider.GetRequiredKeyedService<IIdentityPermitIssuer>(AccessOwner.Community);
        var request = Request() with { Purpose = IdentityPurpose.CommunityMemberAdmission, PeerId = target.UserId };
        var permit = await issuer.AcquireAsync(request, default);
        Assert.Equal(request, permit.Request);
        Assert.Equal(3, permit.Scopes.Count);
        Assert.Contains(permit.Scopes, s => s.Kind == 1 && s.UserId == target.UserId && s.SessionId == Guid.Empty);
        Assert.DoesNotContain(permit.Scopes, s => s.Kind == 2 && s.UserId == target.UserId);
        await using var work = await new RelationalWorkScopeFactory(_source).OpenAsync(default);
        var access = scope.ServiceProvider.GetRequiredService<CommunityIdentityAccess>();
        var lease = await access.AdmitAsync(work, permit, default);
        await access.EnsureAsync(work, lease, default);
        await work.CommitAsync(default);
    }

    [Theory]
    [InlineData("unverified")]
    [InlineData("inactive")]
    [InlineData("missing")]
    public async Task Community_admission_rejects_ineligible_target_with_no_target_session_requirement(string state)
    {
        var target = await RegisterActorAsync();
        var targetId = state == "missing" ? Guid.NewGuid() : target.UserId;
        if (state != "missing")
        {
            await using var mutate = _source.CreateCommand(state == "unverified"
                ? "UPDATE identity.user_emails SET verified_at=NULL WHERE user_id=@target"
                : "UPDATE identity.users SET status=3 WHERE id=@target");
            mutate.Parameters.AddWithValue("target", targetId); await mutate.ExecuteNonQueryAsync();
        }
        using var scope = _factory.Services.CreateScope();
        var issuer = scope.ServiceProvider.GetRequiredKeyedService<IIdentityPermitIssuer>(AccessOwner.Community);
        var failure = await Assert.ThrowsAsync<AccessCheckException>(() => issuer.AcquireAsync(
            Request() with { Purpose = IdentityPurpose.CommunityMemberAdmission, PeerId = targetId }, default));
        Assert.Equal("RESOURCE_NOT_FOUND", failure.Code);
    }

    [Fact]
    public async Task Admission_purpose_is_not_accepted_for_another_owner_or_without_a_target()
    {
        using var scope = _factory.Services.CreateScope();
        var community = scope.ServiceProvider.GetRequiredKeyedService<IIdentityPermitIssuer>(AccessOwner.Community);
        var messaging = scope.ServiceProvider.GetRequiredKeyedService<IIdentityPermitIssuer>(AccessOwner.Messaging);
        var admission = Request() with { Purpose = IdentityPurpose.CommunityMemberAdmission, PeerId = _actor.UserId };
        Assert.Equal("INVALID_PERMIT_REQUEST", (await Assert.ThrowsAsync<AccessCheckException>(() => messaging.AcquireAsync(admission, default))).Code);
        Assert.Equal("INVALID_PERMIT_REQUEST", (await Assert.ThrowsAsync<AccessCheckException>(() => community.AcquireAsync(admission with { PeerId = null }, default))).Code);
        Assert.Equal("INVALID_PERMIT_REQUEST", (await Assert.ThrowsAsync<AccessCheckException>(() => community.AcquireAsync(admission with { Purpose = IdentityPurpose.CommunityWrite }, default))).Code);
    }

    [Fact]
    public async Task Target_account_fence_invalidates_an_already_issued_community_admission_permit()
    {
        var target = await RegisterActorAsync();
        using var scope = _factory.Services.CreateScope();
        var issuer = scope.ServiceProvider.GetRequiredKeyedService<IIdentityPermitIssuer>(AccessOwner.Community);
        var permit = await issuer.AcquireAsync(Request() with { Purpose = IdentityPurpose.CommunityMemberAdmission, PeerId = target.UserId }, default);
        var targetScope = permit.Scopes.Single(s => s.Kind == 1 && s.UserId == target.UserId);
        var receiver = scope.ServiceProvider.GetServices<IIdentityFenceOwner>().Single(s => s.Owner == AccessOwner.Community);
        await receiver.ApplyAsync(new(Guid.NewGuid(), Guid.NewGuid(), 1, [targetScope with { Epoch = targetScope.Epoch + 1 }]), default);
        await using var work = await new RelationalWorkScopeFactory(_source).OpenAsync(default);
        var failure = await Assert.ThrowsAsync<AccessCheckException>(() => scope.ServiceProvider.GetRequiredService<CommunityIdentityAccess>().AdmitAsync(work, permit, default));
        Assert.Equal("ACCESS_CHANGED", failure.Code);
    }

    [Fact]
    public async Task Uncommitted_work_scope_rolls_back_its_writes()
    {
        var id = Guid.CreateVersion7();
        await using (var scope = await new RelationalWorkScopeFactory(_source).OpenAsync(default))
        {
            await using var command = scope.CreateCommand("INSERT INTO community.outbox_events (id,event_type,aggregate_type,aggregate_id,payload) VALUES (@id,'Test.Rollback','test',@id,'{}')");
            command.Parameters.AddWithValue("id", id);
            await command.ExecuteNonQueryAsync();
        }
        await using var read = _source.CreateCommand("SELECT count(*) FROM community.outbox_events WHERE id = @id");
        read.Parameters.AddWithValue("id", id);
        Assert.Equal(0L, await read.ExecuteScalarAsync());
    }

    public async Task DisposeAsync()
    {
        _client.Dispose();
        await _factory.DisposeAsync();
        await _source.DisposeAsync();
    }
}
