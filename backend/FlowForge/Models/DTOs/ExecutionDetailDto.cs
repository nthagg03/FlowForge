using FlowForge.Models.Enums;

namespace FlowForge.Models.DTOs;

public class ExecutionDetailDto
{
    public int Id { get; set; }
    public int WorkflowId { get; set; }
    public string? WorkflowName { get; set; }
    public TriggerType TriggerType { get; set; }
    public ExecutionStatus Status { get; set; }
    public DateTime StartedAt { get; set; }
    public DateTime? CompletedAt { get; set; }
    public string? FailureReason { get; set; }
    public List<ExecutionSnapshotStepDto>? SnapshotSteps { get; set; }
    public List<StepExecutionLogResponseDto> StepLogs { get; set; } = [];
}

public class ExecutionSnapshotStepDto
{
    public int StepId { get; set; }
    public int Order { get; set; }
    public ActionType ActionType { get; set; }
    public required string ConfigJson { get; set; }
}
