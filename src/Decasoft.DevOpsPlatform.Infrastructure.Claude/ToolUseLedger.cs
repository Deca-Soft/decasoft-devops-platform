using System.Text.Json.Nodes;

namespace Decasoft.DevOpsPlatform.Infrastructure.Claude;

/// <summary>
/// Matches an MCP tool call to its <c>tool_use</c> id (docs/23 §8.2): an MCP request carries no id, so the call is the first
/// one not yet taken, in message order, with the same tool name and an equal input. Two identical calls take two ids; the
/// tools only read, so either order gives each id the same answer. A call can arrive before its message is whole, so it waits.
/// </summary>
internal sealed class ToolUseLedger
{
    private readonly Lock _lock = new();
    private readonly List<FinishedToolUse> _open = [];
    private TaskCompletionSource _added = new(TaskCreationOptions.RunContinuationsAsynchronously);

    public void Add(IEnumerable<FinishedToolUse> toolUses)
    {
        TaskCompletionSource added;
        lock (_lock)
        {
            _open.AddRange(toolUses);
            added = _added;
            _added = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        }

        added.TrySetResult();
    }

    /// <returns>The id taken; null when no such call arrived within <paramref name="wait"/>.</returns>
    public async Task<string?> TakeAsync(string name, JsonNode? input, TimeSpan wait, TimeProvider time, CancellationToken cancellationToken)
    {
        using var timeout = new CancellationTokenSource(wait, time);
        using var linked = CancellationTokenSource.CreateLinkedTokenSource(timeout.Token, cancellationToken);
        while (true)
        {
            Task added;
            lock (_lock)
            {
                var match = _open.FindIndex(use => use.Name == name && JsonNode.DeepEquals(use.Input, input ?? new JsonObject()));
                if (match >= 0)
                {
                    var id = _open[match].Id;
                    _open.RemoveAt(match);
                    return id;
                }

                added = _added.Task;
            }

            try
            {
                await added.WaitAsync(linked.Token).ConfigureAwait(false);
            }
            catch (OperationCanceledException) when (timeout.IsCancellationRequested && !cancellationToken.IsCancellationRequested)
            {
                return null;
            }
        }
    }
}
