using System.Text;
using System.Text.Json;
using FlowForge.Models.Enums;
using FlowForge.Services.ExecutionEngine;
using MimeKit;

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
                return RequireString(config, "message", out var logMessage, out errorMessage) &&
                    (!ExecutionExpressionResolver.ContainsExpression(logMessage) ||
                     ExecutionExpressionResolver.TryValidateSyntax(logMessage, out errorMessage));

            case ActionType.CallApi:
                if (!RequireString(config, "url", out var url, out errorMessage))
                {
                    return false;
                }

                if (ExecutionExpressionResolver.ContainsExpression(url))
                {
                    if (url.Length > MaxCallApiUrlLength)
                    {
                        errorMessage = $"ConfigJson url must be at most {MaxCallApiUrlLength} characters.";
                        return false;
                    }

                    if (!ExecutionExpressionResolver.TryValidateSyntax(url, out errorMessage))
                    {
                        return false;
                    }

                    if (!url.StartsWith("{{", StringComparison.Ordinal) &&
                        !url.StartsWith("http://", StringComparison.OrdinalIgnoreCase) &&
                        !url.StartsWith("https://", StringComparison.OrdinalIgnoreCase))
                    {
                        errorMessage = "ConfigJson url must use http or https scheme.";
                        return false;
                    }
                }
                else if (!Uri.TryCreate(url, UriKind.Absolute, out var uri) ||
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

                if (TryGetPropertyCaseInsensitive(config, "headers", out var headers) &&
                    headers.ValueKind != JsonValueKind.Null)
                {
                    if (!TryValidateCallApiHeaders(headers, out errorMessage))
                    {
                        return false;
                    }
                }

                if (TryGetPropertyCaseInsensitive(config, "body", out var body) &&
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

                    if (ExecutionExpressionResolver.ContainsExpression(bodyValue) &&
                        !ExecutionExpressionResolver.TryValidateSyntax(bodyValue, out errorMessage))
                    {
                        return false;
                    }
                }

                errorMessage = string.Empty;
                return true;

            case ActionType.SendEmail:
                if (!RequireString(config, "to", out var to, out errorMessage))
                {
                    return false;
                }

                if (ExecutionExpressionResolver.ContainsExpression(to))
                {
                    if (!ExecutionExpressionResolver.TryValidateSyntax(to, out errorMessage))
                    {
                        return false;
                    }
                }
                else if (!MailboxAddress.TryParse(to, out _))
                {
                    errorMessage = "ConfigJson must contain a valid email address in to for SendEmail.";
                    return false;
                }

                if (!RequireString(config, "subject", out var subject, out errorMessage) ||
                    (ExecutionExpressionResolver.ContainsExpression(subject) &&
                     !ExecutionExpressionResolver.TryValidateSyntax(subject, out errorMessage)))
                {
                    return false;
                }

                return RequireString(config, "body", out var emailBody, out errorMessage) &&
                    (!ExecutionExpressionResolver.ContainsExpression(emailBody) ||
                     ExecutionExpressionResolver.TryValidateSyntax(emailBody, out errorMessage));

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
                // Secrets are generated server-side (32 random bytes, returned once) so client input is not required.
                errorMessage = string.Empty;
                return true;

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

    private static bool TryGetPropertyCaseInsensitive(JsonElement config, string propertyName, out JsonElement value)
    {
        foreach (var property in config.EnumerateObject())
        {
            if (string.Equals(property.Name, propertyName, StringComparison.OrdinalIgnoreCase))
            {
                value = property.Value;
                return true;
            }
        }

        value = default;
        return false;
    }

    private static bool RequireString(JsonElement config, string propertyName, out string value, out string errorMessage)
    {
        if (!TryGetPropertyCaseInsensitive(config, propertyName, out var property) ||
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

            if (ExecutionExpressionResolver.ContainsExpression(value) &&
                !ExecutionExpressionResolver.TryValidateSyntax(value, out errorMessage))
            {
                return false;
            }
        }

        errorMessage = string.Empty;
        return true;
    }

    private static bool IsCronExpression(string cron)
    {
        var parts = cron.Split(' ', StringSplitOptions.RemoveEmptyEntries);
        if (parts.Length != 5)
        {
            return false;
        }

        return IsValidCronField(parts[0], 0, 59) &&  // minute
            IsValidCronField(parts[1], 0, 23) &&     // hour
            IsValidCronField(parts[2], 1, 31) &&     // day of month
            IsValidCronField(parts[3], 1, 12) &&     // month
            IsValidCronField(parts[4], 0, 7);        // day of week (0 and 7 = Sunday)
    }

    private static bool IsValidCronField(string field, int min, int max)
    {
        foreach (var segment in field.Split(','))
        {
            if (string.IsNullOrEmpty(segment))
            {
                return false;
            }

            var stepParts = segment.Split('/');
            if (stepParts.Length > 2)
            {
                return false;
            }

            if (stepParts.Length == 2 && (!int.TryParse(stepParts[1], out var step) || step < 1 || step > max))
            {
                return false;
            }

            var rangePart = stepParts[0];
            if (rangePart == "*")
            {
                continue;
            }

            var bounds = rangePart.Split('-');
            if (bounds.Length == 1)
            {
                if (!int.TryParse(bounds[0], out var value) || value < min || value > max)
                {
                    return false;
                }
            }
            else if (bounds.Length == 2)
            {
                if (!int.TryParse(bounds[0], out var start) ||
                    !int.TryParse(bounds[1], out var end) ||
                    start < min || end > max || start > end)
                {
                    return false;
                }
            }
            else
            {
                return false;
            }
        }

        return true;
    }
}
