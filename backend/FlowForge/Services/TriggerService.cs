using FlowForge.Exceptions;
using FlowForge.Models.DTOs;
using FlowForge.Models.Entities;
using FlowForge.Models.Enums;
using FlowForge.Repositories.Interfaces;
using FlowForge.Services.Auth;
using FlowForge.Services.Automation;
using FlowForge.Services.Interfaces;
using FlowForge.Services.Security;

namespace FlowForge.Services;

public class TriggerService : ITriggerService
{
    private readonly IWorkflowRepository _workflowRepository;
    private readonly ITriggerRepository _triggerRepository;
    private readonly IScheduleSyncService _scheduleSyncService;
    private readonly ICurrentUserService _currentUserService;
    private readonly IConfigProtectionService _configProtection;

    public TriggerService(
        IWorkflowRepository workflowRepository,
        ITriggerRepository triggerRepository,
        IScheduleSyncService scheduleSyncService,
        ICurrentUserService currentUserService,
        IConfigProtectionService configProtection)
    {
        _workflowRepository = workflowRepository;
        _triggerRepository = triggerRepository;
        _scheduleSyncService = scheduleSyncService;
        _currentUserService = currentUserService;
        _configProtection = configProtection;
    }

    public async Task<List<Trigger>> GetTriggersByWorkflowIdAsync(int workflowId)
    {
        await GetAccessibleWorkflowOrThrowAsync(workflowId);
        return await _triggerRepository.GetTriggersByWorkflowIdAsync(workflowId);
    }

    public async Task<Trigger?> GetTriggerByIdAsync(int workflowId, int id)
    {
        await GetAccessibleWorkflowOrThrowAsync(workflowId);
        return await _triggerRepository.GetTriggerByIdAsync(workflowId, id);
    }

    public async Task<(Trigger Trigger, string? WebhookSecret)> CreateTriggerAsync(int workflowId, CreateTriggerDto triggerDto)
    {
        ValidateTrigger(triggerDto.TriggerType, triggerDto.ConfigJson);
        var workflow = await GetAccessibleWorkflowOrThrowAsync(workflowId);

        string storedConfig;
        string? webhookSecret = null;
        if (triggerDto.TriggerType == TriggerType.Webhook)
        {
            (storedConfig, webhookSecret) = _configProtection.GenerateWebhookTriggerConfig();
        }
        else
        {
            storedConfig = triggerDto.ConfigJson;
        }

        var trigger = new Trigger(workflowId, storedConfig, triggerDto.TriggerType);
        var created = await _triggerRepository.CreateTriggerAsync(trigger);
        _scheduleSyncService.SyncTrigger(created, workflow.Status);

        return (created, webhookSecret);
    }

    public async Task<(Trigger Trigger, string? WebhookSecret)?> UpdateTriggerAsync(int workflowId, int id, UpdateTriggerDto triggerDto)
    {
        ValidateTrigger(triggerDto.TriggerType, triggerDto.ConfigJson);
        var workflow = await GetAccessibleWorkflowOrThrowAsync(workflowId);

        var trigger = await _triggerRepository.GetTriggerByIdAsync(workflowId, id);
        if (trigger is null)
        {
            return null;
        }

        var wasWebhook = trigger.TriggerType == TriggerType.Webhook;
        string? webhookSecret = null;
        trigger.TriggerType = triggerDto.TriggerType;
        if (triggerDto.TriggerType == TriggerType.Webhook)
        {
            // Only generate a new secret when transitioning to Webhook; preserve existing secret on regular PUT updates.
            if (!wasWebhook)
            {
                (trigger.ConfigJson, webhookSecret) = _configProtection.GenerateWebhookTriggerConfig();
            }
        }
        else
        {
            trigger.ConfigJson = triggerDto.ConfigJson;
        }

        var updated = await _triggerRepository.UpdateTriggerAsync(trigger);
        _scheduleSyncService.SyncTrigger(updated, workflow.Status);

        return (updated, webhookSecret);
    }

    public async Task<(Trigger Trigger, string WebhookSecret)?> RotateWebhookSecretAsync(int workflowId, int id)
    {
        await GetAccessibleWorkflowOrThrowAsync(workflowId);

        var trigger = await _triggerRepository.GetTriggerByIdAsync(workflowId, id);
        if (trigger is null)
        {
            return null;
        }

        if (trigger.TriggerType != TriggerType.Webhook)
        {
            throw new BadRequestException($"Trigger {id} is not a Webhook trigger.");
        }

        var (storedConfig, webhookSecret) = _configProtection.GenerateWebhookTriggerConfig();
        trigger.ConfigJson = storedConfig;
        var updated = await _triggerRepository.UpdateTriggerAsync(trigger);

        return (updated, webhookSecret);
    }

    public async Task<bool> DeleteTriggerAsync(int workflowId, int id)
    {
        await GetAccessibleWorkflowOrThrowAsync(workflowId);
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

    private async Task<Workflow> GetAccessibleWorkflowOrThrowAsync(int workflowId)
    {
        var workflow = await _workflowRepository.GetWorkflowByIdAsync(workflowId)
            ?? throw new NotFoundException($"Workflow {workflowId} not found.");

        if (!_currentUserService.IsAdmin && workflow.UserId != _currentUserService.UserId)
        {
            throw new ForbiddenException("You do not have permission to access this workflow.");
        }

        return workflow;
    }

    private static void ValidateTrigger(TriggerType triggerType, string configJson)
    {
        if (!ConfigurationJsonValidator.TryValidateTrigger(triggerType, configJson, out var errorMessage))
        {
            throw new BadRequestException(errorMessage);
        }
    }
}
