using FlowForge.Models.Enums;
using FlowForge.Models.Entities;

namespace FlowForge.Repositories.Interfaces;

public interface IWorkflowRepository
{
    Task<Workflow> CreateWorkflowAsync(Workflow workflow);
    Task<Workflow?> GetWorkflowByIdAsync(int id);
    Task<bool> WorkflowExistsAsync(int id);
    Task<Workflow?> GetWorkflowWithStepsAsync(int id);
    Task<List<Workflow>> GetAllWorkflowsAsync();
    Task<List<Workflow>> GetWorkflowsByUserIdAsync(int userId);
    Task<Workflow?> UpdateWorkflowAsync(int id, string name, WorkflowStatus status);
    Task<bool> DeleteWorkflowAsync(int id);
}