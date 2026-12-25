using FlowForge.Exceptions;
using FlowForge.Models.DTOs;
using FlowForge.Models.Entities;
using FlowForge.Models.Enums;
using FlowForge.Repositories.Interfaces;
using FlowForge.Services.Auth;
using FlowForge.Services.Interfaces;
using FlowForge.Services.Security;

namespace FlowForge.Services;

public class StepService : IStepService
{
    private const int MaxStoredConfigLength = 8000;

    private readonly IWorkflowRepository _workflowRepository;
    private readonly IStepRepository _stepRepository;
    private readonly ICurrentUserService _currentUserService;
    private readonly IConfigProtectionService _configProtection;

    public StepService(
        IWorkflowRepository workflowRepository,
        IStepRepository stepRepository,
        ICurrentUserService currentUserService,
        IConfigProtectionService configProtection)
    {
        _workflowRepository = workflowRepository;
        _stepRepository = stepRepository;
        _currentUserService = currentUserService;
        _configProtection = configProtection;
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

        var protectedConfig = ProtectConfigOrThrow(stepDto.ConfigJson);
        var step = new Step(workflowId, stepDto.Order, protectedConfig, stepDto.ActionType);
        return await _stepRepository.CreateStepAsync(step);
    }

    public async Task<Step?> UpdateStepAsync(int workflowId, int id, UpdateStepDto stepDto)
    {
        if (stepDto.Order < 0)
        {
            throw new BadRequestException("Order must be zero or greater.");
        }

        await EnsureWorkflowAccessAsync(workflowId);

        var step = await _stepRepository.GetStepByIdAsync(workflowId, id);
        if (step is null)
        {
            return null;
        }

        var effectiveConfig = step.ActionType == ActionType.CallApi && stepDto.ActionType == ActionType.CallApi
            ? _configProtection.MergeRedactedStepConfig(stepDto.ActionType, step.ConfigJson, stepDto.ConfigJson)
            : stepDto.ConfigJson;

        ValidateStep(stepDto.Order, stepDto.ActionType, effectiveConfig);

        if (await _stepRepository.IsOrderInUseAsync(workflowId, stepDto.Order, id))
        {
            throw new StepOrderConflictException();
        }

        step.Order = stepDto.Order;
        step.ActionType = stepDto.ActionType;
        step.ConfigJson = ProtectConfigOrThrow(effectiveConfig);

        return await _stepRepository.UpdateStepAsync(step);
    }

    public async Task<List<Step>> ReorderStepsAsync(int workflowId, List<int> stepIds)
    {
        await EnsureWorkflowAccessAsync(workflowId);

        var existing = await _stepRepository.GetStepsByWorkflowIdAsync(workflowId);
        var existingIds = existing.Select(s => s.Id).ToHashSet();

        if (stepIds.Count != existing.Count ||
            stepIds.Distinct().Count() != stepIds.Count ||
            stepIds.Any(id => !existingIds.Contains(id)))
        {
            throw new BadRequestException("StepIds must contain every step of the workflow exactly once.");
        }

        if (stepIds.Count == 0)
        {
            return existing;
        }

        return await _stepRepository.ReorderStepsAsync(workflowId, stepIds);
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

    private string ProtectConfigOrThrow(string configJson)
    {
        var protectedConfig = _configProtection.Protect(configJson);
        if (protectedConfig.Length > MaxStoredConfigLength)
        {
            throw new BadRequestException("ConfigJson exceeds maximum allowed size after encryption.");
        }

        return protectedConfig;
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
