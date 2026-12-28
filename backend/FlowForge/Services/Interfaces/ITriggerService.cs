using FlowForge.Models.DTOs;
using FlowForge.Models.Entities;

namespace FlowForge.Services.Interfaces;

public interface ITriggerService
{
    Task<List<Trigger>> GetTriggersByWorkflowIdAsync(int workflowId);
    Task<Trigger?> GetTriggerByIdAsync(int workflowId, int id);
    Task<(Trigger Trigger, string? WebhookSecret)> CreateTriggerAsync(int workflowId, CreateTriggerDto triggerDto);
    Task<(Trigger Trigger, string? WebhookSecret)?> UpdateTriggerAsync(int workflowId, int id, UpdateTriggerDto triggerDto);
    Task<(Trigger Trigger, string WebhookSecret)?> RotateWebhookSecretAsync(int workflowId, int id);
    Task<bool> DeleteTriggerAsync(int workflowId, int id);
}
