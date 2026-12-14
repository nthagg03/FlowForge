using System.Net.Mail;
using System.Text;
using System.Text.Json;
using FlowForge.Models.Enums;

namespace FlowForge.Services;

public static class ConfigurationJsonValidator
{
    public const int MaxCallApiUrlLength = 2048;
    public const int MaxCallApiHeaders = 20;
    public const int MaxCallApiHeaderNameLength = 256;
    public const int MaxCallApiHeaderValueLength = 4096;
    public const int MaxCallApiBodyBytes = 64 * 1024;

    private static readonly HashSet<string> ForbiddenCallApiHeaders = new(StringComparer.OrdinalIgnoreCase)
    {
        "Host",
        "Content-Length",
        "Transfer-Encoding",
        "Connection"
    };

    public static bool IsForbiddenCallApiHeader(string headerName) =>
        ForbiddenCallApiHeaders.Contains(headerName);

    public static bool IsSupportedHttpMethod(string method) =>
        method.ToUpperInvariant() is "GET" or "POST" or "PUT" or "PATCH" or "DELETE";

    public static bool TryValidateStep(ActionType actionType, string configJson, out string errorMessage)
    {
        if (!TryReadObject(configJson, out var config, out errorMessage))
        {
            return false;
        }

        if (!Enum.IsDefined(actionType))
        {
            errorMessage = "ActionType is not supported.";
            return false;
        }

        switch (actionType)
        {
            case ActionType.WriteLog:
                return RequireString(config, "message", out errorMessage);

            case ActionType.CallApi:
                if (!RequireString(config, "url", out var url, out errorMessage) ||
                    !Uri.TryCreate(url, UriKind.Absolute, out var uri) ||
                    (uri.Scheme != Uri.UriSchemeHttp && uri.Scheme != Uri.UriSchemeHttps) ||
                    !string.IsNullOrEmpty(uri.UserInfo) ||
                    url.Length > MaxCallApiUrlLength)
                {
                    errorMessage = $"ConfigJson must contain an absolute http or https url without user information and at most {MaxCallApiUrlLength} characters for CallApi.";
                    return false;
                }

                if (!RequireString(config, "method", out var method, out errorMessage) ||
                    !IsSupportedHttpMethod(method))
                {
                    errorMessage = "ConfigJson must contain a supported HTTP method for CallApi.";
                    return false;
                }

                if (config.TryGetProperty("headers", out var headers) &&
                    headers.ValueKind != JsonValueKind.Null)
                {
                    if (!TryValidateCallApiHeaders(headers, out errorMessage))
                    {
                        return false;
                    }
                }

                if (config.TryGetProperty("body", out var body) &&
                    body.ValueKind != JsonValueKind.Null)
                {
                    if (body.ValueKind != JsonValueKind.String)
                    {
                        errorMessage = "body must be a JSON string when provided.";
                        return false;
                    }

                    var bodyValue = body.GetString()!;
                    if (Encoding.UTF8.GetByteCount(bodyValue) > MaxCallApiBodyBytes)
                    {
                        errorMessage = $"body must not exceed {MaxCallApiBodyBytes} bytes.";
                        return false;
                    }
                }

                errorMessage = string.Empty;
                return true;

            case ActionType.SendEmail:
                if (!RequireString(config, "to", out var to, out errorMessage) || !MailAddress.TryCreate(to, out _))
                {
                    errorMessage = "ConfigJson must contain a valid email address in to for SendEmail.";
                    return false;
                }

                return RequireString(config, "subject", out errorMessage) &&
                    RequireString(config, "body", out errorMessage);

            default:
                errorMessage = "ActionType is not supported.";
                return false;
        }
    }

    public static bool TryValidateTrigger(TriggerType triggerType, string configJson, out string errorMessage)
    {
        if (!TryReadObject(configJson, out var config, out errorMessage))
        {
            return false;
        }

        if (!Enum.IsDefined(triggerType))
        {
            errorMessage = "TriggerType is not supported.";
            return false;
        }

        switch (triggerType)
        {
            case TriggerType.Schedule:
                if (!RequireString(config, "cron", out var cron, out errorMessage) || !IsCronExpression(cron))
                {
                    errorMessage = "ConfigJson must contain a five-part cron expression for Schedule.";
                    return false;
                }

                return true;

            case TriggerType.Webhook:
                return RequireString(config, "secret", out errorMessage);

            case TriggerType.Manual:
                errorMessage = string.Empty;
                return true;

            default:
                errorMessage = "TriggerType is not supported.";
                return false;
        }
    }

    private static bool TryReadObject(string configJson, out JsonElement config, out string errorMessage)
    {
        try
        {
            using var document = JsonDocument.Parse(configJson);
            config = document.RootElement.Clone();
        }
        catch (JsonException)
        {
            config = default;
            errorMessage = "ConfigJson must be valid JSON.";
            return false;
        }

        if (config.ValueKind != JsonValueKind.Object)
        {
            errorMessage = "ConfigJson must be a JSON object.";
            return false;
        }

        errorMessage = string.Empty;
        return true;
    }

    private static bool RequireString(JsonElement config, string propertyName, out string value, out string errorMessage)
    {
        if (!config.TryGetProperty(propertyName, out var property) ||
            property.ValueKind != JsonValueKind.String ||
            string.IsNullOrWhiteSpace(property.GetString()))
        {
            value = string.Empty;
            errorMessage = $"ConfigJson must contain a non-empty {propertyName}.";
            return false;
        }

        value = property.GetString()!;
        errorMessage = string.Empty;
        return true;
    }

    private static bool RequireString(JsonElement config, string propertyName, out string errorMessage)
    {
        return RequireString(config, propertyName, out _, out errorMessage);
    }

    private static bool TryValidateCallApiHeaders(JsonElement headers, out string errorMessage)
    {
        if (headers.ValueKind != JsonValueKind.Object)
        {
            errorMessage = "headers must be a JSON object when provided.";
            return false;
        }

        var count = 0;
        foreach (var property in headers.EnumerateObject())
        {
            count++;
            if (count > MaxCallApiHeaders)
            {
                errorMessage = $"headers must contain at most {MaxCallApiHeaders} entries.";
                return false;
            }

            if (string.IsNullOrWhiteSpace(property.Name) ||
                property.Name.Length > MaxCallApiHeaderNameLength ||
                property.Name.Contains('\r') ||
                property.Name.Contains('\n'))
            {
                errorMessage = "Header name is invalid.";
                return false;
            }

            if (IsForbiddenCallApiHeader(property.Name))
            {
                errorMessage = $"Header '{property.Name}' is not allowed.";
                return false;
            }

            if (property.Value.ValueKind != JsonValueKind.String)
            {
                errorMessage = $"Header '{property.Name}' value must be a string.";
                return false;
            }

            var value = property.Value.GetString()!;
            if (value.Length > MaxCallApiHeaderValueLength ||
                value.Contains('\r') ||
                value.Contains('\n'))
            {
                errorMessage = $"Header '{property.Name}' value is invalid or exceeds the maximum allowed length.";
                return false;
            }
        }

        errorMessage = string.Empty;
        return true;
    }

    private static bool IsCronExpression(string cron)
    {
        return cron.Split(' ', StringSplitOptions.RemoveEmptyEntries).Length == 5;
    }
}
