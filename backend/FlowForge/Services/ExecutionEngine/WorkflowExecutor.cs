using System.Security.Cryptography;
using System.Text.Json;
using FlowForge.Exceptions;
using FlowForge.Models.Entities;
using FlowForge.Models.Enums;
using FlowForge.Repositories.Interfaces;
using FlowForge.Services.Security;
using Microsoft.EntityFrameworkCore;

namespace FlowForge.Services.ExecutionEngine;

public class WorkflowExecutor : IWorkflowExecutor
{
    // Maximum total time budget for one workflow run (guards against handler hangs).
    private const int ExecutionTimeoutSeconds = 60;

    // Maximum length of step output stored to the database (matches DB column constraint).
    private const int MaxOutputLength = 2000;
    private const int MaxOutputJsonLength = 4000;
    private const int MaxErrorMessageLength = 4000;

    // Delay between retry attempts in milliseconds.
    private static readonly int[] RetryDelaysMs = [1000, 2000];

    private readonly IWorkflowRepository _workflowRepository;
    private readonly IExecutionRepository _executionRepository;
    private readonly IActionHandlerResolver _handlerResolver;
    private readonly IConfigProtectionService _configProtection;
    private readonly IExecutionCancellationRegistry _cancellationRegistry;
    private readonly IHostApplicationLifetime _hostApplicationLifetime;
    private readonly ILogger<WorkflowExecutor> _logger;
    private readonly TimeProvider _timeProvider;

    public WorkflowExecutor(
        IWorkflowRepository workflowRepository,
        IExecutionRepository executionRepository,
        IActionHandlerResolver handlerResolver,
        IConfigProtectionService configProtection,
        IExecutionCancellationRegistry cancellationRegistry,
        IHostApplicationLifetime hostApplicationLifetime,
        ILogger<WorkflowExecutor> logger,
        TimeProvider timeProvider)
    {
        _workflowRepository = workflowRepository;
        _executionRepository = executionRepository;
        _handlerResolver = handlerResolver;
        _configProtection = configProtection;
        _cancellationRegistry = cancellationRegistry;
        _hostApplicationLifetime = hostApplicationLifetime;
        _logger = logger;
        _timeProvider = timeProvider;
    }

