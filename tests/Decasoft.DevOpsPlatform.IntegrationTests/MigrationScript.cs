using System.Text.RegularExpressions;
using Microsoft.Data.SqlClient;

namespace Decasoft.DevOpsPlatform.IntegrationTests;

/// <summary>Applies a generated migration script as a deploy runs it with sqlcmd: batch by batch, with QUOTED_IDENTIFIER off.</summary>
internal static class MigrationScript
{
    public static async Task ApplyWithQuotedIdentifierOffAsync(string connectionString, string script, CancellationToken cancellationToken)
    {
        await using var connection = new SqlConnection(connectionString);
        await connection.OpenAsync(cancellationToken);
        // As sqlcmd runs a script without -I: a write to a table with a filtered index then fails, and a procedure keeps the setting.
        await using (var sqlcmdDefault = new SqlCommand("SET QUOTED_IDENTIFIER OFF;", connection))
        {
            await sqlcmdDefault.ExecuteNonQueryAsync(cancellationToken);
        }

        foreach (var batch in Regex.Split(script, @"^\s*GO\s*$", RegexOptions.Multiline).Where(b => !string.IsNullOrWhiteSpace(b)))
        {
            await using var command = new SqlCommand(batch, connection);
            await command.ExecuteNonQueryAsync(cancellationToken);
        }
    }
}
