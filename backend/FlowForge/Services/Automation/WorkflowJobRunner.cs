using FlowForge.Exceptions;
using FlowForge.Models.Enums;
using FlowForge.Repositories.Interfaces;
using FlowForge.Services.ExecutionEngine;
using Hangfire;

namespace FlowForge.Services.Automation;

public class WorkflowJobRunner : IWorkflowJobRunner
{
    private readonly ITriggerRepository _triggerRepository;
    private readonly IWorkflowRepository _workflowRepository;
    private readonly IExecutionRepository _executionRepository;
    private readonly IWorkflowExecutor _workflowExecutor;
    private readonly IRecurringJobManager _recurringJobManager;
    private readonly IConfiguration _configuration;
    private readonly TimeProvider _timeProvider;
    private readonly ILogger<WorkflowJobRunner> _logger;

    public WorkflowJobRunner(
        ITriggerRepository triggerRepository,
        IWorkflowRepository workflowRepository,
        IExecutionRepository executionRepository,
        IWorkflowExecutor workflowExecutor,
        IRecurringJobManager recurringJobManager,
        IConfiguration configuration,
        TimeProvider timeProvider,
        ILogger<WorkflowJobRunner> logger)
    {
        _triggerRepository = triggerRepository;
        _workflowRepository = workflowRepository;
        _executionRepository = executionRepository;
        _workflowExecutor = workflowExecutor;
        _recurringJobManager = recurringJobManager;
        _configuration = configuration;
        _timeProvider = timeProvider;
        _logger = logger;
    }

    [AutomaticRetry(Attempts = 0)]
    [DisableConcurrentExecution(timeoutInSeconds: 5)]
    public async Task RunScheduledWorkflowAsync(int workflowId, int triggerId)
    {
        var trigger = await _triggerRepository.GetTriggerWithWorkflowByIdAsync(triggerId);
        if (trigger is null ||
            trigger.WorkflowId != workflowId ||
            trigger.TriggerType != TriggerType.Schedule ||
            trigger.Workflow.Status != WorkflowStatus.Active)
        {
            _logger.LogInformation(
                "Skipping scheduled run for workflow {WorkflowId} trigger {TriggerId}: trigger is missing or workflow is no longer Active.",
                workflowId,
                triggerId);
            _recurringJobManager.RemoveIfExists(HangfireScheduleSyncService.GetRecurringJobId(triggerId));
            return;
        }

        if (trigger.Workflow.Steps.Count == 0)
        {
            _logger.LogWarning(
                "Skipping scheduled run for workflow {WorkflowId} trigger {TriggerId}: workflow has no steps.",
                workflowId,
                triggerId);
            return;
        }

        if (await _executionRepository.HasRunningExecutionAsync(workflowId))
        {
            _logger.LogWarning(
                "Skipping scheduled run for workflow {WorkflowId} trigger {TriggerId}: an execution is already Running.",
                workflowId,
                triggerId);
            return;
        }

        _logger.LogInformation(
            "Starting scheduled execution for workflow {WorkflowId} (trigger {TriggerId}).",
            workflowId,
            triggerId);

        try
        {
            await _workflowExecutor.ExecuteAsync(workflowId, TriggerType.Schedule);
        }
        catch (ExecutionAlreadyRunningException)
        {
            _logger.LogWarning(
                "Skipped concurrent scheduled execution for workflow {WorkflowId} (trigger {TriggerId}): an execution is already Running.",
                workflowId,
                triggerId);
        }
    }

    [AutomaticRetry(Attempts = 0)]
    public async Task RunWebhookWorkflowAsync(int workflowId)
    {
        var workflow = await _workflowRepository.GetWorkflowWithStepsAsync(workflowId);
        if (workflow is null || workflow.Status != WorkflowStatus.Active || workflow.Steps.Count == 0)
        {
            _logger.LogInformation(
                "Skipping webhook run for workflow {WorkflowId}: workflow is missing, not Active, or has no steps.",
                workflowId);
            return;
        }

        _logger.LogInformation("Starting webhook execution for workflow {WorkflowId}.", workflowId);
        try
        {
            await _workflowExecutor.ExecuteAsync(workflowId, TriggerType.Webhook);
        }
        catch (ExecutionAlreadyRunningException)
        {
            _logger.LogWarning(
                "Skipped concurrent webhook execution for workflow {WorkflowId}: an execution is already Running.",
                workflowId);
        }
    }

    [AutomaticRetry(Attempts = 0)]
    public async Task PruneOldExecutionsAsync()
    {
        var retentionDays = _configuration.GetValue("Retention:ExecutionLogDays", 30);
        if (retentionDays <= 0)
        {
            return;
        }

        var cutoff = _timeProvider.GetUtcNow().UtcDateTime.AddDays(-retentionDays);
        var prunedCount = await _executionRepository.DeleteCompletedExecutionsOlderThanAsync(cutoff);
        if (prunedCount > 0)
        {
            _logger.LogInformation(
                "Daily retention pruned {Count} completed workflow execution(s) older than {RetentionDays} day(s).",
                prunedCount,
                retentionDays);
        }
    }
}