    public async Task<WorkflowExecution> ExecuteAsync(int workflowId, TriggerType triggerType)
    {
        // --- Pre-flight checks --------------------------------------------------
        var workflow = await _workflowRepository.GetWorkflowWithStepsAsync(workflowId)
            ?? throw new NotFoundException($"Workflow {workflowId} not found.");

        if (workflow.Status != WorkflowStatus.Active)
        {
            throw new ConflictException(
                $"Workflow '{workflow.Name}' is not Active (current status: {workflow.Status}).");
        }

        var snapshotSteps = workflow.Steps
            .OrderBy(s => s.Order)
            .Select(s => new ExecutionStepSnapshot(s.Id, s.Order, s.ActionType, s.ConfigJson))
            .ToList();

        if (snapshotSteps.Count == 0)
        {
            throw new BadRequestException(
                $"Workflow '{workflow.Name}' has no steps to execute.");
        }

        // Encrypt the serialized snapshot so no plaintext step secrets ever sit in WorkflowExecutions.
        var encryptedSnapshot = _configProtection.Protect(JsonSerializer.Serialize(snapshotSteps));

        // --- Create execution record (guarded by filtered unique index for Active Running) ---
        var execution = new WorkflowExecution(workflowId, triggerType)
        {
            WorkflowNameSnapshot = workflow.Name,
            StepsSnapshotJson = encryptedSnapshot
        };
        execution = await _executionRepository.CreateExecutionAsync(execution);

        using var logScope = _logger.BeginScope(new Dictionary<string, object>
        {
            ["ExecutionId"] = execution.Id,
            ["WorkflowId"] = workflowId,
            ["TriggerType"] = triggerType.ToString()
        });
        _logger.LogInformation(
            "Started workflow execution {ExecutionId} for workflow {WorkflowId} ({TriggerType}, {StepCount} step(s)).",
            execution.Id,
            workflowId,
            triggerType,
            snapshotSteps.Count);

        var appStoppingToken = _hostApplicationLifetime.ApplicationStopping;
        using var timeoutCts = new CancellationTokenSource(TimeSpan.FromSeconds(ExecutionTimeoutSeconds));
        using var userCancelCts = new CancellationTokenSource();
        using var linkedCts = CancellationTokenSource.CreateLinkedTokenSource(
            timeoutCts.Token,
            userCancelCts.Token,
            appStoppingToken);
        var ct = linkedCts.Token;

        _cancellationRegistry.Register(execution.Id, userCancelCts);

        var context = new WorkflowExecutionContext();
        var overallSuccess = false;
        var stoppedEarly = false;
        string? failureReason = null;

        try
        {
            for (var index = 0; index < snapshotSteps.Count; index++)
            {
                var step = snapshotSteps[index];
                var stepNumber = index + 1;

                if (userCancelCts.IsCancellationRequested || appStoppingToken.IsCancellationRequested || timeoutCts.IsCancellationRequested)
                {
                    stoppedEarly = true;
                    break;
                }

                StepExecutionLog stepLog;
                try
                {
                    stepLog = await _executionRepository.CreateStepLogAsync(
                        new StepExecutionLog(execution.Id, step.StepId, step.Order, step.ActionType));
                }
                catch (DbUpdateException ex)
                {
                    _logger.LogWarning(
                        ex,
                        "Stopped execution {ExecutionId}: workflow or step {StepId} was modified/deleted mid-run.",
                        execution.Id,
                        step.StepId);
                    stoppedEarly = true;
                    failureReason = "Workflow or step was deleted during execution.";
                    break;
                }

                var stepSuccess = await ExecuteStepAsync(
                    step,
                    stepNumber,
                    stepLog,
                    context,
                    ct,
                    userCancelCts.Token,
                    appStoppingToken);

                if (!stepSuccess)
                {
                    stoppedEarly = true;
                    failureReason = "Step execution failed.";
                    break; // stop; remaining steps are not run and have no log
                }
            }

            overallSuccess = !stoppedEarly &&
                !userCancelCts.IsCancellationRequested &&
                !appStoppingToken.IsCancellationRequested &&
                !timeoutCts.IsCancellationRequested;
        }
        finally
        {
            _cancellationRegistry.Unregister(execution.Id);

            if (userCancelCts.IsCancellationRequested)
            {
                execution.Status = ExecutionStatus.Cancelled;
                execution.FailureReason = "Cancelled by user.";
            }
            else if (appStoppingToken.IsCancellationRequested)
            {
                execution.Status = ExecutionStatus.Failed;
                execution.FailureReason = "Execution interrupted by application shutdown.";
            }
            else if (timeoutCts.IsCancellationRequested && !overallSuccess)
            {
                execution.Status = ExecutionStatus.Failed;
                execution.FailureReason = "Execution timed out.";
            }
            else if (overallSuccess)
            {
                execution.Status = ExecutionStatus.Success;
                execution.FailureReason = null;
            }
            else
            {
                execution.Status = ExecutionStatus.Failed;
                execution.FailureReason = failureReason ?? "Step execution failed.";
            }

            execution.CompletedAt = _timeProvider.GetUtcNow().UtcDateTime;
            await SafeSaveAsync(execution);
            _logger.LogInformation(
                "Finalized workflow execution {ExecutionId} with status {Status} (Reason: {FailureReason}).",
                execution.Id,
                execution.Status,
                execution.FailureReason ?? "None");
        }

        return execution;
    }

    // -------------------------------------------------------------------------

