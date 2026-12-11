using FlowForge.Exceptions;
using FlowForge.Models.DTOs;
using FlowForge.Models.Entities;
using FlowForge.Models.Enums;
using FlowForge.Repositories.Interfaces;
using FlowForge.Services.Auth;
using FlowForge.Services.Interfaces;

namespace FlowForge.Services;

public class StepService : IStepService
{
    private readonly IWorkflowRepository _workflowRepository;
    private readonly IStepRepository _stepRepository;
    private readonly ICurrentUserService _currentUserService;

    public StepService(
        IWorkflowRepository workflowRepository,
        IStepRepository stepRepository,
        ICurrentUserService currentUserService)
    {
        _workflowRepository = workflowRepository;
        _stepRepository = stepRepository;
        _currentUserService = currentUserService;
    }

    public async Task<List<Step>> GetStepsByWorkflowIdAsync(int workflowId)
    {
        await EnsureWorkflowAccessAsync(workflowId);
        return await _stepRepository.GetStepsByWorkflowIdAsync(workflowId);
    }

    public async Task<Step?> GetStepByIdAsync(int workflowId, int id)
    {
        await EnsureWorkflowAccessAsync(workflowId);
        return await _stepRepository.GetStepByIdAsync(workflowId, id);
    }

    public async Task<Step> CreateStepAsync(int workflowId, CreateStepDto stepDto)
    {
        ValidateStep(stepDto.Order, stepDto.ActionType, stepDto.ConfigJson);
        await EnsureWorkflowAccessAsync(workflowId);

        if (await _stepRepository.IsOrderInUseAsync(workflowId, stepDto.Order))
        {
            throw new StepOrderConflictException();
        }

        var step = new Step(workflowId, stepDto.Order, stepDto.ConfigJson, stepDto.ActionType);
        return await _stepRepository.CreateStepAsync(step);
    }

    public async Task<Step?> UpdateStepAsync(int workflowId, int id, UpdateStepDto stepDto)
    {
        ValidateStep(stepDto.Order, stepDto.ActionType, stepDto.ConfigJson);
        await EnsureWorkflowAccessAsync(workflowId);

        var step = await _stepRepository.GetStepByIdAsync(workflowId, id);
        if (step is null)
        {
            return null;
        }

        if (await _stepRepository.IsOrderInUseAsync(workflowId, stepDto.Order, id))
        {
            throw new StepOrderConflictException();
        }

        step.Order = stepDto.Order;
        step.ActionType = stepDto.ActionType;
        step.ConfigJson = stepDto.ConfigJson;

        return await _stepRepository.UpdateStepAsync(step);
    }

    public async Task<bool> DeleteStepAsync(int workflowId, int id)
    {
        await EnsureWorkflowAccessAsync(workflowId);
        var step = await _stepRepository.GetStepByIdAsync(workflowId, id);
        if (step is null)
        {
            return false;
        }

        if (await _stepRepository.HasExecutionHistoryAsync(id))
        {
            throw new StepHasExecutionHistoryException();
        }

        return await _stepRepository.DeleteStepAsync(step);
    }

    private async Task EnsureWorkflowAccessAsync(int workflowId)
    {
        var workflow = await _workflowRepository.GetWorkflowByIdAsync(workflowId)
            ?? throw new NotFoundException($"Workflow {workflowId} not found.");

        if (!_currentUserService.IsAdmin && workflow.UserId != _currentUserService.UserId)
        {
            throw new ForbiddenException("You do not have permission to access this workflow.");
        }
    }

    private static void ValidateStep(int order, ActionType actionType, string configJson)
    {
        if (order < 0)
        {
            throw new BadRequestException("Order must be zero or greater.");
        }

        if (!ConfigurationJsonValidator.TryValidateStep(actionType, configJson, out var errorMessage))
        {
            throw new BadRequestException(errorMessage);
        }
    }
}
