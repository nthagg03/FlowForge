using Hangfire;

namespace FlowForge.Services.Automation;

public interface IWorkflowJobRunner
{
    [AutomaticRetry(Attempts = 0)]
    Task RunScheduledWorkflowAsync(int workflowId, int triggerId);

    [AutomaticRetry(Attempts = 0)]
    Task RunWebhookWorkflowAsync(int workflowId);

    [AutomaticRetry(Attempts = 0)]
    Task PruneOldExecutionsAsync();
}
