using FlowForge.Exceptions;
using FlowForge.Models.Entities;
using FlowForge.Models.DTOs;
using FlowForge.Repositories.Interfaces;
using FlowForge.Services.Interfaces;

namespace FlowForge.Services;

public class WorkflowService : IWorkflowService
{
    private readonly IWorkflowRepository _workflowRepository;

    public WorkflowService(IWorkflowRepository workflowRepository)
    {
        _workflowRepository = workflowRepository;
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

        return await _workflowRepository.UpdateWorkflowAsync(id, workflowDto.Name, workflowDto.Status);
    }

    public async Task<bool> DeleteWorkflowAsync(int id)
    {
        return await _workflowRepository.DeleteWorkflowAsync(id);
    }
}
