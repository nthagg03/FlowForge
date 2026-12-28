using FlowForge.Models.Enums;

namespace FlowForge.Services.ExecutionEngine;

public record ExecutionStepSnapshot(int StepId, int Order, ActionType ActionType, string ConfigJson);
