using System.Data.Common;
using Microsoft.EntityFrameworkCore.Diagnostics;

namespace Decasoft.DevOpsPlatform.IntegrationTests;

// The write reached the database and only its answer fails: SQL Server's retrying execution strategy takes a
// TimeoutException as transient and runs the operation (or a lone SaveChanges) again, as after a dropped connection.
// A write outside any transaction commits when its statement ends, so its answer is lost there instead.
internal sealed class LostCommitAnswer : IDbTransactionInterceptor, IDbCommandInterceptor
{
    private int _armed;
    private int _lost;

    public int Lost => Volatile.Read(ref _lost);

    public void LoseNextAnswer() => Volatile.Write(ref _armed, 1);

    public Task TransactionCommittedAsync(DbTransaction transaction, TransactionEndEventData eventData, CancellationToken cancellationToken = default) =>
        TakeArmed() ? throw Lose() : Task.CompletedTask;

    public async ValueTask<DbDataReader> ReaderExecutedAsync(DbCommand command, CommandExecutedEventData eventData, DbDataReader result, CancellationToken cancellationToken = default)
    {
        if (CommitsAlone(command, eventData) && TakeArmed())
        {
            // Reading to the end completes the statement, and with it the commit.
            await result.DisposeAsync();
            throw Lose();
        }

        return result;
    }

    public ValueTask<int> NonQueryExecutedAsync(DbCommand command, CommandExecutedEventData eventData, int result, CancellationToken cancellationToken = default) =>
        CommitsAlone(command, eventData) && TakeArmed() ? throw Lose() : ValueTask.FromResult(result);

    private static bool CommitsAlone(DbCommand command, CommandExecutedEventData eventData) =>
        command.Transaction is null && eventData.CommandSource is CommandSource.SaveChanges or CommandSource.ExecuteUpdate or CommandSource.ExecuteDelete;

    private bool TakeArmed() => Interlocked.Exchange(ref _armed, 0) == 1;

    private TimeoutException Lose()
    {
        Interlocked.Increment(ref _lost);
        return new TimeoutException("The commit's answer was lost.");
    }
}
