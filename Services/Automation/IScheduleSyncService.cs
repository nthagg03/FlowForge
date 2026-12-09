using FlowForge.Models.Entities;
using FlowForge.Models.Enums;

namespace FlowForge.Services.Automation;

public interface IScheduleSyncService
{
    void SyncTrigger(Trigger trigger, WorkflowStatus workflowStatus);
    void RemoveTrigger(int triggerId);
    void SyncWorkflowTriggers(WorkflowStatus workflowStatus, IEnumerable<Trigger> triggers);
    void RemoveTriggers(IEnumerable<int> triggerIds);
    void ReconcileActiveScheduleTriggers(IEnumerable<Trigger> activeScheduleTriggers);
}
