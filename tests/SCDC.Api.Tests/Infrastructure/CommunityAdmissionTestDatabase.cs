using Npgsql;
using SCDC.DbMigrator;

namespace SCDC.Api.Tests.Infrastructure;

internal static class CommunityAdmissionTestDatabase
{
    internal static async Task UpgradeAsync(string adminConnection)
    {
        if (!new NpgsqlConnectionStringBuilder(adminConnection).Database!.EndsWith("_test", StringComparison.Ordinal))
            throw new InvalidOperationException("An isolated test database is required.");
        foreach (var file in CommunityOwnerMigration.Files)
            await CommunityOwnerMigration.ApplyAsync(adminConnection, file, await File.ReadAllTextAsync(Path.Combine(
                SCDC.Api.Tests.Community.CommunityMigrationTests.RepoRoot, "database/postgres/community", file)));
    }
}
