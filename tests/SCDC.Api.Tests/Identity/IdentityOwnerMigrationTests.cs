using System.Security.Cryptography;
using System.Text;
using Npgsql;
using SCDC.Api.Tests.Community;
using SCDC.DbMigrator;
using SCDC.Modules.Identity.Application;

namespace SCDC.Api.Tests.Identity;

public sealed class IdentityOwnerMigrationTests : IAsyncLifetime
{
    private readonly string name = "scdc_account_migration_" + Guid.NewGuid().ToString("N")[..12] + "_test";
    private string target = null!, runtime = null!, sql = null!;
    private string Root => CommunityMigrationTests.RepoRoot;
    private string Admin => Environment.GetEnvironmentVariable("ConnectionStrings__TestDatabase") ?? throw new InvalidOperationException("A test admin connection is required.");

    public async Task InitializeAsync()
    {
        if (!new NpgsqlConnectionStringBuilder(Admin).Database!.EndsWith("_test", StringComparison.Ordinal)) throw new InvalidOperationException("Test databases only.");
        await Execute(Admin, $"CREATE DATABASE \"{name}\"");
        target = new NpgsqlConnectionStringBuilder(Admin) { Database = name, Pooling = false }.ConnectionString;
        runtime = new NpgsqlConnectionStringBuilder(Environment.GetEnvironmentVariable("ConnectionStrings__Identity")!) { Database = name, Pooling = false }.ConnectionString;
        var schema = await File.ReadAllTextAsync(Path.Combine(Root, "database/postgres/identity/schema.sql"));
        var checksum = Convert.ToHexStringLower(SHA256.HashData(Encoding.UTF8.GetBytes(schema)));
        await Execute(target, "CREATE EXTENSION IF NOT EXISTS pg_trgm;" + schema);
        await Execute(target, (await File.ReadAllTextAsync(Path.Combine(Root, "database/postgres/identity/baseline.sql"))).Replace(":'baseline_checksum'", "'" + checksum + "'"));
        await Execute(target, await File.ReadAllTextAsync(Path.Combine(Root, "database/postgres/identity/runtime-grants.sql")));
        await IdentityEmailMigration.ApplyAsync(target, await File.ReadAllTextAsync(Path.Combine(Root, "database/postgres/identity", IdentityEmailMigration.FileName)));
        sql = await File.ReadAllTextAsync(Path.Combine(Root, "database/postgres/identity", IdentityOwnerMigration.ValidationFileName));
    }

    [Fact]
    public async Task Owner_upgrade_preserves_data_replays_without_writes_and_rejects_a_different_checksum()
    {
        var id = await Seed(string.Concat(Enumerable.Repeat("😀",32)));
        var before = await Scalar(target, $"SELECT row_to_json(p)::text FROM identity.user_profiles p WHERE user_id='{id}'");
        Assert.True(await Apply()); Assert.False(await Apply());
        Assert.Equal(before, await Scalar(target, $"SELECT row_to_json(p)::text FROM identity.user_profiles p WHERE user_id='{id}'"));
        await Assert.ThrowsAsync<MigrationPreflightException>(() => IdentityOwnerMigration.ApplyAsync(target, IdentityOwnerMigration.ValidationFileName, sql+"\n-- changed"));
        await Assert.ThrowsAsync<PostgresException>(() => Execute(runtime, $"UPDATE identity.user_profiles SET display_name=@v WHERE user_id='{id}'", string.Concat(Enumerable.Repeat("😀",33))));
        Assert.Equal(before, await Scalar(target, $"SELECT row_to_json(p)::text FROM identity.user_profiles p WHERE user_id='{id}'"));
    }

    [Fact]
    public async Task Invalid_legacy_profile_stops_upgrade_atomically_instead_of_truncating_it()
    {
        var id = await Seed(string.Concat(Enumerable.Repeat("😀",33)));
        await Assert.ThrowsAsync<PostgresException>(Apply);
        Assert.Equal(string.Concat(Enumerable.Repeat("😀",33)), await Scalar(target, $"SELECT display_name FROM identity.user_profiles WHERE user_id='{id}'"));
        Assert.Equal(0L, await Scalar(target, "SELECT count(*) FROM identity.schema_migrations WHERE version=2026112901"));
        Assert.Equal(false, await Scalar(target, "SELECT to_regprocedure('identity.utf16_length(text)') IS NOT NULL"));
    }

    [Fact]
    public async Task Runtime_cannot_upgrade_and_owner_waits_for_runtime_connections_to_drain()
    {
        await using (var writer = new NpgsqlConnection(runtime))
        {
            await writer.OpenAsync();
            await Assert.ThrowsAsync<MigrationPreflightException>(Apply);
            await Assert.ThrowsAsync<MigrationPreflightException>(() => IdentityOwnerMigration.ApplyAsync(runtime, IdentityOwnerMigration.ValidationFileName, sql));
        }
        Assert.True(await Apply());
    }

