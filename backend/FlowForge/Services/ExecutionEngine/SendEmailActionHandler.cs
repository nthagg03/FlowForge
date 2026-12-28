using System.Net.Sockets;
using System.Text.Json;
using FlowForge.Models.Enums;
using MailKit.Net.Smtp;
using MailKit.Security;
using Microsoft.Extensions.Options;
using MimeKit;

namespace FlowForge.Services.ExecutionEngine;

public class SendEmailActionHandler : IActionHandler
{
    private readonly IEmailSender _emailSender;
    private readonly SmtpOptions _smtpOptions;
    private readonly ILogger<SendEmailActionHandler> _logger;

    public SendEmailActionHandler(
        IEmailSender emailSender,
        IOptions<SmtpOptions> smtpOptions,
        ILogger<SendEmailActionHandler> logger)
    {
        _emailSender = emailSender;
        _smtpOptions = smtpOptions.Value;
        _logger = logger;
    }

    public ActionType ActionType => ActionType.SendEmail;

    public async Task<ActionExecutionResult> ExecuteAsync(string configJson, CancellationToken cancellationToken = default)
    {
        if (string.IsNullOrWhiteSpace(configJson))
        {
            return ActionExecutionResult.Failed("ConfigJson cannot be empty.", isRetryable: false);
        }

        SendEmailConfig? config;
        try
        {
            config = JsonSerializer.Deserialize<SendEmailConfig>(configJson, ActionJsonSerializerOptions.Default);
        }
        catch (JsonException)
        {
            return ActionExecutionResult.Failed("Invalid configuration JSON.", isRetryable: false);
        }

        if (config is null)
        {
            return ActionExecutionResult.Failed("Configuration is missing.", isRetryable: false);
        }

        if (string.IsNullOrWhiteSpace(config.To) || !MailboxAddress.TryParse(config.To, out _))
        {
            return ActionExecutionResult.Failed("A valid recipient email address (To) is required.", isRetryable: false);
        }

        if (string.IsNullOrWhiteSpace(config.Subject))
        {
            return ActionExecutionResult.Failed("Subject is required.", isRetryable: false);
        }

        if (string.IsNullOrWhiteSpace(config.Body))
        {
            return ActionExecutionResult.Failed("Body is required.", isRetryable: false);
        }

        if (string.IsNullOrWhiteSpace(_smtpOptions.Host) ||
            string.IsNullOrWhiteSpace(_smtpOptions.From) ||
            !MailboxAddress.TryParse(_smtpOptions.From, out _))
        {
            return ActionExecutionResult.Failed(
                "SMTP is not configured (set Smtp:Host and Smtp:From).",
                isRetryable: false);
        }

        var timeoutSeconds = Math.Clamp(_smtpOptions.TimeoutSeconds, 1, 60);
        using var requestCts = CancellationTokenSource.CreateLinkedTokenSource(cancellationToken);
        requestCts.CancelAfter(TimeSpan.FromSeconds(timeoutSeconds));

        try
        {
            var messageId = await _emailSender.SendAsync(config.To, config.Subject, config.Body, requestCts.Token);
            _logger.LogInformation("Email sent via SMTP to {To} with subject '{Subject}'", config.To, config.Subject);
            var outputJson = JsonSerializer.Serialize(new { sent = true, to = config.To, messageId });
            return ActionExecutionResult.Succeeded($"Email sent to {config.To}", outputJson);
        }
        catch (OperationCanceledException)
        {
            if (cancellationToken.IsCancellationRequested)
            {
                throw;
            }

            // Do not auto-retry timeouts: SMTP server may have already queued the message.
            _logger.LogWarning("SMTP send to {To} timed out", config.To);
            return ActionExecutionResult.Failed(
                "SMTP request timed out; not retried to avoid duplicate email delivery.",
                isRetryable: false);
        }
        catch (AuthenticationException)
        {
            _logger.LogError("SMTP authentication failed for host {Host}", _smtpOptions.Host);
            return ActionExecutionResult.Failed("SMTP authentication failed.", isRetryable: false);
        }
        catch (SmtpCommandException ex)
        {
            var statusCode = (int)ex.StatusCode;
            var isRetryable = statusCode is >= 400 and < 500;
            _logger.LogWarning("SMTP command failed with status {StatusCode}", statusCode);
            return ActionExecutionResult.Failed($"SMTP server rejected email (status {statusCode}).", isRetryable);
        }
        catch (SocketException)
        {
            // TCP connection failure before delivery is safe to retry.
            _logger.LogWarning("SMTP connection failed due to a network error");
            return ActionExecutionResult.Failed("SMTP connection failed due to a network error.", isRetryable: true);
        }
        catch (Exception ex) when (ex is SmtpProtocolException or IOException)
        {
            // Mid-stream interruption has an uncertain outcome; avoid duplicate emails.
            _logger.LogWarning("SMTP delivery interrupted mid-stream");
            return ActionExecutionResult.Failed(
                "SMTP delivery outcome uncertain due to connection interruption; not retried to avoid duplicate email delivery.",
                isRetryable: false);
        }
    }
}
