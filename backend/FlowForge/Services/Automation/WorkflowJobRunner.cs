using FlowForge.Models.Enums;
using FlowForge.Repositories.Interfaces;
using FlowForge.Services.ExecutionEngine;
using Hangfire;

namespace FlowForge.Services.Automation;

public class WorkflowJobRunner : IWorkflowJobRunner
{
    private readonly ITriggerRepository _triggerRepository;
    private readonly IWorkflowRepository _workflowRepository;
    private readonly IWorkflowExecutor _workflowExecutor;
    private readonly IRecurringJobManager _recurringJobManager;
    private readonly ILogger<WorkflowJobRunner> _logger;

    public WorkflowJobRunner(
        ITriggerRepository triggerRepository,
        IWorkflowRepository workflowRepository,
        IWorkflowExecutor workflowExecutor,
        IRecurringJobManager recurringJobManager,
        ILogger<WorkflowJobRunner> logger)
    {
        _triggerRepository = triggerRepository;
        _workflowRepository = workflowRepository;
        _workflowExecutor = workflowExecutor;
        _recurringJobManager = recurringJobManager;
        _logger = logger;
    }

    [AutomaticRetry(Attempts = 0)]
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

        _logger.LogInformation(
            "Starting scheduled execution for workflow {WorkflowId} (trigger {TriggerId}).",
            workflowId,
            triggerId);

        await _workflowExecutor.ExecuteAsync(workflowId, TriggerType.Schedule);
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
        await _workflowExecutor.ExecuteAsync(workflowId, TriggerType.Webhook);
    }
}
