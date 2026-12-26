using FlowForge.Models.DTOs;
using FlowForge.Models.Enums;

namespace FlowForge.Services.Interfaces;

public interface IExecutionService
{
    Task<PagedResultDto<ExecutionListItemDto>> GetExecutionsAsync(
        int? workflowId,
        ExecutionStatus? status,
        DateTime? from,
        DateTime? to,
        int page,
        int pageSize);
    Task<List<ExecutionResponseDto>> GetExecutionsByWorkflowAsync(int workflowId, int page, int pageSize);
    Task<ExecutionDetailDto> GetExecutionByIdAsync(int id);
    Task CancelExecutionAsync(int id);
    Task<DashboardSummaryDto> GetDashboardSummaryAsync();
}
