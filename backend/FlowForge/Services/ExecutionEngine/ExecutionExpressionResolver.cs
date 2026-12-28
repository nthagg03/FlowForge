using System.Text;
using System.Text.Json;
using System.Text.Json.Nodes;
using System.Text.RegularExpressions;
using FlowForge.Models.Enums;

namespace FlowForge.Services.ExecutionEngine;

/// <summary>
/// Per-execution context storing structured JSON outputs of succeeded steps only.
/// Never shared across executions.
/// </summary>
public sealed class WorkflowExecutionContext
{
    private readonly Dictionary<int, JsonElement> _stepOutputs = [];

    public void RecordStepOutput(int stepNumber, string? outputJson)
    {
        if (stepNumber <= 0 || string.IsNullOrWhiteSpace(outputJson))
        {
            return;
        }

        try
        {
            using var doc = JsonDocument.Parse(outputJson);
            _stepOutputs[stepNumber] = doc.RootElement.Clone();
        }
        catch (JsonException)
        {
            // Ignore malformed JSON outputs so they cannot be referenced downstream.
        }
    }

    public bool TryGetStepOutput(int stepNumber, out JsonElement output) =>
        _stepOutputs.TryGetValue(stepNumber, out output);
}

public static partial class ExecutionExpressionResolver
{
    private const int MaxEmailToLength = 320;
    private const int MaxEmailSubjectLength = 998;

    [GeneratedRegex(@"^steps\.([1-9]\d*)\.output(?:\.([A-Za-z0-9_]+(?:\.[A-Za-z0-9_]+)*))?$", RegexOptions.CultureInvariant)]
    private static partial Regex ExpressionPattern();

    // Only '{{' introduces an expression or '\{{' escape; standalone '}}' (e.g. nested JSON) is plain text.
    public static bool ContainsExpression(string value) =>
        value.Contains("{{", StringComparison.Ordinal);

    public static bool TryValidateSyntax(string value, out string errorMessage)
    {
        var cursor = 0;
        while (cursor < value.Length)
        {
            var openIdx = value.IndexOf("{{", cursor, StringComparison.Ordinal);
            if (openIdx < 0)
            {
                break;
            }

            // Escaped literal '\{{'
            if (openIdx > 0 && value[openIdx - 1] == '\\')
            {
                cursor = openIdx + 2;
                continue;
            }

            var closeIdx = value.IndexOf("}}", openIdx + 2, StringComparison.Ordinal);
            if (closeIdx < 0)
            {
                errorMessage = "Unclosed '{{' in expression template.";
                return false;
            }

            var expr = value[(openIdx + 2)..closeIdx].Trim();
            if (!ExpressionPattern().IsMatch(expr))
            {
                errorMessage = $"Invalid expression syntax '{{{{{expr}}}}}'. Expected '{{{{steps.<N>.output(.path)?}}}}'.";
                return false;
            }

            cursor = closeIdx + 2;
        }

        errorMessage = string.Empty;
        return true;
    }

