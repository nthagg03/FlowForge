using FlowForge.Exceptions;
using FlowForge.Models.Entities;
using FlowForge.Models.DTOs;
using FlowForge.Repositories.Interfaces;
using FlowForge.Services.Auth;
using FlowForge.Services.Automation;
using FlowForge.Services.Interfaces;

namespace FlowForge.Services;

public class WorkflowService : IWorkflowService
{
    private readonly IWorkflowRepository _workflowRepository;
    private readonly ITriggerRepository _triggerRepository;
    private readonly IScheduleSyncService _scheduleSyncService;
    private readonly ICurrentUserService _currentUserService;

    public WorkflowService(
        IWorkflowRepository workflowRepository,
        ITriggerRepository triggerRepository,
        IScheduleSyncService scheduleSyncService,
        ICurrentUserService currentUserService)
    {
        _workflowRepository = workflowRepository;
        _triggerRepository = triggerRepository;
        _scheduleSyncService = scheduleSyncService;
        _currentUserService = currentUserService;
    }

    public async Task<Workflow> CreateWorkflowAsync(CreateWorkflowDto workflowDto)
    {
        var workflow = new Workflow(workflowDto.Name, _currentUserService.UserId);
        return await _workflowRepository.CreateWorkflowAsync(workflow);
    }

    public async Task<Workflow?> GetWorkflowByIdAsync(int id)
    {
        var workflow = await _workflowRepository.GetWorkflowByIdAsync(id);
        if (workflow is null)
        {
            return null;
        }

        EnsureOwnership(workflow);
        return workflow;
    }

    public async Task<List<Workflow>> GetAllWorkflowsAsync()
    {
        return _currentUserService.IsAdmin
            ? await _workflowRepository.GetAllWorkflowsAsync()
            : await _workflowRepository.GetWorkflowsByUserIdAsync(_currentUserService.UserId);
    }

    public async Task<Workflow?> UpdateWorkflowAsync(int id, UpdateWorkflowDto workflowDto)
    {
        if (!Enum.IsDefined(workflowDto.Status))
        {
            throw new BadRequestException("Workflow status is not supported.");
        }

        var existing = await _workflowRepository.GetWorkflowByIdAsync(id);
        if (existing is null)
        {
            return null;
        }

        EnsureOwnership(existing);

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
        var existing = await _workflowRepository.GetWorkflowByIdAsync(id);
        if (existing is null)
        {
            return false;
        }

        EnsureOwnership(existing);

        var triggers = await _triggerRepository.GetTriggersByWorkflowIdAsync(id);
        var deleted = await _workflowRepository.DeleteWorkflowAsync(id);
        if (deleted)
        {
            _scheduleSyncService.RemoveTriggers(triggers.Select(t => t.Id));
        }

        return deleted;
    }

    private void EnsureOwnership(Workflow workflow)
    {
        if (!_currentUserService.IsAdmin && workflow.UserId != _currentUserService.UserId)
        {
            throw new ForbiddenException("You do not have permission to access this workflow.");
        }
    }
}
