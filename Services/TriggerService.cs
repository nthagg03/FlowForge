using FlowForge.Exceptions;
using FlowForge.Models.DTOs;
using FlowForge.Models.Entities;
using FlowForge.Models.Enums;
using FlowForge.Repositories.Interfaces;
using FlowForge.Services.Automation;
using FlowForge.Services.Interfaces;

namespace FlowForge.Services;

public class TriggerService : ITriggerService
{
    private readonly IWorkflowRepository _workflowRepository;
    private readonly ITriggerRepository _triggerRepository;
    private readonly IScheduleSyncService _scheduleSyncService;

    public TriggerService(
        IWorkflowRepository workflowRepository,
        ITriggerRepository triggerRepository,
        IScheduleSyncService scheduleSyncService)
    {
        _workflowRepository = workflowRepository;
        _triggerRepository = triggerRepository;
        _scheduleSyncService = scheduleSyncService;
    }

    public async Task<List<Trigger>> GetTriggersByWorkflowIdAsync(int workflowId)
    {
        await EnsureWorkflowExistsAsync(workflowId);
        return await _triggerRepository.GetTriggersByWorkflowIdAsync(workflowId);
    }

    public async Task<Trigger?> GetTriggerByIdAsync(int workflowId, int id)
    {
        await EnsureWorkflowExistsAsync(workflowId);
        return await _triggerRepository.GetTriggerByIdAsync(workflowId, id);
    }

    public async Task<Trigger> CreateTriggerAsync(int workflowId, CreateTriggerDto triggerDto)
    {
        ValidateTrigger(triggerDto.TriggerType, triggerDto.ConfigJson);
        var workflow = await GetWorkflowOrThrowAsync(workflowId);

        var trigger = new Trigger(workflowId, triggerDto.ConfigJson, triggerDto.TriggerType);
        var created = await _triggerRepository.CreateTriggerAsync(trigger);
        _scheduleSyncService.SyncTrigger(created, workflow.Status);

        return created;
    }

    public async Task<Trigger?> UpdateTriggerAsync(int workflowId, int id, UpdateTriggerDto triggerDto)
    {
        ValidateTrigger(triggerDto.TriggerType, triggerDto.ConfigJson);
        var workflow = await GetWorkflowOrThrowAsync(workflowId);

        var trigger = await _triggerRepository.GetTriggerByIdAsync(workflowId, id);
        if (trigger is null)
        {
            return null;
        }

        trigger.TriggerType = triggerDto.TriggerType;
        trigger.ConfigJson = triggerDto.ConfigJson;

        var updated = await _triggerRepository.UpdateTriggerAsync(trigger);
        _scheduleSyncService.SyncTrigger(updated, workflow.Status);

        return updated;
    }

    public async Task<bool> DeleteTriggerAsync(int workflowId, int id)
    {
        await EnsureWorkflowExistsAsync(workflowId);
        var trigger = await _triggerRepository.GetTriggerByIdAsync(workflowId, id);
        if (trigger is null)
        {
            return false;
        }

        var deleted = await _triggerRepository.DeleteTriggerAsync(trigger);
        if (deleted)
        {
            _scheduleSyncService.RemoveTrigger(id);
        }

        return deleted;
    }

    private async Task EnsureWorkflowExistsAsync(int workflowId)
    {
        if (!await _workflowRepository.WorkflowExistsAsync(workflowId))
        {
            throw new NotFoundException($"Workflow {workflowId} not found.");
        }
    }

    private async Task<Workflow> GetWorkflowOrThrowAsync(int workflowId)
    {
        return await _workflowRepository.GetWorkflowByIdAsync(workflowId)
            ?? throw new NotFoundException($"Workflow {workflowId} not found.");
    }

    private static void ValidateTrigger(TriggerType triggerType, string configJson)
    {
        if (!ConfigurationJsonValidator.TryValidateTrigger(triggerType, configJson, out var errorMessage))
        {
            throw new BadRequestException(errorMessage);
        }
    }
}
