using System.Text;
using System.Text.Json;
using System.Text.Json.Nodes;
using FlowForge.Models.Enums;

namespace FlowForge.Services.ExecutionEngine;

public class CallApiActionHandler : IActionHandler
{
    public const string HttpClientName = "CallApi";
    public static readonly TimeSpan RequestTimeout = TimeSpan.FromSeconds(15);

    private const int MaxResponseBytes = 64 * 1024;
    private const int MaxOutputBodyLength = 1000;
    private const int MaxOutputJsonLength = 4000;

    private readonly IHttpClientFactory _httpClientFactory;
    private readonly ILogger<CallApiActionHandler> _logger;

    public CallApiActionHandler(
        IHttpClientFactory httpClientFactory,
        ILogger<CallApiActionHandler> logger)
    {
        _httpClientFactory = httpClientFactory;
        _logger = logger;
    }

    public ActionType ActionType => ActionType.CallApi;

    public async Task<ActionExecutionResult> ExecuteAsync(string configJson, CancellationToken cancellationToken = default)
    {
        if (string.IsNullOrWhiteSpace(configJson))
        {
            return ActionExecutionResult.Failed("ConfigJson cannot be empty.", isRetryable: false);
        }

        CallApiConfig? config;
        try
        {
            config = JsonSerializer.Deserialize<CallApiConfig>(configJson, ActionJsonSerializerOptions.Default);
        }
        catch (JsonException)
        {
            return ActionExecutionResult.Failed("Invalid configuration JSON.", isRetryable: false);
        }

        if (config is null)
        {
            return ActionExecutionResult.Failed("Configuration is missing.", isRetryable: false);
        }

        if (!TryValidateConfig(config, out var uri, out var httpMethod, out var validationError))
        {
            return ActionExecutionResult.Failed(validationError, isRetryable: false);
        }

        using var request = new HttpRequestMessage(httpMethod, uri);

        if (config.Body is not null)
        {
            request.Content = new StringContent(config.Body, Encoding.UTF8, "application/json");
        }

        if (config.Headers is not null && !TryApplyHeaders(request, config.Headers, out var headerError))
        {
            return ActionExecutionResult.Failed(headerError, isRetryable: false);
        }

        var client = _httpClientFactory.CreateClient(HttpClientName);
        var isSafeToRetryUncertain = IsIdempotentMethod(httpMethod) || HasIdempotencyKeyHeader(config.Headers);

        using var requestCts = CancellationTokenSource.CreateLinkedTokenSource(cancellationToken);
        requestCts.CancelAfter(RequestTimeout);

        try
        {
            using var response = await client.SendAsync(
                request,
                HttpCompletionOption.ResponseHeadersRead,
                requestCts.Token);

            var rawBody = await ReadBoundedResponseBodyAsync(response.Content, requestCts.Token);
            var bodyPreview = rawBody.Length <= MaxOutputBodyLength ? rawBody : rawBody[..MaxOutputBodyLength];
            var statusCode = (int)response.StatusCode;
            var reason = response.ReasonPhrase ?? string.Empty;
            var statusLine = string.IsNullOrEmpty(reason) ? $"{statusCode}" : $"{statusCode} {reason}";
            var output = string.IsNullOrEmpty(bodyPreview) ? statusLine : $"{statusLine}\n{bodyPreview}";
            var outputJson = BuildOutputJson(statusCode, reason, rawBody, bodyPreview);

            _logger.LogInformation(
                "CallApi {Method} to {Host} completed with status {StatusCode}",
                httpMethod.Method,
                uri.Host,
                statusCode);

            if (statusCode is >= 200 and <= 299)
            {
                return ActionExecutionResult.Succeeded(output, outputJson);
            }

            // 429/503 indicate explicit pre-processing rejection (safe to retry).
            // Other 408/5xx outcomes are only retried for idempotent methods or when Idempotency-Key is supplied.
            if (statusCode is 429 or 503 ||
                (isSafeToRetryUncertain && statusCode is 408 or (>= 500 and <= 599)))
            {
                return ActionExecutionResult.Failed(
                    $"HTTP request failed with status {statusLine}.",
                    isRetryable: true,
                    output: output,
                    outputJson: outputJson);
            }

            if (statusCode is >= 300 and <= 399)
            {
                return ActionExecutionResult.Failed(
                    $"HTTP redirects are not allowed (status {statusLine}).",
                    isRetryable: false,
                    output: output,
                    outputJson: outputJson);
            }

            return ActionExecutionResult.Failed(
                $"HTTP request failed with status {statusLine}.",
                isRetryable: false,
                output: output,
                outputJson: outputJson);
        }
        catch (OperationCanceledException)
        {
            if (cancellationToken.IsCancellationRequested)
            {
                throw;
            }

            _logger.LogWarning("CallApi {Method} to {Host} timed out", httpMethod.Method, uri.Host);
            return ActionExecutionResult.Failed(
                isSafeToRetryUncertain
                    ? "HTTP request timed out."
                    : "HTTP request timed out; non-idempotent request not retried without Idempotency-Key.",
                isRetryable: isSafeToRetryUncertain);
        }
        catch (SsrfBlockedException)
        {
            _logger.LogWarning("CallApi {Method} to {Host} was blocked by SSRF protection", httpMethod.Method, uri.Host);
            return ActionExecutionResult.Failed(SsrfProtection.BlockedMessage, isRetryable: false);
        }
        catch (HttpRequestException ex)
        {
            if (SsrfProtection.IsSsrfBlockedException(ex))
            {
                _logger.LogWarning("CallApi {Method} to {Host} was blocked by SSRF protection", httpMethod.Method, uri.Host);
                return ActionExecutionResult.Failed(SsrfProtection.BlockedMessage, isRetryable: false);
            }

            _logger.LogWarning("CallApi {Method} to {Host} failed due to a network error", httpMethod.Method, uri.Host);
            return ActionExecutionResult.Failed(
                isSafeToRetryUncertain
                    ? "HTTP request failed due to a network error."
                    : "HTTP request failed due to a network error; non-idempotent request not retried without Idempotency-Key.",
                isRetryable: isSafeToRetryUncertain);
        }
    }

