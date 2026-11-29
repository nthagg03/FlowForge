using FlowForge.Exceptions;
using FlowForge.Models.DTOs;
using FlowForge.Models.Entities;
using FlowForge.Models.Enums;
using FlowForge.Repositories.Interfaces;
using FlowForge.Services.Interfaces;

namespace FlowForge.Services;

public class TriggerService : ITriggerService
{
    private readonly IWorkflowRepository _workflowRepository;
    private readonly ITriggerRepository _triggerRepository;

    public TriggerService(IWorkflowRepository workflowRepository, ITriggerRepository triggerRepository)
    {
        _workflowRepository = workflowRepository;
        _triggerRepository = triggerRepository;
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
        await EnsureWorkflowExistsAsync(workflowId);

        var trigger = new Trigger(workflowId, triggerDto.ConfigJson, triggerDto.TriggerType);
        return await _triggerRepository.CreateTriggerAsync(trigger);
    }

    public async Task<Trigger?> UpdateTriggerAsync(int workflowId, int id, UpdateTriggerDto triggerDto)
    {
        ValidateTrigger(triggerDto.TriggerType, triggerDto.ConfigJson);
        await EnsureWorkflowExistsAsync(workflowId);

        var trigger = await _triggerRepository.GetTriggerByIdAsync(workflowId, id);
        if (trigger is null)
        {
            return null;
        }

        trigger.TriggerType = triggerDto.TriggerType;
        trigger.ConfigJson = triggerDto.ConfigJson;

        return await _triggerRepository.UpdateTriggerAsync(trigger);
    }

    public async Task<bool> DeleteTriggerAsync(int workflowId, int id)
    {
        await EnsureWorkflowExistsAsync(workflowId);
        var trigger = await _triggerRepository.GetTriggerByIdAsync(workflowId, id);
        return trigger is not null && await _triggerRepository.DeleteTriggerAsync(trigger);
    }

    private async Task EnsureWorkflowExistsAsync(int workflowId)
    {
        if (!await _workflowRepository.WorkflowExistsAsync(workflowId))
        {
            throw new NotFoundException($"Workflow {workflowId} not found.");
        }
    }

    private static void ValidateTrigger(TriggerType triggerType, string configJson)
    {
        if (!ConfigurationJsonValidator.TryValidateTrigger(triggerType, configJson, out var errorMessage))
        {
            throw new BadRequestException(errorMessage);
        }
    }
}
