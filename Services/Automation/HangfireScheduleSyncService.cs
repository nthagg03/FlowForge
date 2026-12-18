using System.Text.Json;
using FlowForge.Models.Entities;
using FlowForge.Models.Enums;
using Hangfire;
using Hangfire.Storage;

namespace FlowForge.Services.Automation;

public class HangfireScheduleSyncService : IScheduleSyncService
{
    private const string RecurringJobPrefix = "schedule-trigger-";

    private readonly IRecurringJobManager _recurringJobManager;
    private readonly JobStorage _jobStorage;
    private readonly ILogger<HangfireScheduleSyncService> _logger;

    public HangfireScheduleSyncService(
        IRecurringJobManager recurringJobManager,
        JobStorage jobStorage,
        ILogger<HangfireScheduleSyncService> logger)
    {
        _recurringJobManager = recurringJobManager;
        _jobStorage = jobStorage;
        _logger = logger;
    }

    public static string GetRecurringJobId(int triggerId) => $"{RecurringJobPrefix}{triggerId}";

    public void SyncTrigger(Trigger trigger, WorkflowStatus workflowStatus)
    {
        var jobId = GetRecurringJobId(trigger.Id);

        if (workflowStatus != WorkflowStatus.Active || trigger.TriggerType != TriggerType.Schedule)
        {
            _recurringJobManager.RemoveIfExists(jobId);
            return;
        }

        if (!TryExtractCron(trigger.ConfigJson, out var cron))
        {
            _logger.LogWarning(
                "Could not extract valid cron expression for trigger {TriggerId}; removing recurring job.",
                trigger.Id);
            _recurringJobManager.RemoveIfExists(jobId);
            return;
        }

        var workflowId = trigger.WorkflowId;
        var triggerId = trigger.Id;

        try
        {
            _recurringJobManager.AddOrUpdate<IWorkflowJobRunner>(
                jobId,
                runner => runner.RunScheduledWorkflowAsync(workflowId, triggerId),
                cron,
                new RecurringJobOptions
                {
                    TimeZone = TimeZoneInfo.Utc
                });

            _logger.LogInformation(
                "Synchronized Hangfire recurring job {JobId} for workflow {WorkflowId} with cron '{Cron}'.",
                jobId,
                workflowId,
                cron);
        }
        catch (FormatException)
        {
            _logger.LogWarning(
                "Invalid cron expression '{Cron}' for trigger {TriggerId}; removing recurring job.",
                cron,
                triggerId);
            _recurringJobManager.RemoveIfExists(jobId);
        }
    }

    public void RemoveTrigger(int triggerId)
    {
        _recurringJobManager.RemoveIfExists(GetRecurringJobId(triggerId));
    }

    public void SyncWorkflowTriggers(WorkflowStatus workflowStatus, IEnumerable<Trigger> triggers)
    {
        foreach (var trigger in triggers)
        {
            SyncTrigger(trigger, workflowStatus);
        }
    }

    public void RemoveTriggers(IEnumerable<int> triggerIds)
    {
        foreach (var triggerId in triggerIds)
        {
            RemoveTrigger(triggerId);
        }
    }

    public void ReconcileActiveScheduleTriggers(IEnumerable<Trigger> activeScheduleTriggers)
    {
        var activeJobIds = new HashSet<string>(StringComparer.Ordinal);

        foreach (var trigger in activeScheduleTriggers)
        {
            SyncTrigger(trigger, WorkflowStatus.Active);
            activeJobIds.Add(GetRecurringJobId(trigger.Id));
        }

        using var connection = _jobStorage.GetConnection();
        var existingJobs = connection.GetRecurringJobs();
        foreach (var job in existingJobs)
        {
            if (job.Id.StartsWith(RecurringJobPrefix, StringComparison.Ordinal) &&
                !activeJobIds.Contains(job.Id))
            {
                _recurringJobManager.RemoveIfExists(job.Id);
                _logger.LogInformation("Removed orphaned Hangfire recurring job {JobId}.", job.Id);
            }
        }
    }

    private static bool TryExtractCron(string configJson, out string cron)
    {
        cron = string.Empty;
        try
        {
            using var document = JsonDocument.Parse(configJson);
            if (document.RootElement.ValueKind != JsonValueKind.Object)
            {
                return false;
            }

            foreach (var property in document.RootElement.EnumerateObject())
            {
                if (string.Equals(property.Name, "cron", StringComparison.OrdinalIgnoreCase) &&
                    property.Value.ValueKind == JsonValueKind.String)
                {
                    var value = property.Value.GetString();
                    if (!string.IsNullOrWhiteSpace(value))
                    {
                        cron = value.Trim();
                        return true;
                    }
                }
            }

            return false;
        }
        catch (JsonException)
        {
            return false;
        }
    }
}
