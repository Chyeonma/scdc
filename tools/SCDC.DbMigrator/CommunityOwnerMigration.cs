using System.Security.Cryptography;
using System.Text;
using Npgsql;

namespace SCDC.DbMigrator;

public static class CommunityOwnerMigration
{
    public const string AdmissionFileName = "20261130_com-w09_admission.sql";
    public const int AdmissionVersion = 2026113009;
    public const string InvitationsFileName = "20261130_com-w10_invitations.sql";
    public const int InvitationsVersion = 2026113010;
    public static IReadOnlyList<string> Files { get; } = [AdmissionFileName, InvitationsFileName];
    public static bool Supports(string file) => Files.Contains(file);
    public static async Task<bool> ApplyAsync(string connectionString, string file, string sql, CancellationToken ct = default)
    {
        if (!Supports(file)) throw new MigrationPreflightException("Unsupported Community owner migration.");
        var version = file == AdmissionFileName ? AdmissionVersion : InvitationsVersion;
        var checksum = Convert.ToHexStringLower(SHA256.HashData(Encoding.UTF8.GetBytes(sql)));
        await using var connection = new NpgsqlConnection(connectionString);
        await connection.OpenAsync(ct);
        await using var transaction = await connection.BeginTransactionAsync(ct);
        await using (var gate = new NpgsqlCommand("SET LOCAL lock_timeout='5s'; SELECT pg_advisory_xact_lock(1935893324,2)", connection, transaction))
            await gate.ExecuteNonQueryAsync(ct);
        await using (var required = new NpgsqlCommand("""
            SELECT to_regclass('community.schema_migrations') IS NOT NULL
                AND to_regclass('community.access_changes') IS NOT NULL
                AND to_regclass('community.channel_provisions') IS NOT NULL
                AND has_schema_privilege(current_user,'community','CREATE')
            """, connection, transaction))
            if (await required.ExecuteScalarAsync(ct) is not true)
                throw new MigrationPreflightException("Community owner credentials and the current Community baseline are required.");
        await using (var lookup = new NpgsqlCommand("SELECT checksum FROM community.schema_migrations WHERE module='community' AND version=@version", connection, transaction))
        {
            lookup.Parameters.AddWithValue("version", version);
            if (await lookup.ExecuteScalarAsync(ct) is string existing)
            {
                if (existing != checksum) throw new MigrationPreflightException("Community owner migration checksum differs.");
                await transaction.CommitAsync(ct);
                return false;
            }
        }
        if (version == InvitationsVersion)
        {
            await using var prerequisite = new NpgsqlCommand("SELECT EXISTS(SELECT 1 FROM community.schema_migrations WHERE module='community' AND version=@version)", connection, transaction);
            prerequisite.Parameters.AddWithValue("version", AdmissionVersion);
            if (await prerequisite.ExecuteScalarAsync(ct) is not true) throw new MigrationPreflightException("Apply Community admission before invitations.");
        }
        await using (var writers = new NpgsqlCommand("""
            SELECT EXISTS(SELECT 1 FROM pg_stat_activity WHERE datname=current_database()
                AND usename IN('scdc_community','scdc_community_service') AND pid<>pg_backend_pid())
            """, connection, transaction))
            if (await writers.ExecuteScalarAsync(ct) is true)
                throw new MigrationPreflightException("Stop and drain Community runtime connections before upgrading.");
        await using (var migrate = new NpgsqlCommand(sql, connection, transaction)) await migrate.ExecuteNonQueryAsync(ct);
        await using (var record = new NpgsqlCommand("INSERT INTO community.schema_migrations(module,version,checksum) VALUES('community',@version,@checksum)", connection, transaction))
        {
            record.Parameters.AddWithValue("version", version); record.Parameters.AddWithValue("checksum", checksum);
            await record.ExecuteNonQueryAsync(ct);
        }
        await transaction.CommitAsync(ct);
        return true;
    }
}
