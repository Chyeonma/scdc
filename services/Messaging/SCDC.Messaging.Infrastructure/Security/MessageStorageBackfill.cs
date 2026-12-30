using Microsoft.Extensions.Configuration;
using Npgsql;

namespace SCDC.Messaging.Infrastructure.Security;

public static class MessageStorageBackfill
{
    public static async Task<(long Messages, long Edits)> RunAsync(
        IConfiguration configuration, CancellationToken cancellationToken)
    {
        var encryption = new MessageContentEncryption(configuration);
        if (!encryption.Enabled) throw new InvalidOperationException("Configure the message content key before backfilling.");
        var settings = new NpgsqlConnectionStringBuilder(ModuleDatabaseConnection.Get(configuration, "Messaging"))
        {
            IncludeErrorDetail = false,
            LogParameters = false
        };
        await using var connection = new NpgsqlConnection(settings.ConnectionString);
        await connection.OpenAsync(cancellationToken);
        return (
            await EncryptColumn("messages", "content"),
            await EncryptColumn("message_edits", "previous_content"));

        async Task<long> EncryptColumn(string table, string column)
        {
            long total = 0;
            while (true)
            {
                await using var transaction = await connection.BeginTransactionAsync(cancellationToken);
                var rows = new List<(Guid Id, string Encrypted)>();
                await using (var select = new NpgsqlCommand($"""
                    SELECT id, {column}
                    FROM messaging.{table}
                    WHERE {column} IS NOT NULL AND left({column}, length(@prefix)) <> @prefix
                    ORDER BY id LIMIT 250 FOR UPDATE
                    """, connection, transaction))
                {
                    select.Parameters.AddWithValue("prefix", MessageContentEncryption.Prefix);
                    await using var reader = await select.ExecuteReaderAsync(cancellationToken);
                    while (await reader.ReadAsync(cancellationToken))
                        rows.Add((reader.GetGuid(0), encryption.Protect(reader.GetString(1))));
                }

                if (rows.Count == 0) return total;
                foreach (var row in rows)
                {
                    await using var update = new NpgsqlCommand(
                        $"UPDATE messaging.{table} SET {column} = @value WHERE id = @id", connection, transaction);
                    update.Parameters.AddWithValue("value", row.Encrypted);
                    update.Parameters.AddWithValue("id", row.Id);
                    await update.ExecuteNonQueryAsync(cancellationToken);
                }
                await transaction.CommitAsync(cancellationToken);
                total += rows.Count;
            }
        }
    }
}
