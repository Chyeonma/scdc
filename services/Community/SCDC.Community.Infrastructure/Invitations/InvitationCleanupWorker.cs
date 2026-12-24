using Microsoft.Extensions.Hosting;
using Microsoft.Extensions.Logging;
using Npgsql;
using SCDC.Modules.Community.Application.Admission;
using SCDC.Modules.Community.Infrastructure.Persistence;

namespace SCDC.Modules.Community.Infrastructure.Invitations;

internal sealed class InvitationCleanupWorker(RelationalWorkScopeFactory scopes, MemberInvitationPersistence invitations,
    TimeProvider clock, ILogger<InvitationCleanupWorker> logger) : BackgroundService
{
    internal async Task<int> CleanAsync(CancellationToken ct)
    {
        var count = 0;
        for (var batch = 0; batch < 5; batch++)
        {
            await using var scope = await scopes.OpenAsync(ct);
            Guid server;
            await using (var query = scope.CreateCommand("""
                SELECT s.id FROM community.servers s WHERE
                    EXISTS(SELECT 1 FROM community.invites i WHERE i.server_id=s.id AND i.protected_token IS NOT NULL
                        AND (i.revoked_at IS NOT NULL OR i.expires_at<=clock_timestamp() OR i.max_uses IS NOT NULL AND i.use_count>=i.max_uses))
                    OR EXISTS(SELECT 1 FROM community.member_invitations i WHERE i.server_id=s.id AND i.status='pending' AND i.expires_at<=clock_timestamp())
                ORDER BY s.id LIMIT 1 FOR UPDATE OF s SKIP LOCKED
                """))
            {
                if (await query.ExecuteScalarAsync(ct) is not Guid id) { await scope.CommitAsync(ct); break; }
                server = id;
            }
            await using (var clear = scope.CreateCommand("""
                UPDATE community.invites SET protected_token=NULL WHERE id IN(
                    SELECT id FROM community.invites WHERE server_id=@server AND protected_token IS NOT NULL
                        AND (revoked_at IS NOT NULL OR expires_at<=clock_timestamp() OR max_uses IS NOT NULL AND use_count>=max_uses)
                    ORDER BY id LIMIT 50)
                """))
            {
                clear.Parameters.AddWithValue("server", server); count += await clear.ExecuteNonQueryAsync(ct);
            }
            await invitations.ExpireAsync(scope, server, null, clock.GetUtcNow(), ct);
            await scope.CommitAsync(ct);
        }
        return count;
    }
    protected override async Task ExecuteAsync(CancellationToken stoppingToken)
    {
        using var timer = new PeriodicTimer(TimeSpan.FromSeconds(30));
        try
        {
            do
            {
                try { await CleanAsync(stoppingToken); }
                catch (Exception error) when (error is NpgsqlException or AdmissionFailure)
                { logger.LogWarning("Invitation cleanup could not complete ({FailureType}).", error.GetType().Name); }
            } while (await timer.WaitForNextTickAsync(stoppingToken));
        }
        catch (OperationCanceledException) when (stoppingToken.IsCancellationRequested) { }
    }
}
