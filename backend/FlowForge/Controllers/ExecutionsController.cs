using FlowForge.Models.DTOs;
using FlowForge.Models.Enums;
using FlowForge.Services.Interfaces;
using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Mvc;

namespace FlowForge.Controllers;

[Authorize]
[ApiController]
public class ExecutionsController : ControllerBase
{
    private readonly IExecutionService _executionService;

    public ExecutionsController(IExecutionService executionService)
    {
        _executionService = executionService;
    }

    /// <summary>
    /// GET /api/executions
    /// Returns paginated executions accessible to the current user, with optional filters.
    /// </summary>
    [HttpGet("api/executions")]
    public async Task<ActionResult<PagedResultDto<ExecutionListItemDto>>> GetExecutions(
        [FromQuery] int? workflowId = null,
        [FromQuery] ExecutionStatus? status = null,
        [FromQuery] DateTime? from = null,
        [FromQuery] DateTime? to = null,
        [FromQuery] int page = 1,
        [FromQuery] int pageSize = 20)
    {
        return Ok(await _executionService.GetExecutionsAsync(workflowId, status, from, to, page, pageSize));
    }

    /// <summary>
    /// GET /api/workflows/{workflowId}/executions
    /// Returns paginated executions for a workflow, newest first.
    /// </summary>
    [HttpGet("api/workflows/{workflowId:int}/executions")]
    public async Task<ActionResult<IEnumerable<ExecutionResponseDto>>> GetExecutionsByWorkflow(
        int workflowId,
        [FromQuery] int page = 1,
        [FromQuery] int pageSize = 20)
    {
        return Ok(await _executionService.GetExecutionsByWorkflowAsync(workflowId, page, pageSize));
    }

    /// <summary>
    /// GET /api/executions/{id}
    /// Returns execution detail with ordered step logs.
    /// </summary>
    [HttpGet("api/executions/{id:int}")]
    public async Task<ActionResult<ExecutionDetailDto>> GetExecutionById(int id)
    {
        return Ok(await _executionService.GetExecutionByIdAsync(id));
    }

    /// <summary>
    /// POST /api/executions/{id}/cancel
    /// Requests cancellation of an active Running execution.
    /// </summary>
    [HttpPost("api/executions/{id:int}/cancel")]
    public async Task<IActionResult> CancelExecution(int id)
    {
        await _executionService.CancelExecutionAsync(id);
        return Accepted(new { executionId = id, status = "CancellationRequested" });
    }
}
