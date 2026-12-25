using FlowForge.Models.Enums;

namespace FlowForge.Models.DTOs;

public class ExecutionListItemDto
{
    public int Id { get; set; }
    public int WorkflowId { get; set; }
    public required string WorkflowName { get; set; }
    public TriggerType TriggerType { get; set; }
    public ExecutionStatus Status { get; set; }
    public DateTime StartedAt { get; set; }
    public DateTime? CompletedAt { get; set; }
}

public class PagedResultDto<T>
{
    public required List<T> Items { get; set; }
    public int TotalCount { get; set; }
    public int Page { get; set; }
    public int PageSize { get; set; }
}

public class DashboardSummaryDto
{
    public int TotalWorkflows { get; set; }
    public int ActiveWorkflows { get; set; }
    public int InactiveWorkflows { get; set; }
    public int DraftWorkflows { get; set; }
    public int TotalExecutions { get; set; }
    public int RunningExecutions { get; set; }
    public int SuccessExecutions { get; set; }
    public int FailedExecutions { get; set; }
    public int CancelledExecutions { get; set; }
    public required List<ExecutionListItemDto> RecentExecutions { get; set; }
}
