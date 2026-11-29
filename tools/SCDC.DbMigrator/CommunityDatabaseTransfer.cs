namespace SCDC.DbMigrator;

public static class CommunityDatabaseTransfer
{
    public const long BaselineVersion = 2026112610;
    public static Task<bool> RunAsync(OwnerTransferOptions options, CancellationToken token = default) =>
        new OwnerDatabaseTransfer(OwnerTransferProfile.Community).RunAsync(options, token);
}
