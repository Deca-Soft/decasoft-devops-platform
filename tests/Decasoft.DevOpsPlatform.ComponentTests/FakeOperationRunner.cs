using System.Collections.Concurrent;
using Decasoft.DevOpsPlatform.Application.Operations;

namespace Decasoft.DevOpsPlatform.ComponentTests;

/// <summary>
/// Answers a page's operations by service and result type, without building the service: what the page does with an answer
/// is under test here, and the real services behind the runner are WebTests' and UnitTests' to cover.
/// </summary>
internal sealed class FakeOperationRunner : IOperationRunner
{
    private readonly ConcurrentDictionary<(Type Service, Type Result), Func<Task<object?>>> answers = [];
    private readonly ConcurrentQueue<(Type Service, Type Result)> calls = [];

    public int CommandsRunOn<TService>() => calls.Count(call => call == (typeof(TService), typeof(void)));

    public void Answer<TService, TResult>(TResult result) =>
        answers[(typeof(TService), typeof(TResult))] = () => Task.FromResult<object?>(result);

    public void AnswerWith<TService, TResult>(Func<Task<TResult>> answer) =>
        answers[(typeof(TService), typeof(TResult))] = async () => await answer();

    public void Fail<TService, TResult>(Exception error) =>
        answers[(typeof(TService), typeof(TResult))] = () => Task.FromException<object?>(error);

    public void Complete<TService>() =>
        answers[(typeof(TService), typeof(void))] = () => Task.FromResult<object?>(null);

    public async Task<TResult> RunAsync<TService, TResult>(Func<TService, CancellationToken, Task<TResult>> operation, CancellationToken cancellationToken)
        where TService : notnull =>
        (TResult)(await AnswerFor<TService>(typeof(TResult)))!;

    public Task RunAsync<TService>(Func<TService, CancellationToken, Task> operation, CancellationToken cancellationToken)
        where TService : notnull =>
        AnswerFor<TService>(typeof(void));

    private Task<object?> AnswerFor<TService>(Type result)
    {
        calls.Enqueue((typeof(TService), result));
        return answers.TryGetValue((typeof(TService), result), out var answer)
            ? answer()
            : throw new InvalidOperationException($"The test gave no answer for {typeof(TService).Name} returning {result.Name}.");
    }
}
