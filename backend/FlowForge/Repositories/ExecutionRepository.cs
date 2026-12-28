using FlowForge.Data;
using FlowForge.Exceptions;
using FlowForge.Models.DTOs;
using FlowForge.Models.Entities;
using FlowForge.Models.Enums;
using FlowForge.Repositories.Interfaces;
using Microsoft.Data.SqlClient;
using Microsoft.EntityFrameworkCore;

namespace FlowForge.Repositories;

public class ExecutionRepository : IExecutionRepository
{
    private readonly AppDbContext _dbContext;

    public ExecutionRepository(AppDbContext dbContext)
    {
        _dbContext = dbContext;
    }

    public async Task<WorkflowExecution> CreateExecutionAsync(WorkflowExecution execution)
    {
        _dbContext.WorkflowExecutions.Add(execution);
        try
        {
            await _dbContext.SaveChangesAsync();
        }
        catch (DbUpdateException ex) when (IsActiveExecutionConflict(ex))
        {
            _dbContext.Entry(execution).State = EntityState.Detached;
            throw new ExecutionAlreadyRunningException(execution.WorkflowId);
        }

        return execution;
    }

    private static bool IsActiveExecutionConflict(DbUpdateException ex)
    {
        if (ex.InnerException is SqlException { Number: 2601 or 2627 } sqlEx &&
            sqlEx.Message.Contains("IX_WorkflowExecutions_WorkflowId_ActiveRunning", StringComparison.OrdinalIgnoreCase))
        {
            return true;
        }

        var message = ex.InnerException?.Message ?? string.Empty;
        return message.Contains("UNIQUE constraint failed", StringComparison.OrdinalIgnoreCase) &&
            message.Contains("WorkflowExecutions.WorkflowId", StringComparison.OrdinalIgnoreCase);
    }

    public async Task<StepExecutionLog> CreateStepLogAsync(StepExecutionLog log)
    {
        _dbContext.StepExecutionLogs.Add(log);
        await _dbContext.SaveChangesAsync();
        return log;
    }

    public Task SaveChangesAsync()
    {
        return _dbContext.SaveChangesAsync();
    }

    /// <summary>
    /// Returns a single execution with its step logs ordered by StartedAt ascending,
    /// each log includes the associated Step for Order and ActionType.
    /// </summary>
    public Task<WorkflowExecution?> GetExecutionByIdAsync(int id)
    {
        return _dbContext.WorkflowExecutions
            .Include(e => e.Workflow)
            .Include(e => e.StepExecutionLogs.OrderBy(l => l.StartedAt))
                .ThenInclude(l => l.Step)
            .SingleOrDefaultAsync(e => e.Id == id);
    }

    /// <summary>
    /// Returns paginated executions for a workflow, newest first.
    /// Uses the composite index (WorkflowId, StartedAt) defined in AppDbContext.
    /// </summary>
    public Task<List<WorkflowExecution>> GetExecutionsByWorkflowIdAsync(int workflowId, int page, int pageSize)
    {
        return _dbContext.WorkflowExecutions
            .Where(e => e.WorkflowId == workflowId)
            .OrderByDescending(e => e.StartedAt)
            .Skip((page - 1) * pageSize)
            .Take(pageSize)
            .ToListAsync();
    }

    public async Task<(List<WorkflowExecution> Items, int TotalCount)> GetExecutionsAsync(
        int? userId,
        int? workflowId,
        ExecutionStatus? status,
        DateTime? fromUtc,
        DateTime? toUtc,
        int page,
        int pageSize)
    {
        var query = _dbContext.WorkflowExecutions
            .Include(e => e.Workflow)
            .AsQueryable();

        if (userId.HasValue)
        {
            query = query.Where(e => e.Workflow.UserId == userId.Value);
        }

        if (workflowId.HasValue)
        {
            query = query.Where(e => e.WorkflowId == workflowId.Value);
        }

        if (status.HasValue)
        {
            query = query.Where(e => e.Status == status.Value);
        }

        if (fromUtc.HasValue)
        {
            query = query.Where(e => e.StartedAt >= fromUtc.Value);
        }

        if (toUtc.HasValue)
        {
            query = query.Where(e => e.StartedAt <= toUtc.Value);
        }

        var totalCount = await query.CountAsync();
        var items = await query
            .OrderByDescending(e => e.StartedAt)
            .ThenByDescending(e => e.Id)
            .Skip((page - 1) * pageSize)
            .Take(pageSize)
            .ToListAsync();

        return (items, totalCount);
    }

