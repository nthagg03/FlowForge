using FlowForge.Models.Enums;

namespace FlowForge.Services.Security;

public interface IConfigProtectionService
{
    string Protect(string plaintext);
    string Unprotect(string storedValue);
    (string StoredConfigJson, string PlaintextSecret) GenerateWebhookTriggerConfig();
    string HashWebhookTriggerConfig(string configJson);
    string RedactStepConfig(ActionType actionType, string storedConfigJson);
    string MergeRedactedStepConfig(ActionType actionType, string existingStoredConfigJson, string incomingConfigJson);
    string RedactTriggerConfig(TriggerType triggerType, string storedConfigJson);
}
