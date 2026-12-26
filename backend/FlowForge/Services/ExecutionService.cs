using FlowForge.Exceptions;
using FlowForge.Models.DTOs;
using FlowForge.Models.Enums;
using FlowForge.Repositories.Interfaces;
using FlowForge.Services.Auth;
using FlowForge.Services.ExecutionEngine;
using FlowForge.Services.Interfaces;

namespace FlowForge.Services;

public class ExecutionService : IExecutionService
{
    private const int MaxPageSize = 100, MaxPage = 10000;

    private readonly IExecutionRepository _executionRepository;
    private readonly IWorkflowService _workflowService;
    private readonly ICurrentUserService _currentUserService;
    private readonly IExecutionCancellationRegistry _cancellationRegistry;

    public ExecutionService(
        IExecutionRepository executionRepository,
        IWorkflowService workflowService,
        ICurrentUserService currentUserService,
        IExecutionCancellationRegistry cancellationRegistry)
    {
        _executionRepository = executionRepository;
        _workflowService = workflowService;
        _currentUserService = currentUserService;
        _cancellationRegistry = cancellationRegistry;
    }

    public async Task<PagedResultDto<ExecutionListItemDto>> GetExecutionsAsync(
        int? workflowId,
        ExecutionStatus? status,
        DateTime? from,
        DateTime? to,
        int page,
        int pageSize)
    {
        if (status.HasValue && !Enum.IsDefined(status.Value))
        {
            throw new BadRequestException("Execution status is not supported.");
        }

        if (workflowId.HasValue)
        {
            var workflow = await _workflowService.GetWorkflowByIdAsync(workflowId.Value);
            if (workflow is null)
            {
                throw new NotFoundException($"Workflow {workflowId.Value} not found.");
            }
        }

        pageSize = Math.Clamp(pageSize, 1, MaxPageSize);
        page = Math.Clamp(page, 1, MaxPage);

        var userId = _currentUserService.IsAdmin ? (int?)null : _currentUserService.UserId;
        var (items, totalCount) = await _executionRepository.GetExecutionsAsync(
            userId, workflowId, status, from, to, page, pageSize);

        return new PagedResultDto<ExecutionListItemDto>
        {
            Items = items.Select(e => new ExecutionListItemDto
            {
                Id = e.Id,
                WorkflowId = e.WorkflowId,
                WorkflowName = e.Workflow.Name,
                TriggerType = e.TriggerType,
                Status = e.Status,
                StartedAt = e.StartedAt,
                CompletedAt = e.CompletedAt
            }).ToList(),
            TotalCount = totalCount,
            Page = page,
            PageSize = pageSize
        };
    }

    public async Task<List<ExecutionResponseDto>> GetExecutionsByWorkflowAsync(int workflowId, int page, int pageSize)
    {
        var workflow = await _workflowService.GetWorkflowByIdAsync(workflowId);
        if (workflow is null)
        {
            throw new NotFoundException($"Workflow {workflowId} not found.");
        }

        pageSize = Math.Clamp(pageSize, 1, MaxPageSize);
        page = Math.Clamp(page, 1, MaxPage);

        var executions = await _executionRepository.GetExecutionsByWorkflowIdAsync(workflowId, page, pageSize);
        return executions.Select(e => new ExecutionResponseDto
        {
            Id = e.Id,
            WorkflowId = e.WorkflowId,
            TriggerType = e.TriggerType,
            Status = e.Status,
            StartedAt = e.StartedAt,
            CompletedAt = e.CompletedAt
        }).ToList();
    }

    public async Task<ExecutionDetailDto> GetExecutionByIdAsync(int id)
    {
        var execution = await _executionRepository.GetExecutionByIdAsync(id)
            ?? throw new NotFoundException($"Execution {id} not found.");

        if (!_currentUserService.IsAdmin && execution.Workflow.UserId != _currentUserService.UserId)
        {
            throw new ForbiddenException("You do not have permission to access this execution.");
        }

        return new ExecutionDetailDto
        {
            Id = execution.Id,
            WorkflowId = execution.WorkflowId,
            TriggerType = execution.TriggerType,
            Status = execution.Status,
            StartedAt = execution.StartedAt,
            CompletedAt = execution.CompletedAt,
            StepLogs = execution.StepExecutionLogs.Select(l => new StepExecutionLogResponseDto
            {
                Id = l.Id,
                StepId = l.StepId,
                Order = l.Step.Order,
                ActionType = l.Step.ActionType,
                Status = l.Status,
                Output = l.Output,
                ErrorMessage = l.ErrorMessage,
                AttemptCount = l.AttemptCount,
                StartedAt = l.StartedAt,
                CompletedAt = l.CompletedAt
            }).ToList()
        };
    }

    public async Task CancelExecutionAsync(int id)
    {
        var execution = await _executionRepository.GetExecutionByIdAsync(id)
            ?? throw new NotFoundException($"Execution {id} not found.");

        if (!_currentUserService.IsAdmin && execution.Workflow.UserId != _currentUserService.UserId)
        {
            throw new ForbiddenException("You do not have permission to cancel this execution.");
        }

        if (execution.Status != ExecutionStatus.Running)
        {
            throw new ConflictException($"Execution {id} is not running (current status: {execution.Status}).");
        }

        if (!_cancellationRegistry.TryCancel(id))
        {
            throw new ConflictException($"Execution {id} is not active on this server instance.");
        }
    }

    public Task<DashboardSummaryDto> GetDashboardSummaryAsync()
    {
        var userId = _currentUserService.IsAdmin ? (int?)null : _currentUserService.UserId;
        return _executionRepository.GetDashboardSummaryAsync(userId);
    }
}
