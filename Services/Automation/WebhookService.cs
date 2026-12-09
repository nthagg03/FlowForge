using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using FlowForge.Exceptions;
using FlowForge.Models.DTOs;
using FlowForge.Models.Enums;
using FlowForge.Repositories.Interfaces;
using Hangfire;

namespace FlowForge.Services.Automation;

public class WebhookService : IWebhookService
{
    private readonly ITriggerRepository _triggerRepository;
    private readonly IBackgroundJobClient _backgroundJobClient;
    private readonly ILogger<WebhookService> _logger;

    public WebhookService(
        ITriggerRepository triggerRepository,
        IBackgroundJobClient backgroundJobClient,
        ILogger<WebhookService> logger)
    {
        _triggerRepository = triggerRepository;
        _backgroundJobClient = backgroundJobClient;
        _logger = logger;
    }

    public async Task<WebhookTriggerResponseDto> TriggerAsync(int triggerId, string? providedSecret)
    {
        var trigger = await _triggerRepository.GetTriggerWithWorkflowByIdAsync(triggerId)
            ?? throw new NotFoundException($"Trigger {triggerId} not found.");

        if (trigger.TriggerType != TriggerType.Webhook)
        {
            throw new BadRequestException($"Trigger {triggerId} is not a Webhook trigger.");
        }

        if (!TryExtractSecret(trigger.ConfigJson, out var expectedSecret) ||
            string.IsNullOrEmpty(providedSecret) ||
            !FixedTimeEquals(expectedSecret, providedSecret))
        {
            _logger.LogWarning("Rejected webhook invocation for trigger {TriggerId}: invalid secret.", triggerId);
            throw new UnauthorizedException("Invalid webhook secret.");
        }

        if (trigger.Workflow.Status != WorkflowStatus.Active)
        {
            throw new ConflictException(
                $"Workflow '{trigger.Workflow.Name}' is not Active (current status: {trigger.Workflow.Status}).");
        }

        if (trigger.Workflow.Steps.Count == 0)
        {
            throw new BadRequestException($"Workflow '{trigger.Workflow.Name}' has no steps to execute.");
        }

        var workflowId = trigger.WorkflowId;
        var jobId = _backgroundJobClient.Enqueue<IWorkflowJobRunner>(
            runner => runner.RunWebhookWorkflowAsync(workflowId));

        _logger.LogInformation(
            "Enqueued webhook job {JobId} for workflow {WorkflowId} (trigger {TriggerId}).",
            jobId,
            workflowId,
            triggerId);

        return new WebhookTriggerResponseDto
        {
            JobId = jobId,
            WorkflowId = workflowId,
            TriggerId = triggerId,
            Status = "Enqueued"
        };
    }

    private static bool TryExtractSecret(string configJson, out string secret)
    {
        secret = string.Empty;
        try
        {
            using var document = JsonDocument.Parse(configJson);
            if (document.RootElement.ValueKind != JsonValueKind.Object ||
                !document.RootElement.TryGetProperty("secret", out var secretProperty) ||
                secretProperty.ValueKind != JsonValueKind.String)
            {
                return false;
            }

            var value = secretProperty.GetString();
            if (string.IsNullOrWhiteSpace(value))
            {
                return false;
            }

            secret = value;
            return true;
        }
        catch (JsonException)
        {
            return false;
        }
    }

    private static bool FixedTimeEquals(string expected, string provided)
    {
        var expectedHash = SHA256.HashData(Encoding.UTF8.GetBytes(expected));
        var providedHash = SHA256.HashData(Encoding.UTF8.GetBytes(provided));
        return CryptographicOperations.FixedTimeEquals(expectedHash, providedHash);
    }
}
