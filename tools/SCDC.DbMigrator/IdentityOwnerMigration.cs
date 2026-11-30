using System.Security.Cryptography;
using System.Text;
using Npgsql;

namespace SCDC.DbMigrator;

/// <summary>Checksummed, offline migrations owned by the extracted Identity database.</summary>
public static class IdentityOwnerMigration
{
    public const string ValidationFileName = "20261129_acc-w05_validation.sql";
    public const int ValidationVersion = 2026112901;
    public const string OperatorFileName = "20261129_acc-w06_operator.sql";
    public const int OperatorVersion = 2026112902;
    public const string RetentionFileName = "20261130_acc-w07_retention.sql";
    public const int RetentionVersion = 2026113001;
    public static IReadOnlyList<string> Files { get; } = [ValidationFileName, OperatorFileName, RetentionFileName];

    public static bool Supports(string fileName) => Files.Contains(fileName);

    public static async Task<bool> ApplyAsync(string connectionString, string fileName, string sql, CancellationToken ct = default)
    {
        var version = fileName switch
        {
            ValidationFileName => ValidationVersion,
            OperatorFileName => OperatorVersion,
            RetentionFileName => RetentionVersion,
            _ => throw new MigrationPreflightException("Unsupported Identity owner migration.")
        };
        var checksum = Convert.ToHexStringLower(SHA256.HashData(Encoding.UTF8.GetBytes(sql)));
        await using var connection = new NpgsqlConnection(connectionString);
        await connection.OpenAsync(ct);
        await using var tx = await connection.BeginTransactionAsync(ct);
        await using (var gate = new NpgsqlCommand("SET LOCAL lock_timeout='5s'; SELECT pg_advisory_xact_lock(1935893324,1)", connection, tx))
            await gate.ExecuteNonQueryAsync(ct);
        await using (var prerequisite = new NpgsqlCommand("SELECT to_regclass('identity.account_token_policies') IS NOT NULL AND to_regclass('identity.access_changes') IS NOT NULL", connection, tx))
            if (await prerequisite.ExecuteScalarAsync(ct) is not true)
                throw new MigrationPreflightException("Identity session/email baseline is required before the account upgrade.");
        await using (var owner = new NpgsqlCommand("SELECT has_schema_privilege(current_user,'identity','CREATE')", connection, tx))
            if (await owner.ExecuteScalarAsync(ct) is not true)
                throw new MigrationPreflightException("An Identity database owner credential is required; runtime cannot migrate.");
        if (version > ValidationVersion)
        {
            await using var previous = new NpgsqlCommand("SELECT EXISTS(SELECT 1 FROM identity.schema_migrations WHERE module='identity' AND version=@v)", connection, tx);
            previous.Parameters.AddWithValue("v", version==RetentionVersion ? OperatorVersion : ValidationVersion);
            if (await previous.ExecuteScalarAsync(ct) is not true) throw new MigrationPreflightException("Apply Identity owner upgrades in order.");
        }
        await using (var lookup = new NpgsqlCommand("SELECT checksum FROM identity.schema_migrations WHERE module='identity' AND version=@v", connection, tx))
        {
            lookup.Parameters.AddWithValue("v", version);
            if (await lookup.ExecuteScalarAsync(ct) is string existing)
            {
                if (existing != checksum) throw new MigrationPreflightException("Identity account migration checksum differs from the applied migration.");
                await tx.CommitAsync(ct);
                return false;
            }
        }
        await using (var writers = new NpgsqlCommand("SELECT EXISTS(SELECT 1 FROM pg_stat_activity WHERE datname=current_database() AND usename='scdc_identity' AND pid<>pg_backend_pid())", connection, tx))
            if (await writers.ExecuteScalarAsync(ct) is true)
                throw new MigrationPreflightException("Stop and drain Identity runtime connections before the account upgrade.");
        await using (var migrate = new NpgsqlCommand(sql, connection, tx)) await migrate.ExecuteNonQueryAsync(ct);
        await using (var record = new NpgsqlCommand("INSERT INTO identity.schema_migrations(module,version,checksum) VALUES('identity',@v,@c)", connection, tx))
        {
            record.Parameters.AddWithValue("v", version); record.Parameters.AddWithValue("c", checksum);
            await record.ExecuteNonQueryAsync(ct);
        }
        await tx.CommitAsync(ct);
        return true;
    }
}
