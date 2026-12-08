using System.Data.Common;
using Microsoft.EntityFrameworkCore.Diagnostics;

namespace Decasoft.DevOpsPlatform.IntegrationTests;

// The write commits and only its answer fails, with a TimeoutException SQL Server's retrying strategy takes as transient.
// A statement outside any transaction commits when it ends, so its answer is lost there instead of at the commit.
internal sealed class LostCommitAnswer : IDbTransactionInterceptor, IDbCommandInterceptor
{
    private const int Disarmed = 0;
    private const int AnyWrite = -1;

    private int _armed;
    private int _lost;

    public int Lost => Volatile.Read(ref _lost);

    public void LoseNextAnswer() => Volatile.Write(ref _armed, AnyWrite);

    /// <summary>Loses only the answer of the next statement of <paramref name="source"/> that commits alone.</summary>
    public void LoseNextAnswer(CommandSource source) => Volatile.Write(ref _armed, Armed(source));

    public Task TransactionCommittedAsync(DbTransaction transaction, TransactionEndEventData eventData, CancellationToken cancellationToken = default) =>
        TakeArmed(source: null) ? throw Lose() : Task.CompletedTask;

    public async ValueTask<DbDataReader> ReaderExecutedAsync(DbCommand command, CommandExecutedEventData eventData, DbDataReader result, CancellationToken cancellationToken = default)
    {
        if (CommitsAlone(command, eventData) && TakeArmed(eventData.CommandSource))
        {
            // Reading to the end completes the statement, and with it the commit.
            await result.DisposeAsync();
            throw Lose();
        }

        return result;
    }

    public ValueTask<int> NonQueryExecutedAsync(DbCommand command, CommandExecutedEventData eventData, int result, CancellationToken cancellationToken = default) =>
        CommitsAlone(command, eventData) && TakeArmed(eventData.CommandSource) ? throw Lose() : ValueTask.FromResult(result);

    // Raw SQL only when asked for by name: a test's own setup statements also run as raw SQL outside a transaction.
    private bool CommitsAlone(DbCommand command, CommandExecutedEventData eventData) =>
        command.Transaction is null
        && (eventData.CommandSource is CommandSource.SaveChanges or CommandSource.ExecuteUpdate or CommandSource.ExecuteDelete
            || (eventData.CommandSource == CommandSource.ExecuteSqlRaw && Volatile.Read(ref _armed) == Armed(CommandSource.ExecuteSqlRaw)));

    private static int Armed(CommandSource source) => (int)source + 1;

    private bool TakeArmed(CommandSource? source)
    {
        var armed = Volatile.Read(ref _armed);
        var matches = armed == AnyWrite || (armed != Disarmed && source is { } from && armed == Armed(from));
        return matches && Interlocked.CompareExchange(ref _armed, Disarmed, armed) == armed;
    }

    private TimeoutException Lose()
    {
        Interlocked.Increment(ref _lost);
        return new TimeoutException("The commit's answer was lost.");
    }
}
