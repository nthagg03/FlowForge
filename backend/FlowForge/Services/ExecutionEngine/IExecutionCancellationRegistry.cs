namespace FlowForge.Services.ExecutionEngine;

public interface IExecutionCancellationRegistry
{
    void Register(int executionId, CancellationTokenSource cts);
    void Unregister(int executionId);
    bool TryCancel(int executionId);
}
