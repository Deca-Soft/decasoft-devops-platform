using System.Collections.Concurrent;
using System.Reflection;
using System.Runtime.CompilerServices;
using Decasoft.DevOpsPlatform.Application.Operations;

namespace Decasoft.DevOpsPlatform.ComponentTests;

// Two reads with the same service and result type (the rows count with and without hidden rows) get the same answer.
internal sealed class FakeOperationRunner : IOperationRunner
{
    private readonly ConcurrentDictionary<(Type Service, Type Result), Func<Task<object?>>> answers = [];
    private readonly ConcurrentQueue<RunnerCall> calls = [];
    private readonly ConcurrentQueue<RunnerCall> unanswered = [];

    public IReadOnlyList<RunnerCall> Unanswered => [.. unanswered];

    public bool WasCalled<TService, TResult>() => calls.Any(call => call.Is<TService>(typeof(TResult)));

    public IReadOnlyList<RunnerCall> CommandsRunOn<TService>() => [.. calls.Where(call => call.Is<TService>(typeof(void)))];

    public IReadOnlyList<RunnerCall> CallsTo<TService, TResult>() => [.. calls.Where(call => call.Is<TService>(typeof(TResult)))];

    public void Answer<TService, TResult>(TResult result) =>
        answers[(typeof(TService), typeof(TResult))] = () => Task.FromResult<object?>(result);

    public void AnswerWith<TService, TResult>(Func<Task<TResult>> answer) =>
        answers[(typeof(TService), typeof(TResult))] = async () => await answer();

    public void Fail<TService, TResult>(Exception error) =>
        answers[(typeof(TService), typeof(TResult))] = () => Task.FromException<object?>(error);

    public void Complete<TService>() =>
        answers[(typeof(TService), typeof(void))] = () => Task.FromResult<object?>(null);

    public void FailCommand<TService>(Exception error) =>
        answers[(typeof(TService), typeof(void))] = () => Task.FromException<object?>(error);

    public async Task<TResult> RunAsync<TService, TResult>(Func<TService, CancellationToken, Task<TResult>> operation, CancellationToken cancellationToken)
        where TService : notnull =>
        (TResult)(await AnswerAsync(typeof(TService), typeof(TResult), operation, cancellationToken))!;

    public Task RunAsync<TService>(Func<TService, CancellationToken, Task> operation, CancellationToken cancellationToken)
        where TService : notnull =>
        AnswerAsync(typeof(TService), typeof(void), operation, cancellationToken);

    private async Task<object?> AnswerAsync(Type service, Type result, Delegate operation, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(operation);
        cancellationToken.ThrowIfCancellationRequested();
        var call = new RunnerCall(service, result, CapturedBy(operation.Target));
        calls.Enqueue(call);
        if (!answers.TryGetValue((service, result), out var answer))
        {
            unanswered.Enqueue(call);
            throw new InvalidOperationException($"The test gave no answer for {service.Name} returning {result.Name}.");
        }

        return await answer().WaitAsync(cancellationToken);
    }

    // The service is never built, so the command a page runs is visible only as a value its lambda captured.
    private static IReadOnlyList<object?> CapturedBy(object? closure) =>
        closure is null || !closure.GetType().IsDefined(typeof(CompilerGeneratedAttribute))
            ? []
            : [.. closure.GetType().GetFields(BindingFlags.Instance | BindingFlags.Public | BindingFlags.NonPublic)
                .Select(field => field.GetValue(closure))
                .SelectMany(value => value is not null && value.GetType().IsDefined(typeof(CompilerGeneratedAttribute)) ? CapturedBy(value) : [value])];
}

internal sealed record RunnerCall(Type Service, Type Result, IReadOnlyList<object?> Captured)
{
    public bool Is<TService>(Type result) => Service == typeof(TService) && Result == result;
}
