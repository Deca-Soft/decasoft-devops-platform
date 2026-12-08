using System.Text.RegularExpressions;
using Microsoft.Data.SqlClient;

namespace Decasoft.DevOpsPlatform.IntegrationTests;

/// <summary>Runs a generated migration script as sqlcmd would: batch by batch, each migration compiled whole (DOP-150).</summary>
internal static partial class MigrationScript
{
    public static async Task RunAsSqlcmdAsync(string connectionString, string script, CancellationToken cancellationToken)
    {
        await using var connection = new SqlConnection(connectionString);
        await connection.OpenAsync(cancellationToken);

        // sqlcmd without -I; SqlClient alone would hide a statement that needs it on.
        await using (var sqlcmdDefault = new SqlCommand("SET QUOTED_IDENTIFIER OFF;", connection))
        {
            await sqlcmdDefault.ExecuteNonQueryAsync(cancellationToken);
        }

        foreach (var batch in GoLine().Split(script).Where(b => !string.IsNullOrWhiteSpace(b)))
        {
            await using var command = new SqlCommand(batch, connection);
            await command.ExecuteNonQueryAsync(cancellationToken);
        }
    }

    [GeneratedRegex(@"^\s*GO\s*$", RegexOptions.Multiline)]
    private static partial Regex GoLine();
}
