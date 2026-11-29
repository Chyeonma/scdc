namespace SCDC.DbMigrator;

// Closed owner profiles. Runtime input cannot supply SQL identifiers or seed allowances.
internal sealed record OwnerTransferProfile(string Schema, string Name, long BaselineVersion, int LockId,
    (long Version, string File)[] Migrations, string[] SeedTables, string EmptyBaselineSql,
    Func<string, string> NormalizeSchema)
{
    public string SourceRole => "scdc_" + Schema;
    public string TargetRole => SourceRole + "_service";
    public static readonly OwnerTransferProfile Community = new("community", "Community", CommunityDatabaseTransfer.BaselineVersion, 310,
        [(1, "001-community-create-view.sql"), (2, "002-community-search.sql"),
         (3, "003-community-roles.sql"), (4, "004-community-channels-access.sql"),
         (20261120, "20261120_s2-03_module_databases.sql"), (2026112204, "20261122_s2-04_drop-community-fk.sql"),
         (2026112307, "20261123_s2-07_community_access.sql"), (2026112409, "20261124_s2-09_channel_provisioning.sql")],
        ["permissions", "schema_migrations"],
        """
        SELECT (SELECT count(*)=8 FROM community.schema_migrations)
          AND (SELECT count(*)=6 FROM community.permissions)
          AND NOT EXISTS(SELECT * FROM (VALUES
           ('manage_channels','Manage channels'),('manage_invites','Manage invitations'),
           ('review_join_requests','Review join requests'),('manage_join_mode','Manage join mode'),
           ('manage_channel_access','Manage channel access'),('channel_view','View a channel')) AS seed(code,description)
           EXCEPT SELECT code::text,description::text FROM community.permissions)
        """, NormalizeCommunity);
    public static readonly OwnerTransferProfile Messaging = new("messaging", "Messaging", MessagingDatabaseTransfer.BaselineVersion, 308,
        [(20261120, "20261120_s2-03_module_databases.sql"),
         (2026112205, "20261122_s2-05_drop-messaging-fk-views.sql"),
         (2026112409, "20261124_s2-09_channel_provisioning.sql")],
        ["schema_migrations"], "SELECT count(*)=3 FROM messaging.schema_migrations", schema => schema);

    private static string NormalizeCommunity(string schema)
    {
        // PG18 moves varchar[] -> text[] casts onto each literal on first restore.
        // Normalize only these two reviewed Community catalogs, preserving all other DDL.
        schema = schema.Replace("(ARRAY['create_role'::character varying, 'create_channel'::character varying])::text[]",
            "ARRAY[('create_role'::character varying)::text, ('create_channel'::character varying)::text]", StringComparison.Ordinal);
        schema = schema.Replace("(ARRAY['manage_channels'::character varying, 'manage_invites'::character varying, 'review_join_requests'::character varying, 'manage_join_mode'::character varying, 'manage_channel_access'::character varying])::text[]",
            "ARRAY[('manage_channels'::character varying)::text, ('manage_invites'::character varying)::text, ('review_join_requests'::character varying)::text, ('manage_join_mode'::character varying)::text, ('manage_channel_access'::character varying)::text]", StringComparison.Ordinal);
        return schema;
    }
}
