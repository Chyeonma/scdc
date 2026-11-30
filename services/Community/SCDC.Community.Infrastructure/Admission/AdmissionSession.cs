using SCDC.Contracts.Identity;
using SCDC.Modules.Community.Application.Admission;
using SCDC.Modules.Community.Features.Permissions.Infrastructure;
using SCDC.Modules.Community.Infrastructure.Access;
using SCDC.Modules.Community.Infrastructure.Persistence;

namespace SCDC.Modules.Community.Infrastructure.Admission;

internal enum AdmissionAccess { Owner, JoinMode, ReviewRequests, ManageInvites, OwnRequest, OwnInvitation }

internal sealed class AdmissionSessions(RelationalWorkScopeFactory scopes, CommunityIdentityAccess accounts,
    CommunityManagementGuard management)
{
    public async Task<AdmissionSession> OpenAsync(AccountActor actor, Guid server, AdmissionAccess access,
        CancellationToken ct, bool write = true, Guid? peer = null)
    {
        var managed = access is AdmissionAccess.Owner or AdmissionAccess.JoinMode or AdmissionAccess.ReviewRequests or AdmissionAccess.ManageInvites;
        // Check management rights before asking Identity about a target account. Both rights
        // and membership epoch are checked again under the final server lock.
        if (peer is not null)
        {
            if (!managed) throw new InvalidOperationException("A target permit requires a management use case.");
            await using var inspection = await OpenAsync(actor, server, access, ct, write: false);
            await inspection.CommitAsync(ct);
        }
        var purpose = peer is not null ? IdentityPurpose.CommunityMemberAdmission
            : write ? IdentityPurpose.CommunityManage : IdentityPurpose.AccountRead;
        var permit = await accounts.AcquireAsync(actor, purpose, server, Guid.NewGuid(), ct, peer: peer);
        var scope = await scopes.OpenAsync(ct);
        try
        {
            CommunityAccountLease lease;
            if (managed)
            {
                var permission = access switch
                {
                    AdmissionAccess.JoinMode => "manage_join_mode",
                    AdmissionAccess.ReviewRequests => "review_join_requests",
                    AdmissionAccess.ManageInvites => "manage_invites",
                    _ => null
                };
                var managedLease = await management.AcquireAsync(scope, actor, server, write,
                    access == AdmissionAccess.Owner, ct, permit, permission);
                lease = managedLease.Account;
            }
            else lease = await accounts.AdmitAsync(scope, permit, ct);
            AdmissionServer state;
            await using (var query = scope.CreateCommand($"""
                SELECT id,owner_user_id,visibility,join_mode,version,access_version
                FROM community.servers WHERE id=@server AND status=1 AND deleted_at IS NULL
                FOR {(write ? "UPDATE" : "SHARE")}
                """))
            {
                query.Parameters.AddWithValue("server", server);
                await using var rows = await query.ExecuteReaderAsync(ct);
                if (!await rows.ReadAsync(ct)) throw AdmissionRules.Missing();
                state = new(rows.GetGuid(0), rows.GetGuid(1), rows.GetInt16(2), rows.GetInt16(3), rows.GetInt32(4), rows.GetInt32(5));
            }
            if (access == AdmissionAccess.OwnRequest && state.Visibility != 1)
            {
                await using var known = scope.CreateCommand("SELECT EXISTS(SELECT 1 FROM community.join_requests WHERE server_id=@server AND user_id=@actor)");
                known.Parameters.AddWithValue("server", server); known.Parameters.AddWithValue("actor", actor.UserId);
                if (await known.ExecuteScalarAsync(ct) is not true) throw AdmissionRules.Missing();
            }
            if (write && !managed)
            {
                await using var pending = scope.CreateCommand("SELECT EXISTS(SELECT 1 FROM community.access_changes WHERE server_id=@server AND phase=0)");
                pending.Parameters.AddWithValue("server", server);
                if (await pending.ExecuteScalarAsync(ct) is true) throw new AccessCheckException("ACCESS_PENDING");
            }
            return new(scope, accounts, lease, state, actor);
        }
        catch { await scope.DisposeAsync(); throw; }
    }
}

internal sealed class AdmissionSession(RelationalWorkScope scope, CommunityIdentityAccess accounts,
    CommunityAccountLease lease, AdmissionServer server, AccountActor actor) : IAdmissionTransaction
{
    private DateTimeOffset? invitationDeadline;
    private string? expiryCode;
    public RelationalWorkScope Scope => scope;
    public AdmissionServer Server => server;
    public AccountActor Actor => actor;
    public void RequireUntil(DateTimeOffset expiry, string code)
    {
        if (invitationDeadline is null || expiry < invitationDeadline) { invitationDeadline = expiry; expiryCode = code; }
    }
    public async Task CommitAsync(CancellationToken ct)
    {
        await accounts.EnsureAsync(scope, lease, ct);
        if (invitationDeadline is { } expiry)
        {
            await using var check = scope.CreateCommand("SELECT clock_timestamp()<@expiry");
            check.Parameters.AddWithValue("expiry", expiry);
            if (await check.ExecuteScalarAsync(ct) is not true)
                throw AdmissionRules.Conflict(expiryCode!, "The invitation expired before the operation could be committed.");
        }
        await scope.CommitAsync(ct);
    }
    public ValueTask DisposeAsync() => scope.DisposeAsync();
}