    [Fact]
    public async Task Owner_trim_matches_NET_whitespace_and_counts_supplementary_characters_as_two_units()
    {
        Assert.True(await Apply());
        foreach (var c in Enumerable.Range(0, 65536).Select(value => (char)value).Where(char.IsWhiteSpace))
        {
            var value = c + "vi-VN 😀" + c;
            Assert.Equal(value.Trim(), await Scalar(runtime, "SELECT identity.trim_text(@v)", value));
        }
        foreach (var value in new[] { "", "a", "Tiếng Việt", "😀", "👩‍💻", new string('a',64) })
            Assert.Equal(value.Length, Convert.ToInt32(await Scalar(runtime, "SELECT identity.utf16_length(@v)", value)));
    }

    private Task<bool> Apply() => IdentityOwnerMigration.ApplyAsync(target, IdentityOwnerMigration.ValidationFileName, sql);

    [Fact]
    public async Task Operator_receipts_require_ordered_owner_upgrade_and_remain_immutable_after_grants_are_reapplied()
    {
        var upgrade = await File.ReadAllTextAsync(Path.Combine(Root,"database/postgres/identity",IdentityOwnerMigration.OperatorFileName));
        Task<bool> OperatorUpgrade(string value) => IdentityOwnerMigration.ApplyAsync(target,IdentityOwnerMigration.OperatorFileName,value);
        await Assert.ThrowsAsync<MigrationPreflightException>(()=>OperatorUpgrade(upgrade));
        Assert.True(await Apply()); Assert.True(await OperatorUpgrade(upgrade)); Assert.False(await OperatorUpgrade(upgrade));
        await Assert.ThrowsAsync<MigrationPreflightException>(()=>OperatorUpgrade(upgrade+"\n-- drift"));
        await Execute(target,await File.ReadAllTextAsync(Path.Combine(Root,"database/postgres/identity/runtime-grants.sql")));
        Assert.Equal(false,await Scalar(runtime,"SELECT has_table_privilege(current_user,'identity.operator_requests','UPDATE')"));
        Assert.Equal(false,await Scalar(runtime,"SELECT has_table_privilege(current_user,'identity.operator_requests','DELETE')"));
        Assert.Equal(true,await Scalar(runtime,"SELECT has_table_privilege(current_user,'identity.operator_requests','INSERT')"));
        await Assert.ThrowsAsync<PostgresException>(()=>Execute(runtime,"DELETE FROM identity.operator_requests"));
    }
    [Fact]
    public async Task Retention_upgrade_requires_operator_baseline_preserves_original_terminal_time_and_replays_by_checksum()
    {
        var file=IdentityOwnerMigration.RetentionFileName;
        var upgrade=await File.ReadAllTextAsync(Path.Combine(Root,"database/postgres/identity",file));
        await Assert.ThrowsAsync<MigrationPreflightException>(()=>IdentityOwnerMigration.ApplyAsync(target,file,upgrade));
        await Apply();
        await IdentityOwnerMigration.ApplyAsync(target,IdentityOwnerMigration.OperatorFileName,await File.ReadAllTextAsync(Path.Combine(Root,"database/postgres/identity",IdentityOwnerMigration.OperatorFileName)));
        var user=await Seed("Migration fixture");var operation=Guid.NewGuid();
        await Execute(target,$"INSERT INTO identity.access_changes(operation_id,user_id,routing_generation,owners,phase,payload,command_fingerprint,committed_at) VALUES('{operation}','{user}',1,ARRAY['Community','Messaging'],1,'{{}}','{new string('a',64)}',clock_timestamp()-interval '8 days')");
        Assert.True(await IdentityOwnerMigration.ApplyAsync(target,file,upgrade));
        Assert.False(await IdentityOwnerMigration.ApplyAsync(target,file,upgrade));
        Assert.Equal(true,await Scalar(target,$"SELECT terminal_at=committed_at FROM identity.access_changes WHERE operation_id='{operation}'"));
        await Assert.ThrowsAsync<MigrationPreflightException>(()=>IdentityOwnerMigration.ApplyAsync(target,file,upgrade+"\n-- drift"));
    }

    private async Task<Guid> Seed(string displayName)
    {
        var id = Guid.NewGuid();
        await Execute(target, $"INSERT INTO identity.users(id,username,status) VALUES('{id}','migration_actor',0); INSERT INTO identity.user_profiles(user_id,display_name) VALUES('{id}',@v);", displayName);
        return id;
    }
    private static async Task Execute(string connection, string statement, string? value = null)
    {
        await using var db = new NpgsqlConnection(connection); await db.OpenAsync();
        await using var cmd = new NpgsqlCommand(statement,db);
        if(value is not null)cmd.Parameters.AddWithValue("v",value);
        await cmd.ExecuteNonQueryAsync();
    }
    private static async Task<object?> Scalar(string connection, string statement, string? value = null)
    {
        await using var db = new NpgsqlConnection(connection); await db.OpenAsync();
        await using var cmd = new NpgsqlCommand(statement,db);
        if(value is not null)cmd.Parameters.AddWithValue("v",value);
        return await cmd.ExecuteScalarAsync();
    }
    public async Task DisposeAsync() => await Execute(Admin,$"DROP DATABASE IF EXISTS \"{name}\" WITH (FORCE)");
}
