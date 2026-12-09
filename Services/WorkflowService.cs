using FlowForge.Exceptions;
using FlowForge.Models.Entities;
using FlowForge.Models.DTOs;
using FlowForge.Repositories.Interfaces;
using FlowForge.Services.Automation;
using FlowForge.Services.Interfaces;

namespace FlowForge.Services;

public class WorkflowService : IWorkflowService
{
    private readonly IWorkflowRepository _workflowRepository;
    private readonly ITriggerRepository _triggerRepository;
    private readonly IScheduleSyncService _scheduleSyncService;

    public WorkflowService(
        IWorkflowRepository workflowRepository,
        ITriggerRepository triggerRepository,
        IScheduleSyncService scheduleSyncService)
    {
        _workflowRepository = workflowRepository;
        _triggerRepository = triggerRepository;
        _scheduleSyncService = scheduleSyncService;
    }

    public async Task<Workflow> CreateWorkflowAsync(CreateWorkflowDto workflowDto)
    {
        var workflow = new Workflow(workflowDto.Name, workflowDto.CreatedBy);
        return await _workflowRepository.CreateWorkflowAsync(workflow);
    }

    public async Task<Workflow?> GetWorkflowByIdAsync(int id)
    {
        return await _workflowRepository.GetWorkflowByIdAsync(id);
    }

    public async Task<List<Workflow>> GetAllWorkflowsAsync()
    {
        return await _workflowRepository.GetAllWorkflowsAsync();
    }

    public async Task<Workflow?> UpdateWorkflowAsync(int id, UpdateWorkflowDto workflowDto)
    {
        if (!Enum.IsDefined(workflowDto.Status))
        {
            throw new BadRequestException("Workflow status is not supported.");
        }

        var updated = await _workflowRepository.UpdateWorkflowAsync(id, workflowDto.Name, workflowDto.Status);
        if (updated is not null)
        {
            var triggers = await _triggerRepository.GetTriggersByWorkflowIdAsync(id);
            _scheduleSyncService.SyncWorkflowTriggers(updated.Status, triggers);
        }

        return updated;
    }

    public async Task<bool> DeleteWorkflowAsync(int id)
    {
        var triggers = await _triggerRepository.GetTriggersByWorkflowIdAsync(id);
        var deleted = await _workflowRepository.DeleteWorkflowAsync(id);
        if (deleted)
        {
            _scheduleSyncService.RemoveTriggers(triggers.Select(t => t.Id));
        }

        return deleted;
    }
}
