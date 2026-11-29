using Microsoft.EntityFrameworkCore;
using FlowForge.Repositories.Interfaces;
using FlowForge.Data;             
using FlowForge.Models.Entities;
using FlowForge.Models.Enums;

namespace FlowForge.Repositories;

public class WorkflowRepository : IWorkflowRepository
{
    private readonly AppDbContext _dbContext;

    public WorkflowRepository(AppDbContext dbContext)
    {
        _dbContext = dbContext;
    }

    public async Task<Workflow?> GetWorkflowByIdAsync(int id)
    {
        return await _dbContext.Workflows.FindAsync(id);
    }

    public Task<bool> WorkflowExistsAsync(int id) =>
        _dbContext.Workflows.AnyAsync(workflow => workflow.Id == id);

    public Task<Workflow?> GetWorkflowWithStepsAsync(int id)
    {
        return _dbContext.Workflows
            .Include(w => w.Steps.OrderBy(s => s.Order))
            .SingleOrDefaultAsync(w => w.Id == id);
    }

    public async Task<List<Workflow>> GetAllWorkflowsAsync()
    {
        return await _dbContext.Workflows.ToListAsync();
    }

    public async Task<Workflow> CreateWorkflowAsync(Workflow workflow)
    {
        _dbContext.Workflows.Add(workflow);
        await _dbContext.SaveChangesAsync();
        return workflow;
    }

    public async Task<Workflow?> UpdateWorkflowAsync(int id, string name, WorkflowStatus status)
    {
        var existingWorkflow = await _dbContext.Workflows.FindAsync(id);
        if (existingWorkflow == null)
        {
            return null;
        }

        existingWorkflow.Name = name;
        existingWorkflow.Status = status;

        await _dbContext.SaveChangesAsync();

        return existingWorkflow;
    }

    public async Task<bool> DeleteWorkflowAsync(int id)
    {
        var workflow = await _dbContext.Workflows.FindAsync(id);
        if (workflow == null)
        {
            return false;
        }

        _dbContext.Workflows.Remove(workflow);
        await _dbContext.SaveChangesAsync();
        return true;
    }
}