    public static bool TryResolveStepConfig(
        ActionType actionType,
        string configJson,
        int currentStepNumber,
        WorkflowExecutionContext context,
        out string resolvedConfigJson,
        out string errorMessage)
    {
        resolvedConfigJson = configJson;
        errorMessage = string.Empty;

        JsonObject? obj;
        try
        {
            obj = JsonNode.Parse(configJson) as JsonObject;
        }
        catch (JsonException)
        {
            // Let the action handler produce its standard invalid-JSON error.
            return true;
        }

        if (obj is null)
        {
            return true;
        }

        var changed = false;

        switch (actionType)
        {
            case ActionType.WriteLog:
                if (!TryResolveObjectField(obj, "message", currentStepNumber, context, ref changed, out errorMessage))
                {
                    return false;
                }
                break;

            case ActionType.CallApi:
                if (!TryResolveObjectField(obj, "url", currentStepNumber, context, ref changed, out errorMessage) ||
                    !TryResolveObjectField(obj, "body", currentStepNumber, context, ref changed, out errorMessage) ||
                    !TryResolveHeaders(obj, currentStepNumber, context, ref changed, out errorMessage))
                {
                    return false;
                }

                if (changed && !ValidateResolvedCallApiBounds(obj, out errorMessage))
                {
                    return false;
                }
                break;

            case ActionType.SendEmail:
                if (!TryResolveObjectField(obj, "to", currentStepNumber, context, ref changed, out errorMessage) ||
                    !TryResolveObjectField(obj, "subject", currentStepNumber, context, ref changed, out errorMessage) ||
                    !TryResolveObjectField(obj, "body", currentStepNumber, context, ref changed, out errorMessage))
                {
                    return false;
                }

                if (changed && !ValidateResolvedSendEmailBounds(obj, out errorMessage))
                {
                    return false;
                }
                break;
        }

        if (changed)
        {
            resolvedConfigJson = obj.ToJsonString();
        }

        return true;
    }

    private static bool TryResolveObjectField(
        JsonObject obj,
        string propertyName,
        int currentStepNumber,
        WorkflowExecutionContext context,
        ref bool changed,
        out string errorMessage)
    {
        var key = obj.Select(kvp => kvp.Key)
            .FirstOrDefault(k => string.Equals(k, propertyName, StringComparison.OrdinalIgnoreCase));

        if (key is null || obj[key] is not JsonValue val || !val.TryGetValue<string>(out var raw) || !ContainsExpression(raw))
        {
            errorMessage = string.Empty;
            return true;
        }

        if (!TryResolveTemplate(raw, currentStepNumber, context, out var resolved, out errorMessage))
        {
            return false;
        }

        obj[key] = resolved;
        changed = true;
        return true;
    }

    private static bool TryResolveHeaders(
        JsonObject obj,
        int currentStepNumber,
        WorkflowExecutionContext context,
        ref bool changed,
        out string errorMessage)
    {
        var headersKey = obj.Select(kvp => kvp.Key)
            .FirstOrDefault(k => string.Equals(k, "headers", StringComparison.OrdinalIgnoreCase));

        if (headersKey is null || obj[headersKey] is not JsonObject headers)
        {
            errorMessage = string.Empty;
            return true;
        }

        foreach (var headerKey in headers.Select(kvp => kvp.Key).ToList())
        {
            if (headers[headerKey] is not JsonValue val || !val.TryGetValue<string>(out var raw) || !ContainsExpression(raw))
            {
                continue;
            }

            if (!TryResolveTemplate(raw, currentStepNumber, context, out var resolved, out errorMessage))
            {
                return false;
            }

            headers[headerKey] = resolved;
            changed = true;
        }

        errorMessage = string.Empty;
        return true;
    }

    private static bool TryResolveTemplate(
        string template,
        int currentStepNumber,
        WorkflowExecutionContext context,
        out string resolved,
        out string errorMessage)
    {
        var sb = new StringBuilder(template.Length);
        var cursor = 0;

        while (cursor < template.Length)
        {
            var openIdx = template.IndexOf("{{", cursor, StringComparison.Ordinal);
            if (openIdx < 0)
            {
                sb.Append(template, cursor, template.Length - cursor);
                break;
            }

            // Escaped literal '\{{' -> emit '{{' without the backslash.
            if (openIdx > 0 && template[openIdx - 1] == '\\')
            {
                sb.Append(template, cursor, openIdx - 1 - cursor);
                sb.Append("{{");
                cursor = openIdx + 2;
                continue;
            }

            sb.Append(template, cursor, openIdx - cursor);

            var closeIdx = template.IndexOf("}}", openIdx + 2, StringComparison.Ordinal);
            if (closeIdx < 0)
            {
                resolved = string.Empty;
                errorMessage = "Unclosed '{{' in expression template.";
                return false;
            }

            var expr = template[(openIdx + 2)..closeIdx].Trim();
            if (!TryEvaluateExpression(expr, currentStepNumber, context, out var valueText, out errorMessage))
            {
                resolved = string.Empty;
                return false;
            }

            sb.Append(valueText);
            cursor = closeIdx + 2;
        }

        resolved = sb.ToString();
        errorMessage = string.Empty;
        return true;
    }

