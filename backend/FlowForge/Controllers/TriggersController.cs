using FlowForge.Models.DTOs;
using FlowForge.Models.Entities;
using FlowForge.Services.Interfaces;
using FlowForge.Services.Security;
using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Mvc;

namespace FlowForge.Controllers;

[Authorize]
[ApiController]
[Route("api/workflows/{workflowId:int}/triggers")]
public class TriggersController : ControllerBase
{
    private readonly ITriggerService _triggerService;
    private readonly IConfigProtectionService _configProtection;

    public TriggersController(ITriggerService triggerService, IConfigProtectionService configProtection)
    {
        _triggerService = triggerService;
        _configProtection = configProtection;
    }

    [HttpPost]
    public async Task<ActionResult<TriggerResponseDto>> CreateTrigger(int workflowId, CreateTriggerDto triggerDto)
    {
        var (trigger, webhookSecret) = await _triggerService.CreateTriggerAsync(workflowId, triggerDto);
        return CreatedAtAction(nameof(GetTriggerById), new { workflowId, id = trigger.Id }, ToResponseDto(trigger, webhookSecret));
    }

    [HttpGet]
    public async Task<ActionResult<IEnumerable<TriggerResponseDto>>> GetAllTriggers(int workflowId)
    {
        var triggers = await _triggerService.GetTriggersByWorkflowIdAsync(workflowId);
        return Ok(triggers.Select(t => ToResponseDto(t, webhookSecret: null)));
    }

    [HttpGet("{id:int}")]
    public async Task<ActionResult<TriggerResponseDto>> GetTriggerById(int workflowId, int id)
    {
        var trigger = await _triggerService.GetTriggerByIdAsync(workflowId, id);
        return trigger is null ? NotFound() : Ok(ToResponseDto(trigger, webhookSecret: null));
    }

    [HttpPut("{id:int}")]
    public async Task<ActionResult<TriggerResponseDto>> UpdateTrigger(int workflowId, int id, UpdateTriggerDto triggerDto)
    {
        var result = await _triggerService.UpdateTriggerAsync(workflowId, id, triggerDto);
        return result is null ? NotFound() : Ok(ToResponseDto(result.Value.Trigger, result.Value.WebhookSecret));
    }

    [HttpPost("{id:int}/rotate-secret")]
    public async Task<ActionResult<TriggerResponseDto>> RotateWebhookSecret(int workflowId, int id)
    {
        var result = await _triggerService.RotateWebhookSecretAsync(workflowId, id);
        return result is null ? NotFound() : Ok(ToResponseDto(result.Value.Trigger, result.Value.WebhookSecret));
    }

    [HttpDelete("{id:int}")]
    public async Task<IActionResult> DeleteTrigger(int workflowId, int id)
    {
        return await _triggerService.DeleteTriggerAsync(workflowId, id) ? NoContent() : NotFound();
    }

    private TriggerResponseDto ToResponseDto(Trigger trigger, string? webhookSecret)
    {
        return new TriggerResponseDto
        {
            Id = trigger.Id,
            WorkflowId = trigger.WorkflowId,
            TriggerType = trigger.TriggerType,
            ConfigJson = _configProtection.RedactTriggerConfig(trigger.TriggerType, trigger.ConfigJson),
            WebhookSecret = webhookSecret
        };
    }
}
