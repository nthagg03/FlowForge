using System.Collections.Concurrent;

namespace FlowForge.Services.ExecutionEngine;

public class ExecutionCancellationRegistry : IExecutionCancellationRegistry
{
    private readonly ConcurrentDictionary<int, CancellationTokenSource> _activeExecutions = new();

    public void Register(int executionId, CancellationTokenSource cts)
    {
        _activeExecutions[executionId] = cts;
    }

    public void Unregister(int executionId)
    {
        _activeExecutions.TryRemove(executionId, out _);
    }

    public bool TryCancel(int executionId)
    {
        if (!_activeExecutions.TryGetValue(executionId, out var cts))
        {
            return false;
        }

        try
        {
            cts.Cancel();
            return true;
        }
        catch (ObjectDisposedException)
        {
            return false;
        }
    }
}