    private static bool TryEvaluateExpression(
        string expr,
        int currentStepNumber,
        WorkflowExecutionContext context,
        out string valueText,
        out string errorMessage)
    {
        valueText = string.Empty;
        var match = ExpressionPattern().Match(expr);
        if (!match.Success)
        {
            errorMessage = $"Invalid expression syntax '{{{{{expr}}}}}'. Expected '{{{{steps.<N>.output(.path)?}}}}'.";
            return false;
        }

        if (!int.TryParse(match.Groups[1].Value, out var stepNumber) || stepNumber < 1)
        {
            errorMessage = $"Invalid step number in expression '{{{{{expr}}}}}'.";
            return false;
        }

        if (stepNumber >= currentStepNumber)
        {
            errorMessage = $"Expression '{{{{{expr}}}}}' cannot reference current or future step {stepNumber}.";
            return false;
        }

        if (!context.TryGetStepOutput(stepNumber, out var rootOutput))
        {
            errorMessage = $"Output for step {stepNumber} is not available (step did not run or did not succeed).";
            return false;
        }

        var pathText = match.Groups[2].Value;
        var current = rootOutput;

        if (!string.IsNullOrEmpty(pathText))
        {
            var segments = pathText.Split('.');
            if (!TryWalkPath(rootOutput, segments, out current))
            {
                // Ergonomic shorthand: allow {{steps.1.output.exchangeRate}} for CallApi JSON body objects.
                if (rootOutput.ValueKind == JsonValueKind.Object &&
                    TryGetPropertyCaseInsensitive(rootOutput, "body", out var bodyElem) &&
                    bodyElem.ValueKind == JsonValueKind.Object &&
                    TryWalkPath(bodyElem, segments, out current))
                {
                    // Resolved via output.body shorthand.
                }
                else
                {
                    errorMessage = $"Path '{pathText}' was not found in output of step {stepNumber}.";
                    return false;
                }
            }
        }

        if (current.ValueKind == JsonValueKind.Null)
        {
            errorMessage = $"Expression '{{{{{expr}}}}}' resolved to null.";
            return false;
        }

        valueText = current.ValueKind == JsonValueKind.String
            ? current.GetString() ?? string.Empty
            : current.GetRawText();
        errorMessage = string.Empty;
        return true;
    }

    private static bool TryWalkPath(JsonElement start, string[] segments, out JsonElement result)
    {
        var current = start;
        foreach (var segment in segments)
        {
            if (current.ValueKind == JsonValueKind.Object)
            {
                if (!TryGetPropertyCaseInsensitive(current, segment, out current))
                {
                    result = default;
                    return false;
                }
            }
            else if (current.ValueKind == JsonValueKind.Array && int.TryParse(segment, out var index) && index >= 0)
            {
                if (index >= current.GetArrayLength())
                {
                    result = default;
                    return false;
                }

                current = current[index];
            }
            else
            {
                result = default;
                return false;
            }
        }

        result = current;
        return true;
    }

    private static bool TryGetPropertyCaseInsensitive(JsonElement obj, string name, out JsonElement value)
    {
        foreach (var property in obj.EnumerateObject())
        {
            if (string.Equals(property.Name, name, StringComparison.OrdinalIgnoreCase))
            {
                value = property.Value;
                return true;
            }
        }

        value = default;
        return false;
    }

