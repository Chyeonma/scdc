namespace SCDC.DbMigrator;

public static class MessagingDatabaseTransfer
{
    public const long BaselineVersion = 2026112908;
    public static Task<bool> RunAsync(OwnerTransferOptions options, CancellationToken token = default) =>
        new OwnerDatabaseTransfer(OwnerTransferProfile.Messaging).RunAsync(options, token);
}