    private static string BuildOutputJson(int statusCode, string reasonPhrase, string rawBody, string bodyPreview)
    {
        if (!string.IsNullOrWhiteSpace(rawBody))
        {
            try
            {
                var parsed = JsonNode.Parse(rawBody);
                var json = JsonSerializer.Serialize(new { statusCode, reasonPhrase, body = parsed });
                if (json.Length <= MaxOutputJsonLength)
                {
                    return json;
                }
            }
            catch (JsonException)
            {
                // Fall back to bounded plain-text body preview below.
            }
        }

        var fallbackBody = bodyPreview;
        while (true)
        {
            var json = JsonSerializer.Serialize(new { statusCode, reasonPhrase, body = fallbackBody });
            if (json.Length <= MaxOutputJsonLength || fallbackBody.Length == 0)
            {
                return json;
            }

            fallbackBody = fallbackBody[..Math.Max(0, fallbackBody.Length - 200)];
        }
    }

    private static bool IsIdempotentMethod(HttpMethod method) =>
        method == HttpMethod.Get || method == HttpMethod.Put || method == HttpMethod.Delete;

    private static bool HasIdempotencyKeyHeader(Dictionary<string, string>? headers) =>
        headers is not null &&
        headers.Any(kvp =>
            string.Equals(kvp.Key, "Idempotency-Key", StringComparison.OrdinalIgnoreCase) &&
            !string.IsNullOrWhiteSpace(kvp.Value));

