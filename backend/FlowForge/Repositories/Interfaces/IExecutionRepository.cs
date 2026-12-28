using FlowForge.Models.DTOs;
using FlowForge.Models.Entities;
using FlowForge.Models.Enums;

namespace FlowForge.Repositories.Interfaces;

public interface IExecutionRepository
{
    Task<WorkflowExecution> CreateExecutionAsync(WorkflowExecution execution);
    Task<StepExecutionLog> CreateStepLogAsync(StepExecutionLog log);
    Task SaveChangesAsync();
    Task<WorkflowExecution?> GetExecutionByIdAsync(int id);
    Task<List<WorkflowExecution>> GetExecutionsByWorkflowIdAsync(int workflowId, int page, int pageSize);
    Task<(List<WorkflowExecution> Items, int TotalCount)> GetExecutionsAsync(
        int? userId,
        int? workflowId,
        ExecutionStatus? status,
        DateTime? fromUtc,
        DateTime? toUtc,
        int page,
        int pageSize);
    Task<DashboardSummaryDto> GetDashboardSummaryAsync(int? userId);
    Task<bool> HasRunningExecutionAsync(int workflowId);
    Task<int> MarkStaleRunningExecutionsAsFailedAsync(DateTime startedBeforeUtc, DateTime completedAt, string errorMessage);
    Task<int> DeleteCompletedExecutionsOlderThanAsync(DateTime completedBeforeUtc);
}
