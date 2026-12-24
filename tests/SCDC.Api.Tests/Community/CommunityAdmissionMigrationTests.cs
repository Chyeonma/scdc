using Npgsql;
using SCDC.DbMigrator;

namespace SCDC.Api.Tests.Community;

public sealed partial class CommunityMigrationTests
{
    private async Task AdmissionBaselineAsync()
    {
        foreach (var file in new[] { "schema.sql", "baseline.sql", "runtime-grants.sql" })
            await ExecuteAsync(await ReadAsync("database/postgres/community/" + file));
    }
    private Task<string> AdmissionSqlAsync(string file) => ReadAsync("database/postgres/community/" + file);
    private async Task<object?> AdmissionScalarAsync(string sql)
    {
        await using var connection = new NpgsqlConnection(_connectionString); await connection.OpenAsync();
        await using var command = new NpgsqlCommand(sql, connection); return await command.ExecuteScalarAsync();
    }
    [Fact]
    public async Task Admission_owner_upgrades_are_ordered_repeatable_and_reject_checksum_drift()
    {
        await AdmissionBaselineAsync();
        var invitations = await AdmissionSqlAsync(CommunityOwnerMigration.InvitationsFileName);
        await Assert.ThrowsAsync<MigrationPreflightException>(() => CommunityOwnerMigration.ApplyAsync(_connectionString, CommunityOwnerMigration.InvitationsFileName, invitations));
        foreach (var file in CommunityOwnerMigration.Files)
        {
            var sql = await AdmissionSqlAsync(file);
            Assert.True(await CommunityOwnerMigration.ApplyAsync(_connectionString, file, sql));
            Assert.False(await CommunityOwnerMigration.ApplyAsync(_connectionString, file, sql));
            await Assert.ThrowsAsync<MigrationPreflightException>(() => CommunityOwnerMigration.ApplyAsync(_connectionString, file, sql + "\n-- drift"));
        }
        Assert.Equal("numeric", await AdmissionScalarAsync("SELECT data_type FROM information_schema.columns WHERE table_schema='community' AND table_name='invites' AND column_name='use_count'"));
        await ExecuteAsync(await ReadAsync("database/postgres/community/runtime-grants.sql"));
        Assert.Equal(false, await AdmissionScalarAsync("SELECT has_table_privilege('scdc_community','community.member_invitations','DELETE') OR has_table_privilege('scdc_community','community.join_requests','DELETE') OR has_table_privilege('scdc_community','community.invites','DELETE')"));
    }
    [Fact]
    public async Task Admission_failed_upgrade_rolls_back_schema_and_ledger_together()
    {
        await AdmissionBaselineAsync();
        var sql = await AdmissionSqlAsync(CommunityOwnerMigration.AdmissionFileName);
        await Assert.ThrowsAsync<PostgresException>(() => CommunityOwnerMigration.ApplyAsync(_connectionString, CommunityOwnerMigration.AdmissionFileName, sql + "\nSELECT 1/0;"));
        Assert.Equal(true, await AdmissionScalarAsync("SELECT to_regclass('community.join_requests') IS NULL AND NOT EXISTS(SELECT 1 FROM community.schema_migrations WHERE version=2026113009)"));
        Assert.True(await CommunityOwnerMigration.ApplyAsync(_connectionString, CommunityOwnerMigration.AdmissionFileName, sql));
    }
    [Fact]
    public async Task Admission_upgrade_requires_owner_and_drained_runtime_connections()
    {
        await AdmissionBaselineAsync();
        var runtime = new NpgsqlConnectionStringBuilder(Environment.GetEnvironmentVariable("ConnectionStrings__Community")!)
            { Database = _database, Pooling = false }.ConnectionString;
        var sql = await AdmissionSqlAsync(CommunityOwnerMigration.AdmissionFileName);
        await Assert.ThrowsAsync<MigrationPreflightException>(() => CommunityOwnerMigration.ApplyAsync(runtime, CommunityOwnerMigration.AdmissionFileName, sql));
        await using (var writer = new NpgsqlConnection(runtime))
        {
            await writer.OpenAsync();
            await Assert.ThrowsAsync<MigrationPreflightException>(() => CommunityOwnerMigration.ApplyAsync(_connectionString, CommunityOwnerMigration.AdmissionFileName, sql));
        }
        Assert.True(await CommunityOwnerMigration.ApplyAsync(_connectionString, CommunityOwnerMigration.AdmissionFileName, sql));
    }
    [Fact]
    public async Task Invitation_upgrade_refuses_legacy_custom_role_instead_of_silently_escalating_admission()
    {
        await AdmissionBaselineAsync();
        var server = Guid.CreateVersion7(); var role = Guid.CreateVersion7(); var user = Guid.CreateVersion7();
        await ExecuteAsync($"""
            BEGIN;
            INSERT INTO community.servers(id,owner_user_id,name,slug,search_name) VALUES('{server}','{user}','Legacy','legacy-admission','legacy');
            INSERT INTO community.server_members(server_id,user_id,membership_id) VALUES('{server}','{user}','{Guid.CreateVersion7()}');
            INSERT INTO community.roles(server_id,name,name_key,is_default,is_system) VALUES('{server}','@everyone','@everyone',true,true);
            INSERT INTO community.roles(id,server_id,name,name_key) VALUES('{role}','{server}','Custom','custom');
            INSERT INTO community.invites(server_id,created_by_user_id,code_hash,default_role_id) VALUES('{server}','{user}','{new string('a',64)}','{role}');
            COMMIT;
            """);
        await CommunityOwnerMigration.ApplyAsync(_connectionString, CommunityOwnerMigration.AdmissionFileName, await AdmissionSqlAsync(CommunityOwnerMigration.AdmissionFileName));
        var invitations = await AdmissionSqlAsync(CommunityOwnerMigration.InvitationsFileName);
        await Assert.ThrowsAsync<PostgresException>(() => CommunityOwnerMigration.ApplyAsync(_connectionString, CommunityOwnerMigration.InvitationsFileName, invitations));
        Assert.Equal(true, await AdmissionScalarAsync("SELECT NOT EXISTS(SELECT 1 FROM information_schema.columns WHERE table_schema='community' AND table_name='invites' AND column_name='protected_token')"));
        Assert.Equal(role, await AdmissionScalarAsync("SELECT default_role_id FROM community.invites"));
    }
}
