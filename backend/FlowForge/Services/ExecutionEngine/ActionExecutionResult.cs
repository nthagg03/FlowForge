namespace FlowForge.Services.ExecutionEngine;

public class ActionExecutionResult
{
    public bool Success { get; }
    public string? Output { get; }
    public string? OutputJson { get; }
    public string? ErrorMessage { get; }
    public bool IsRetryable { get; }

    private ActionExecutionResult(bool success, string? output, string? outputJson, string? errorMessage, bool isRetryable)
    {
        Success = success;
        Output = output;
        OutputJson = outputJson;
        ErrorMessage = errorMessage;
        IsRetryable = isRetryable;
    }

    public static ActionExecutionResult Succeeded(string? output = null, string? outputJson = null)
    {
        return new ActionExecutionResult(true, output, outputJson, null, false);
    }

    public static ActionExecutionResult Failed(
        string errorMessage,
        bool isRetryable = false,
        string? output = null,
        string? outputJson = null)
    {
        return new ActionExecutionResult(false, output, outputJson, errorMessage, isRetryable);
    }
}