    public async Task<DashboardSummaryDto> GetDashboardSummaryAsync(int? userId)
    {
        var workflowsQuery = _dbContext.Workflows.AsQueryable();
        var executionsQuery = _dbContext.WorkflowExecutions.Include(e => e.Workflow).AsQueryable();

        if (userId.HasValue)
        {
            workflowsQuery = workflowsQuery.Where(w => w.UserId == userId.Value);
            executionsQuery = executionsQuery.Where(e => e.Workflow.UserId == userId.Value);
        }

        var workflowCounts = await workflowsQuery
            .GroupBy(w => w.Status)
            .Select(g => new { Status = g.Key, Count = g.Count() })
            .ToListAsync();

        var executionCounts = await executionsQuery
            .GroupBy(e => e.Status)
            .Select(g => new { Status = g.Key, Count = g.Count() })
            .ToListAsync();

        var recent = await executionsQuery
            .OrderByDescending(e => e.StartedAt)
            .ThenByDescending(e => e.Id)
            .Take(10)
            .Select(e => new ExecutionListItemDto
            {
                Id = e.Id,
                WorkflowId = e.WorkflowId,
                WorkflowName = e.Workflow.Name,
                TriggerType = e.TriggerType,
                Status = e.Status,
                StartedAt = e.StartedAt,
                CompletedAt = e.CompletedAt
            })
            .ToListAsync();

        int WfCount(WorkflowStatus status) => workflowCounts.FirstOrDefault(x => x.Status == status)?.Count ?? 0;
        int ExecCount(ExecutionStatus status) => executionCounts.FirstOrDefault(x => x.Status == status)?.Count ?? 0;

        return new DashboardSummaryDto
        {
            TotalWorkflows = workflowCounts.Sum(x => x.Count),
            ActiveWorkflows = WfCount(WorkflowStatus.Active),
            InactiveWorkflows = WfCount(WorkflowStatus.Inactive),
            DraftWorkflows = WfCount(WorkflowStatus.Draft),
            TotalExecutions = executionCounts.Sum(x => x.Count),
            RunningExecutions = ExecCount(ExecutionStatus.Running),
            SuccessExecutions = ExecCount(ExecutionStatus.Success),
            FailedExecutions = ExecCount(ExecutionStatus.Failed),
            CancelledExecutions = ExecCount(ExecutionStatus.Cancelled),
            RecentExecutions = recent
        };
    }

    public Task<bool> HasRunningExecutionAsync(int workflowId)
    {
        return _dbContext.WorkflowExecutions
            .AnyAsync(e => e.WorkflowId == workflowId && e.Status == ExecutionStatus.Running);
    }

    /// <summary>
    /// Marks any executions and step logs still in Running state from before the given startup
    /// cutoff (e.g., after an unexpected process crash or database outage) as Failed.
    /// </summary>
    public async Task<int> MarkStaleRunningExecutionsAsFailedAsync(
        DateTime startedBeforeUtc,
        DateTime completedAt,
        string errorMessage)
    {
        await _dbContext.StepExecutionLogs
            .Where(l => l.Status == ExecutionStatus.Running && l.StartedAt < startedBeforeUtc)
            .ExecuteUpdateAsync(setters => setters
                .SetProperty(l => l.Status, ExecutionStatus.Failed)
                .SetProperty(l => l.CompletedAt, completedAt)
                .SetProperty(l => l.ErrorMessage, errorMessage));

        return await _dbContext.WorkflowExecutions
            .Where(e => e.Status == ExecutionStatus.Running && e.StartedAt < startedBeforeUtc)
            .ExecuteUpdateAsync(setters => setters
                .SetProperty(e => e.Status, ExecutionStatus.Failed)
                .SetProperty(e => e.CompletedAt, completedAt)
                .SetProperty(e => e.FailureReason, errorMessage));
    }

    public Task<int> DeleteCompletedExecutionsOlderThanAsync(DateTime completedBeforeUtc)
    {
        return _dbContext.WorkflowExecutions
            .Where(e =>
                e.Status != ExecutionStatus.Running &&
                e.CompletedAt != null &&
                e.CompletedAt < completedBeforeUtc)
            .ExecuteDeleteAsync();
    }
}
