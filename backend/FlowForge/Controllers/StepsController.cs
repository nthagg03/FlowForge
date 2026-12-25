using FlowForge.Models.DTOs;
using FlowForge.Models.Entities;
using FlowForge.Services.Interfaces;
using FlowForge.Services.Security;
using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Mvc;

namespace FlowForge.Controllers;

[Authorize]
[ApiController]
[Route("api/workflows/{workflowId:int}/steps")]
public class StepsController : ControllerBase
{
    private readonly IStepService _stepService;
    private readonly IConfigProtectionService _configProtection;

    public StepsController(IStepService stepService, IConfigProtectionService configProtection)
    {
        _stepService = stepService;
        _configProtection = configProtection;
    }

    [HttpPost]
    public async Task<ActionResult<StepResponseDto>> CreateStep(int workflowId, CreateStepDto stepDto)
    {
        var step = await _stepService.CreateStepAsync(workflowId, stepDto);
        return CreatedAtAction(nameof(GetStepById), new { workflowId, id = step.Id }, ToResponseDto(step));
    }

    [HttpGet]
    public async Task<ActionResult<IEnumerable<StepResponseDto>>> GetAllSteps(int workflowId)
    {
        var steps = await _stepService.GetStepsByWorkflowIdAsync(workflowId);
        return Ok(steps.Select(ToResponseDto));
    }

    [HttpGet("{id:int}")]
    public async Task<ActionResult<StepResponseDto>> GetStepById(int workflowId, int id)
    {
        var step = await _stepService.GetStepByIdAsync(workflowId, id);
        return step is null ? NotFound() : Ok(ToResponseDto(step));
    }

    [HttpPut("reorder")]
    public async Task<ActionResult<IEnumerable<StepResponseDto>>> ReorderSteps(int workflowId, ReorderStepsDto dto)
    {
        var steps = await _stepService.ReorderStepsAsync(workflowId, dto.StepIds);
        return Ok(steps.Select(ToResponseDto));
    }

    [HttpPut("{id:int}")]
    public async Task<ActionResult<StepResponseDto>> UpdateStep(int workflowId, int id, UpdateStepDto stepDto)
    {
        var step = await _stepService.UpdateStepAsync(workflowId, id, stepDto);
        return step is null ? NotFound() : Ok(ToResponseDto(step));
    }

    [HttpDelete("{id:int}")]
    public async Task<IActionResult> DeleteStep(int workflowId, int id)
    {
        return await _stepService.DeleteStepAsync(workflowId, id) ? NoContent() : NotFound();
    }

    private StepResponseDto ToResponseDto(Step step)
    {
        return new StepResponseDto
        {
            Id = step.Id,
            WorkflowId = step.WorkflowId,
            Order = step.Order,
            ActionType = step.ActionType,
            ConfigJson = _configProtection.RedactStepConfig(step.ActionType, step.ConfigJson)
        };
    }
}