    private static bool TryValidateConfig(
        CallApiConfig config,
        out Uri uri,
        out HttpMethod httpMethod,
        out string errorMessage)
    {
        uri = null!;
        httpMethod = null!;

        if (string.IsNullOrWhiteSpace(config.Url) ||
            config.Url.Length > ConfigurationJsonValidator.MaxCallApiUrlLength ||
            !Uri.TryCreate(config.Url, UriKind.Absolute, out var parsedUri) ||
            (parsedUri.Scheme != Uri.UriSchemeHttp && parsedUri.Scheme != Uri.UriSchemeHttps) ||
            !string.IsNullOrEmpty(parsedUri.UserInfo))
        {
            errorMessage = $"Url must be an absolute http or https URL without user information and at most {ConfigurationJsonValidator.MaxCallApiUrlLength} characters.";
            return false;
        }

        if (string.IsNullOrWhiteSpace(config.Method) ||
            !ConfigurationJsonValidator.IsSupportedHttpMethod(config.Method))
        {
            errorMessage = "Method must be one of GET, POST, PUT, PATCH, or DELETE.";
            return false;
        }

        if (config.Body is not null &&
            Encoding.UTF8.GetByteCount(config.Body) > ConfigurationJsonValidator.MaxCallApiBodyBytes)
        {
            errorMessage = $"Request body must not exceed {ConfigurationJsonValidator.MaxCallApiBodyBytes} bytes.";
            return false;
        }

        if (config.Headers is not null)
        {
            if (config.Headers.Count > ConfigurationJsonValidator.MaxCallApiHeaders)
            {
                errorMessage = $"Headers must contain at most {ConfigurationJsonValidator.MaxCallApiHeaders} entries.";
                return false;
            }

            foreach (var (name, value) in config.Headers)
            {
                if (string.IsNullOrWhiteSpace(name) ||
                    name.Length > ConfigurationJsonValidator.MaxCallApiHeaderNameLength ||
                    name.Contains('\r') ||
                    name.Contains('\n'))
                {
                    errorMessage = "Header name is invalid.";
                    return false;
                }

                if (ConfigurationJsonValidator.IsForbiddenCallApiHeader(name))
                {
                    errorMessage = $"Header '{name}' is not allowed.";
                    return false;
                }

                if (value is null ||
                    value.Length > ConfigurationJsonValidator.MaxCallApiHeaderValueLength ||
                    value.Contains('\r') ||
                    value.Contains('\n'))
                {
                    errorMessage = $"Header '{name}' value is invalid or exceeds the maximum allowed length.";
                    return false;
                }
            }
        }

        uri = parsedUri;
        httpMethod = new HttpMethod(config.Method.ToUpperInvariant());
        errorMessage = string.Empty;
        return true;
    }

    private static bool TryApplyHeaders(
        HttpRequestMessage request,
        Dictionary<string, string> headers,
        out string errorMessage)
    {
        foreach (var (name, value) in headers)
        {
            if (request.Headers.TryAddWithoutValidation(name, value))
            {
                continue;
            }

            if (request.Content is not null)
            {
                if (string.Equals(name, "Content-Type", StringComparison.OrdinalIgnoreCase))
                {
                    request.Content.Headers.Remove("Content-Type");
                }

                if (request.Content.Headers.TryAddWithoutValidation(name, value))
                {
                    continue;
                }
            }

            errorMessage = $"Header '{name}' is not supported for this request.";
            return false;
        }

        errorMessage = string.Empty;
        return true;
    }

    private static async Task<string> ReadBoundedResponseBodyAsync(
        HttpContent content,
        CancellationToken cancellationToken)
    {
        await using var stream = await content.ReadAsStreamAsync(cancellationToken);
        var buffer = new byte[MaxResponseBytes];
        var totalRead = 0;

        while (totalRead < MaxResponseBytes)
        {
            var bytesRead = await stream.ReadAsync(
                buffer.AsMemory(totalRead, MaxResponseBytes - totalRead),
                cancellationToken);

            if (bytesRead == 0)
            {
                break;
            }

            totalRead += bytesRead;
        }

        if (totalRead == 0)
        {
            return string.Empty;
        }

        return Encoding.UTF8.GetString(buffer, 0, totalRead);
    }
}
