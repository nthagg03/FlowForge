using System.Buffers.Text;
using System.Security.Cryptography;
using System.Text;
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

    public (string StoredConfigJson, string PlaintextSecret) GenerateWebhookTriggerConfig()
    {
        var plaintextSecret = Base64Url.EncodeToString(RandomNumberGenerator.GetBytes(32));
        var sha256Hex = ComputeSha256Hex(plaintextSecret);
        return ($"{{\"secretSha256\":\"{sha256Hex}\"}}", plaintextSecret);
    }

    public string HashWebhookTriggerConfig(string configJson)
    {
        var node = JsonNode.Parse(configJson)?.AsObject()
            ?? throw new InvalidOperationException("Webhook ConfigJson must be a JSON object.");

        var secretKey = node
            .Select(kvp => kvp.Key)
            .FirstOrDefault(k => string.Equals(k, "secret", StringComparison.OrdinalIgnoreCase))
            ?? throw new InvalidOperationException("Webhook ConfigJson must contain secret.");

        var secret = node[secretKey]?.GetValue<string>()
            ?? throw new InvalidOperationException("Webhook ConfigJson must contain secret.");

        node.Remove(secretKey);
        node["secretSha256"] = ComputeSha256Hex(secret);
        return node.ToJsonString();
    }

    private static string ComputeSha256Hex(string value) =>
        Convert.ToHexString(SHA256.HashData(Encoding.UTF8.GetBytes(value)));

    public string RedactStepConfig(ActionType actionType, string storedConfigJson)
    {
        string plaintext;
        try
        {
            plaintext = Unprotect(storedConfigJson);
        }
        catch (CryptographicException)
        {
            return "{\"error\":\"Configuration cannot be decrypted.\"}";
        }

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

            foreach (var key in obj.Select(kvp => kvp.Key).ToList())
            {
                if (string.Equals(key, "headers", StringComparison.OrdinalIgnoreCase) &&
                    obj[key] is JsonObject headers)
                {
                    foreach (var headerKey in headers.Select(kvp => kvp.Key).ToList())
                    {
                        headers[headerKey] = "***";
                    }
                }
                else if (string.Equals(key, "body", StringComparison.OrdinalIgnoreCase) &&
                    obj[key] is not null)
                {
                    obj[key] = "***";
                }
                else if (string.Equals(key, "url", StringComparison.OrdinalIgnoreCase) &&
                    obj[key]?.GetValue<string>() is { } rawUrl)
                {
                    obj[key] = RedactSensitiveQueryParams(rawUrl);
                }
            }

            return obj.ToJsonString();
        }
        catch (JsonException)
        {
            return plaintext;
        }
    }

    public string MergeRedactedStepConfig(
        ActionType actionType,
        string existingStoredConfigJson,
        string incomingConfigJson)
    {
        if (actionType != ActionType.CallApi)
        {
            return incomingConfigJson;
        }

        string existingPlaintext;
        try
        {
            existingPlaintext = Unprotect(existingStoredConfigJson);
        }
        catch (CryptographicException)
        {
            return incomingConfigJson;
        }

        try
        {
            if (JsonNode.Parse(existingPlaintext) is not JsonObject existingObj ||
                JsonNode.Parse(incomingConfigJson) is not JsonObject incomingObj)
            {
                return incomingConfigJson;
            }

            var existingHeadersKey = existingObj.Select(kvp => kvp.Key)
                .FirstOrDefault(k => string.Equals(k, "headers", StringComparison.OrdinalIgnoreCase));
            var existingHeaders = existingHeadersKey is not null ? existingObj[existingHeadersKey] as JsonObject : null;

            foreach (var key in incomingObj.Select(kvp => kvp.Key).ToList())
            {
                if (string.Equals(key, "headers", StringComparison.OrdinalIgnoreCase) &&
                    incomingObj[key] is JsonObject incomingHeaders &&
                    existingHeaders is not null)
                {
                    foreach (var headerKey in incomingHeaders.Select(kvp => kvp.Key).ToList())
                    {
                        if (incomingHeaders[headerKey] is JsonValue val &&
                            val.TryGetValue<string>(out var strVal) &&
                            strVal == "***")
                        {
                            var matchKey = existingHeaders.Select(kvp => kvp.Key)
                                .FirstOrDefault(k => string.Equals(k, headerKey, StringComparison.OrdinalIgnoreCase));
                            if (matchKey is not null && existingHeaders[matchKey] is JsonValue existingVal)
                            {
                                incomingHeaders[headerKey] = existingVal.DeepClone();
                            }
                        }
                    }
                }
                else if (string.Equals(key, "body", StringComparison.OrdinalIgnoreCase) &&
                    incomingObj[key] is JsonValue bodyVal &&
                    bodyVal.TryGetValue<string>(out var bodyStr) &&
                    bodyStr == "***")
                {
                    var existingBodyKey = existingObj.Select(kvp => kvp.Key)
                        .FirstOrDefault(k => string.Equals(k, "body", StringComparison.OrdinalIgnoreCase));
                    if (existingBodyKey is not null && existingObj[existingBodyKey] is JsonValue existingBodyVal)
                    {
                        incomingObj[key] = existingBodyVal.DeepClone();
                    }
                }
                else if (string.Equals(key, "url", StringComparison.OrdinalIgnoreCase) &&
                    incomingObj[key] is JsonValue urlVal &&
                    urlVal.TryGetValue<string>(out var incomingUrl) &&
                    incomingUrl.Contains("***", StringComparison.Ordinal))
                {
                    var existingUrlKey = existingObj.Select(kvp => kvp.Key)
                        .FirstOrDefault(k => string.Equals(k, "url", StringComparison.OrdinalIgnoreCase));
                    if (existingUrlKey is not null &&
                        existingObj[existingUrlKey] is JsonValue existingUrlVal &&
                        existingUrlVal.TryGetValue<string>(out var existingUrl) &&
                        string.Equals(RedactSensitiveQueryParams(existingUrl), incomingUrl, StringComparison.Ordinal))
                    {
                        incomingObj[key] = existingUrlVal.DeepClone();
                    }
                }
            }

            return incomingObj.ToJsonString();
        }
        catch (JsonException)
        {
            return incomingConfigJson;
        }
    }

    public string RedactTriggerConfig(TriggerType triggerType, string storedConfigJson)
    {
        return triggerType == TriggerType.Webhook
            ? "{\"secret\":\"***\"}"
            : storedConfigJson;
    }

    private static string RedactSensitiveQueryParams(string rawUrl)
    {
        if (!Uri.TryCreate(rawUrl, UriKind.Absolute, out var uri) || string.IsNullOrEmpty(uri.Query))
        {
            return rawUrl;
        }

        var parts = uri.Query.TrimStart('?').Split('&', StringSplitOptions.RemoveEmptyEntries);
        var changed = false;

        for (var i = 0; i < parts.Length; i++)
        {
            var eqIdx = parts[i].IndexOf('=');
            if (eqIdx <= 0)
            {
                continue;
            }

            var paramName = Uri.UnescapeDataString(parts[i][..eqIdx]);
            if (IsSensitiveQueryParam(paramName))
            {
                parts[i] = $"{parts[i][..eqIdx]}=***";
                changed = true;
            }
        }

        if (!changed)
        {
            return rawUrl;
        }

        var builder = new UriBuilder(uri) { Query = string.Join('&', parts) };
        return builder.Uri.GetComponents(UriComponents.AbsoluteUri, UriFormat.Unescaped);
    }

    private static bool IsSensitiveQueryParam(string name) =>
        name.Contains("key", StringComparison.OrdinalIgnoreCase) ||
        name.Contains("token", StringComparison.OrdinalIgnoreCase) ||
        name.Contains("secret", StringComparison.OrdinalIgnoreCase) ||
        name.Contains("password", StringComparison.OrdinalIgnoreCase) ||
        name.Contains("auth", StringComparison.OrdinalIgnoreCase) ||
        string.Equals(name, "sig", StringComparison.OrdinalIgnoreCase);
}
