using FlowForge.Exceptions;
using FlowForge.Models.DTOs;
using FlowForge.Models.Enums;
using FlowForge.Repositories.Interfaces;
using FlowForge.Services.Auth;
using FlowForge.Services.ExecutionEngine;
using FlowForge.Services.Interfaces;
using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Mvc;

namespace FlowForge.Controllers;

[Authorize]
[ApiController]
public class ExecutionsController : ControllerBase
{
    private const int MaxPageSize = 100, MaxPage = 10000;

    private readonly IExecutionRepository _executionRepository;
    private readonly IWorkflowService _workflowService;
    private readonly ICurrentUserService _currentUserService;
    private readonly IExecutionCancellationRegistry _cancellationRegistry;

    public ExecutionsController(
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

    /// <summary>
    /// GET /api/workflows/{workflowId}/executions
    /// Returns paginated executions for a workflow, newest first.
    /// 404 if the workflow does not exist.
    /// </summary>
    [HttpGet("api/workflows/{workflowId:int}/executions")]
    public async Task<ActionResult<IEnumerable<ExecutionResponseDto>>> GetExecutionsByWorkflow(
        int workflowId,
        [FromQuery] int page = 1,
        [FromQuery] int pageSize = 20)
    {
        var workflow = await _workflowService.GetWorkflowByIdAsync(workflowId);
        if (workflow is null)
        {
            throw new NotFoundException($"Workflow {workflowId} not found.");
        }

        pageSize = Math.Clamp(pageSize, 1, MaxPageSize);
        page = Math.Clamp(page, 1, MaxPage);

        var executions = await _executionRepository.GetExecutionsByWorkflowIdAsync(
            workflowId, page, pageSize);

        return Ok(executions.Select(e => new ExecutionResponseDto
        {
            Id = e.Id,
            WorkflowId = e.WorkflowId,
            TriggerType = e.TriggerType,
            Status = e.Status,
            StartedAt = e.StartedAt,
            CompletedAt = e.CompletedAt
        }));
    }

    /// <summary>
    /// GET /api/executions/{id}
    /// Returns execution detail with ordered step logs.
    /// 404 if the execution does not exist.
    /// </summary>
    [HttpGet("api/executions/{id:int}")]
    public async Task<ActionResult<ExecutionDetailDto>> GetExecutionById(int id)
    {
        var execution = await _executionRepository.GetExecutionByIdAsync(id);
        if (execution is null)
        {
            throw new NotFoundException($"Execution {id} not found.");
        }

        if (!_currentUserService.IsAdmin && execution.Workflow.UserId != _currentUserService.UserId)
        {
            throw new ForbiddenException("You do not have permission to access this execution.");
        }

        var dto = new ExecutionDetailDto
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

        return Ok(dto);
    }

    /// <summary>
    /// POST /api/executions/{id}/cancel
    /// Requests cancellation of an active Running execution.
    /// Returns 202 Accepted if signalled, 409 Conflict if not currently running, 403/404 for access errors.
    /// </summary>
    [HttpPost("api/executions/{id:int}/cancel")]
    public async Task<IActionResult> CancelExecution(int id)
    {
        var execution = await _executionRepository.GetExecutionByIdAsync(id);
        if (execution is null)
        {
            throw new NotFoundException($"Execution {id} not found.");
        }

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

        return Accepted(new { executionId = id, status = "CancellationRequested" });
    }
}
