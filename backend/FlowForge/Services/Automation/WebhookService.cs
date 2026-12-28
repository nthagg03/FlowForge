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
    private const string InvalidWebhookMessage = "Invalid webhook request.";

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
        if (string.IsNullOrWhiteSpace(providedSecret))
        {
            _logger.LogWarning("Rejected webhook invocation for trigger {TriggerId}: missing secret.", triggerId);
            throw new UnauthorizedException(InvalidWebhookMessage);
        }

        var trigger = await _triggerRepository.GetTriggerWithWorkflowByIdAsync(triggerId);
        if (trigger is null)
        {
            _logger.LogWarning("Rejected webhook invocation for trigger {TriggerId}: trigger not found.", triggerId);
            throw new UnauthorizedException(InvalidWebhookMessage);
        }

        if (trigger.TriggerType != TriggerType.Webhook)
        {
            _logger.LogWarning("Rejected webhook invocation for trigger {TriggerId}: trigger is not a Webhook.", triggerId);
            throw new UnauthorizedException(InvalidWebhookMessage);
        }

        if (!VerifySecret(trigger.ConfigJson, providedSecret))
        {
            _logger.LogWarning("Rejected webhook invocation for trigger {TriggerId}: invalid secret.", triggerId);
            throw new UnauthorizedException(InvalidWebhookMessage);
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

    private static bool VerifySecret(string configJson, string providedSecret)
    {
        try
        {
            using var document = JsonDocument.Parse(configJson);
            if (document.RootElement.ValueKind != JsonValueKind.Object)
            {
                return false;
            }

            if (document.RootElement.TryGetProperty("secretSha256", out var sha256Property) &&
                sha256Property.ValueKind == JsonValueKind.String)
            {
                var expectedHex = sha256Property.GetString();
                if (string.IsNullOrEmpty(expectedHex))
                {
                    return false;
                }

                try
                {
                    var expectedBytes = Convert.FromHexString(expectedHex);
                    if (expectedBytes.Length != SHA256.HashSizeInBytes)
                    {
                        return false;
                    }

                    var providedBytes = SHA256.HashData(Encoding.UTF8.GetBytes(providedSecret));
                    return CryptographicOperations.FixedTimeEquals(expectedBytes, providedBytes);
                }
                catch (FormatException)
                {
                    return false;
                }
            }

            // Legacy fallback for pre-SHA256 BCrypt-hashed webhook triggers — remove after migration window (target: 2027-03-31).
            if (document.RootElement.TryGetProperty("secretHash", out var hashProperty) &&
                hashProperty.ValueKind == JsonValueKind.String)
            {
                var hash = hashProperty.GetString();
                return !string.IsNullOrEmpty(hash) &&
                    hash.StartsWith("$2", StringComparison.Ordinal) &&
                    BCrypt.Net.BCrypt.Verify(providedSecret, hash);
            }

            // Legacy fallback for plaintext webhook triggers — remove after migration window (target: 2027-03-31).
            if (document.RootElement.TryGetProperty("secret", out var secretProperty) &&
                secretProperty.ValueKind == JsonValueKind.String)
            {
                var expected = secretProperty.GetString();
                return !string.IsNullOrWhiteSpace(expected) && FixedTimeEquals(expected, providedSecret);
            }

            return false;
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
