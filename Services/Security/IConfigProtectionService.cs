using FlowForge.Models.Enums;

namespace FlowForge.Services.Security;

public interface IConfigProtectionService
{
    string Protect(string plaintext);
    string Unprotect(string storedValue);
    string HashWebhookTriggerConfig(string configJson);
    string RedactStepConfig(ActionType actionType, string storedConfigJson);
    string RedactTriggerConfig(TriggerType triggerType, string storedConfigJson);
}
