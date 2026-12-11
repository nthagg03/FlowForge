using FlowForge.Models.DTOs;
using FlowForge.Models.Entities;
using FlowForge.Services.Interfaces;
using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Mvc;

namespace FlowForge.Controllers;

[Authorize]
[ApiController]
[Route("api/workflows/{workflowId:int}/triggers")]
public class TriggersController : ControllerBase
{
    private readonly ITriggerService _triggerService;

    public TriggersController(ITriggerService triggerService)
    {
        _triggerService = triggerService;
    }

    [HttpPost]
    public async Task<ActionResult<TriggerResponseDto>> CreateTrigger(int workflowId, CreateTriggerDto triggerDto)
    {
        var trigger = await _triggerService.CreateTriggerAsync(workflowId, triggerDto);
        return CreatedAtAction(nameof(GetTriggerById), new { workflowId, id = trigger.Id }, ToResponseDto(trigger));
    }

    [HttpGet]
    public async Task<ActionResult<IEnumerable<TriggerResponseDto>>> GetAllTriggers(int workflowId)
    {
        var triggers = await _triggerService.GetTriggersByWorkflowIdAsync(workflowId);
        return Ok(triggers.Select(ToResponseDto));
    }

    [HttpGet("{id:int}")]
    public async Task<ActionResult<TriggerResponseDto>> GetTriggerById(int workflowId, int id)
    {
        var trigger = await _triggerService.GetTriggerByIdAsync(workflowId, id);
        return trigger is null ? NotFound() : Ok(ToResponseDto(trigger));
    }

    [HttpPut("{id:int}")]
    public async Task<ActionResult<TriggerResponseDto>> UpdateTrigger(int workflowId, int id, UpdateTriggerDto triggerDto)
    {
        var trigger = await _triggerService.UpdateTriggerAsync(workflowId, id, triggerDto);
        return trigger is null ? NotFound() : Ok(ToResponseDto(trigger));
    }

    [HttpDelete("{id:int}")]
    public async Task<IActionResult> DeleteTrigger(int workflowId, int id)
    {
        return await _triggerService.DeleteTriggerAsync(workflowId, id) ? NoContent() : NotFound();
    }

    private static TriggerResponseDto ToResponseDto(Trigger trigger)
    {
        return new TriggerResponseDto
        {
            Id = trigger.Id,
            WorkflowId = trigger.WorkflowId,
            TriggerType = trigger.TriggerType,
            ConfigJson = trigger.ConfigJson
        };
    }
}