    /// <summary>Returns true if the step succeeded; false if it failed or was cancelled.</summary>
    private async Task<bool> ExecuteStepAsync(
        ExecutionStepSnapshot step,
        int stepNumber,
        StepExecutionLog log,
        WorkflowExecutionContext context,
        CancellationToken ct,
        CancellationToken userCancelToken,
        CancellationToken appStoppingToken)
    {
        const int maxAttempts = 3;
        ActionExecutionResult? lastResult = null;
        var cancelledByUser = false;

        for (var attempt = 1; attempt <= maxAttempts; attempt++)
        {
            log.AttemptCount = attempt;

            try
            {
                IActionHandler handler;
                try
                {
                    handler = _handlerResolver.GetHandler(step.ActionType);
                }
                catch (NotSupportedException ex)
                {
                    lastResult = ActionExecutionResult.Failed(ex.Message, isRetryable: false);
                    break;
                }

                string decryptedConfig;
                try
                {
                    decryptedConfig = _configProtection.Unprotect(step.ConfigJson);
                }
                catch (CryptographicException)
                {
                    lastResult = ActionExecutionResult.Failed("Step configuration could not be decrypted.", isRetryable: false);
                    break;
                }

                if (!ExecutionExpressionResolver.TryResolveStepConfig(
                    step.ActionType,
                    decryptedConfig,
                    stepNumber,
                    context,
                    out var resolvedConfig,
                    out var expressionError))
                {
                    lastResult = ActionExecutionResult.Failed(expressionError, isRetryable: false);
                    break;
                }

                lastResult = await handler.ExecuteAsync(resolvedConfig, ct);
            }
            catch (OperationCanceledException)
            {
                cancelledByUser = userCancelToken.IsCancellationRequested;
                var message = cancelledByUser
                    ? "Step execution was cancelled."
                    : appStoppingToken.IsCancellationRequested
                        ? "Step execution interrupted by application shutdown."
                        : "Step execution timed out.";
                lastResult = ActionExecutionResult.Failed(message, isRetryable: false);
                break;
            }
            catch (Exception ex)
            {
                lastResult = ActionExecutionResult.Failed(
                    $"Unhandled exception in handler: {ex.GetType().Name}: {ex.Message}",
                    isRetryable: false);
                break;
            }

            if (lastResult.Success || !lastResult.IsRetryable || attempt == maxAttempts)
            {
                break;
            }

            var delayIndex = attempt - 1;
            _logger.LogWarning(
                "Retrying step {StepId} ({ActionType}) after attempt {Attempt} failed with retryable error.",
                step.StepId,
                step.ActionType,
                attempt);
            if (delayIndex < RetryDelaysMs.Length)
            {
                try
                {
                    await Task.Delay(RetryDelaysMs[delayIndex], ct);
                }
                catch (OperationCanceledException)
                {
                    cancelledByUser = userCancelToken.IsCancellationRequested;
                    var message = cancelledByUser
                        ? "Step execution was cancelled."
                        : appStoppingToken.IsCancellationRequested
                            ? "Step execution interrupted by application shutdown."
                            : "Step execution timed out.";
                    lastResult = ActionExecutionResult.Failed(message, isRetryable: false);
                    break;
                }
            }
        }

        if (lastResult is { Success: true })
        {
            log.Status = ExecutionStatus.Success;
            log.Output = Truncate(lastResult.Output, MaxOutputLength);
            log.OutputJson = BoundOutputJson(lastResult.OutputJson);
            context.RecordStepOutput(stepNumber, log.OutputJson);
        }
        else if (cancelledByUser || userCancelToken.IsCancellationRequested)
        {
            log.Status = ExecutionStatus.Cancelled;
            log.ErrorMessage = Truncate(lastResult?.ErrorMessage ?? "Step execution was cancelled.", MaxErrorMessageLength);
        }
        else
        {
            log.Status = ExecutionStatus.Failed;
            log.Output = Truncate(lastResult?.Output, MaxOutputLength);
            log.OutputJson = BoundOutputJson(lastResult?.OutputJson);
            log.ErrorMessage = Truncate(lastResult?.ErrorMessage, MaxErrorMessageLength);
        }

        log.CompletedAt = _timeProvider.GetUtcNow().UtcDateTime;
        await SafeSaveAsync(log);

        if (log.Status == ExecutionStatus.Success)
        {
            _logger.LogInformation(
                "Step {StepId} ({ActionType}) succeeded in {AttemptCount} attempt(s).",
                step.StepId,
                step.ActionType,
                log.AttemptCount);
        }
        else
        {
            _logger.LogWarning(
                "Step {StepId} ({ActionType}) finished with status {Status} after {AttemptCount} attempt(s).",
                step.StepId,
                step.ActionType,
                log.Status,
                log.AttemptCount);
        }

        return log.Status == ExecutionStatus.Success;
    }

    // -------------------------------------------------------------------------

    private static string? Truncate(string? value, int maxLength) =>
        value is null || value.Length <= maxLength
            ? value
            : value[..maxLength];

    private static string? BoundOutputJson(string? outputJson)
    {
        if (string.IsNullOrWhiteSpace(outputJson))
        {
            return null;
        }

        if (outputJson.Length <= MaxOutputJsonLength)
        {
            return outputJson;
        }

        return JsonSerializer.Serialize(new { truncated = true });
    }

    private async Task SafeSaveAsync(object context)
    {
        try
        {
            await _executionRepository.SaveChangesAsync();
        }
        catch (Exception ex)
        {
            _logger.LogError(ex, "Failed to persist execution state for {Context}", context.GetType().Name);
        }
    }
}