    private static bool ValidateResolvedCallApiBounds(JsonObject obj, out string errorMessage)
    {
        var urlKey = obj.Select(kvp => kvp.Key)
            .FirstOrDefault(k => string.Equals(k, "url", StringComparison.OrdinalIgnoreCase));
        if (urlKey is not null && obj[urlKey] is JsonValue urlVal && urlVal.TryGetValue<string>(out var url))
        {
            if (url.Length > ConfigurationJsonValidator.MaxCallApiUrlLength)
            {
                errorMessage = $"Resolved URL exceeds {ConfigurationJsonValidator.MaxCallApiUrlLength} characters.";
                return false;
            }
        }

        var bodyKey = obj.Select(kvp => kvp.Key)
            .FirstOrDefault(k => string.Equals(k, "body", StringComparison.OrdinalIgnoreCase));
        if (bodyKey is not null && obj[bodyKey] is JsonValue bodyVal && bodyVal.TryGetValue<string>(out var body))
        {
            if (Encoding.UTF8.GetByteCount(body) > ConfigurationJsonValidator.MaxCallApiBodyBytes)
            {
                errorMessage = $"Resolved request body exceeds {ConfigurationJsonValidator.MaxCallApiBodyBytes} bytes.";
                return false;
            }
        }

        var headersKey = obj.Select(kvp => kvp.Key)
            .FirstOrDefault(k => string.Equals(k, "headers", StringComparison.OrdinalIgnoreCase));
        if (headersKey is not null && obj[headersKey] is JsonObject headers)
        {
            foreach (var (name, node) in headers)
            {
                if (node is JsonValue hv && hv.TryGetValue<string>(out var headerValue))
                {
                    if (headerValue.Length > ConfigurationJsonValidator.MaxCallApiHeaderValueLength ||
                        headerValue.Contains('\r') ||
                        headerValue.Contains('\n'))
                    {
                        errorMessage = $"Resolved header '{name}' value is invalid or exceeds the maximum allowed length.";
                        return false;
                    }
                }
            }
        }

        errorMessage = string.Empty;
        return true;
    }

    private static bool ValidateResolvedSendEmailBounds(JsonObject obj, out string errorMessage)
    {
        var toKey = obj.Select(kvp => kvp.Key)
            .FirstOrDefault(k => string.Equals(k, "to", StringComparison.OrdinalIgnoreCase));
        if (toKey is not null && obj[toKey] is JsonValue toVal && toVal.TryGetValue<string>(out var to))
        {
            if (string.IsNullOrWhiteSpace(to) || to.Length > MaxEmailToLength || to.Contains('\r') || to.Contains('\n'))
            {
                errorMessage = "Resolved recipient email address is invalid or exceeds the maximum allowed length.";
                return false;
            }
        }

        var subjectKey = obj.Select(kvp => kvp.Key)
            .FirstOrDefault(k => string.Equals(k, "subject", StringComparison.OrdinalIgnoreCase));
        if (subjectKey is not null && obj[subjectKey] is JsonValue subjectVal && subjectVal.TryGetValue<string>(out var subject))
        {
            if (string.IsNullOrWhiteSpace(subject) || subject.Length > MaxEmailSubjectLength || subject.Contains('\r') || subject.Contains('\n'))
            {
                errorMessage = "Resolved email subject is invalid or exceeds the maximum allowed length.";
                return false;
            }
        }

        var bodyKey = obj.Select(kvp => kvp.Key)
            .FirstOrDefault(k => string.Equals(k, "body", StringComparison.OrdinalIgnoreCase));
        if (bodyKey is not null && obj[bodyKey] is JsonValue bodyVal && bodyVal.TryGetValue<string>(out var body))
        {
            if (Encoding.UTF8.GetByteCount(body) > ConfigurationJsonValidator.MaxCallApiBodyBytes)
            {
                errorMessage = $"Resolved email body exceeds {ConfigurationJsonValidator.MaxCallApiBodyBytes} bytes.";
                return false;
            }
        }

        errorMessage = string.Empty;
        return true;
    }
}
