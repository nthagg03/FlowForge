using System.Text.Json;
using System.Text.Json.Nodes;
using FlowForge.Models.Enums;
using Microsoft.AspNetCore.DataProtection;

namespace FlowForge.Services.Security;

public class ConfigProtectionService : IConfigProtectionService
{
    public const string EncryptedPrefix = "enc:v1:";
    private const string ProtectorPurpose = "FlowForge.ConfigJson.v1";

    private readonly IDataProtector _protector;

    public ConfigProtectionService(IDataProtectionProvider dataProtectionProvider)
    {
        _protector = dataProtectionProvider.CreateProtector(ProtectorPurpose);
    }

    public string Protect(string plaintext)
    {
        if (plaintext.StartsWith(EncryptedPrefix, StringComparison.Ordinal))
        {
            return plaintext;
        }

        return EncryptedPrefix + _protector.Protect(plaintext);
    }

    public string Unprotect(string storedValue)
    {
        if (!storedValue.StartsWith(EncryptedPrefix, StringComparison.Ordinal))
        {
            return storedValue;
        }

        return _protector.Unprotect(storedValue[EncryptedPrefix.Length..]);
    }

    public string HashWebhookTriggerConfig(string configJson)
    {
        var node = JsonNode.Parse(configJson)?.AsObject()
            ?? throw new InvalidOperationException("Webhook ConfigJson must be a JSON object.");

        var secret = node["secret"]?.GetValue<string>()
            ?? throw new InvalidOperationException("Webhook ConfigJson must contain secret.");

        node.Remove("secret");
        node["secretHash"] = BCrypt.Net.BCrypt.HashPassword(secret);
        return node.ToJsonString();
    }

    public string RedactStepConfig(ActionType actionType, string storedConfigJson)
    {
        var plaintext = Unprotect(storedConfigJson);
        if (actionType != ActionType.CallApi)
        {
            return plaintext;
        }

        try
        {
            if (JsonNode.Parse(plaintext) is not JsonObject obj)
            {
                return plaintext;
            }

            if (obj["headers"] is JsonObject headers)
            {
                foreach (var key in headers.Select(kvp => kvp.Key).ToList())
                {
                    headers[key] = "***";
                }
            }

            return obj.ToJsonString();
        }
        catch (JsonException)
        {
            return plaintext;
        }
    }

    public string RedactTriggerConfig(TriggerType triggerType, string storedConfigJson)
    {
        return triggerType == TriggerType.Webhook
            ? "{\"secret\":\"***\"}"
            : storedConfigJson;
    }
}
