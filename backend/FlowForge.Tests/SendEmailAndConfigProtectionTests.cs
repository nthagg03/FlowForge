using System.Net;
using System.Net.Sockets;
using System.Text;
using FlowForge.Models.Enums;
using FlowForge.Services;
using FlowForge.Services.ExecutionEngine;
using FlowForge.Services.Security;
using MailKit.Net.Smtp;
using MailKit.Security;
using Microsoft.AspNetCore.DataProtection;
using Microsoft.Extensions.Logging.Abstractions;
using Microsoft.Extensions.Options;
using Moq;

namespace FlowForge.Tests;

public class SendEmailAndConfigProtectionTests
{
    [Fact]
    public async Task SendEmailActionHandler_WhenSmtpNotConfigured_FailsNonRetryable()
    {
        var options = Options.Create(new SmtpOptions { Host = "", From = "" });
        var handler = new SendEmailActionHandler(
            Mock.Of<IEmailSender>(),
            options,
            NullLogger<SendEmailActionHandler>.Instance);

        var result = await handler.ExecuteAsync("{\"to\":\"user@example.com\",\"subject\":\"Hi\",\"body\":\"Hello\"}");

        Assert.False(result.Success);
        Assert.False(result.IsRetryable);
        Assert.Contains("SMTP is not configured", result.ErrorMessage);
    }

    [Fact]
    public async Task SendEmailActionHandler_InvalidRecipientEmail_FailsNonRetryable()
    {
        var options = Options.Create(new SmtpOptions { Host = "localhost", From = "noreply@flowforge.local" });
        var handler = new SendEmailActionHandler(
            Mock.Of<IEmailSender>(),
            options,
            NullLogger<SendEmailActionHandler>.Instance);

        var result = await handler.ExecuteAsync("{\"to\":\"not-an-email\",\"subject\":\"Hi\",\"body\":\"Hello\"}");

        Assert.False(result.Success);
        Assert.False(result.IsRetryable);
    }

    [Fact]
    public async Task SendEmailActionHandler_TransientSmtpError_IsRetryable()
    {
        var sender = new Mock<IEmailSender>();
        sender
            .Setup(s => s.SendAsync(It.IsAny<string>(), It.IsAny<string>(), It.IsAny<string>(), It.IsAny<CancellationToken>()))
            .ThrowsAsync(new SmtpCommandException(SmtpErrorCode.MessageNotAccepted, SmtpStatusCode.MailboxBusy, "Try again"));

        var options = Options.Create(new SmtpOptions { Host = "smtp.local", From = "noreply@flowforge.local" });
        var handler = new SendEmailActionHandler(sender.Object, options, NullLogger<SendEmailActionHandler>.Instance);

        var result = await handler.ExecuteAsync("{\"to\":\"user@example.com\",\"subject\":\"Hi\",\"body\":\"Hello\"}");

        Assert.False(result.Success);
        Assert.True(result.IsRetryable);
    }

    [Fact]
    public async Task SendEmailActionHandler_AuthFailure_IsNonRetryable()
    {
        var sender = new Mock<IEmailSender>();
        sender
            .Setup(s => s.SendAsync(It.IsAny<string>(), It.IsAny<string>(), It.IsAny<string>(), It.IsAny<CancellationToken>()))
            .ThrowsAsync(new AuthenticationException("Bad credentials"));

        var options = Options.Create(new SmtpOptions { Host = "smtp.local", From = "noreply@flowforge.local" });
        var handler = new SendEmailActionHandler(sender.Object, options, NullLogger<SendEmailActionHandler>.Instance);

        var result = await handler.ExecuteAsync("{\"to\":\"user@example.com\",\"subject\":\"Hi\",\"body\":\"Hello\"}");

        Assert.False(result.Success);
        Assert.False(result.IsRetryable);
    }

    [Fact]
    public async Task SendEmailActionHandler_TimeoutOrMidStreamIo_IsNonRetryableToPreventDuplicateEmail()
    {
        var timeoutSender = new Mock<IEmailSender>();
        timeoutSender
            .Setup(s => s.SendAsync(It.IsAny<string>(), It.IsAny<string>(), It.IsAny<string>(), It.IsAny<CancellationToken>()))
            .ThrowsAsync(new OperationCanceledException("SMTP timed out"));

        var ioSender = new Mock<IEmailSender>();
        ioSender
            .Setup(s => s.SendAsync(It.IsAny<string>(), It.IsAny<string>(), It.IsAny<string>(), It.IsAny<CancellationToken>()))
            .ThrowsAsync(new IOException("Connection reset after DATA"));

        var options = Options.Create(new SmtpOptions { Host = "smtp.local", From = "noreply@flowforge.local" });

        var timeoutResult = await new SendEmailActionHandler(timeoutSender.Object, options, NullLogger<SendEmailActionHandler>.Instance)
            .ExecuteAsync("{\"to\":\"user@example.com\",\"subject\":\"Hi\",\"body\":\"Hello\"}");
        var ioResult = await new SendEmailActionHandler(ioSender.Object, options, NullLogger<SendEmailActionHandler>.Instance)
            .ExecuteAsync("{\"to\":\"user@example.com\",\"subject\":\"Hi\",\"body\":\"Hello\"}");

        Assert.False(timeoutResult.Success);
        Assert.False(timeoutResult.IsRetryable);
        Assert.False(ioResult.Success);
        Assert.False(ioResult.IsRetryable);
    }

    [Fact]
    public async Task SendEmailActionHandler_SocketConnectFailure_IsRetryable()
    {
        var sender = new Mock<IEmailSender>();
        sender
            .Setup(s => s.SendAsync(It.IsAny<string>(), It.IsAny<string>(), It.IsAny<string>(), It.IsAny<CancellationToken>()))
            .ThrowsAsync(new SocketException((int)SocketError.ConnectionRefused));

        var options = Options.Create(new SmtpOptions { Host = "smtp.local", From = "noreply@flowforge.local" });
        var handler = new SendEmailActionHandler(sender.Object, options, NullLogger<SendEmailActionHandler>.Instance);

        var result = await handler.ExecuteAsync("{\"to\":\"user@example.com\",\"subject\":\"Hi\",\"body\":\"Hello\"}");

        Assert.False(result.Success);
        Assert.True(result.IsRetryable);
    }

    [Fact]
    public async Task MailKitEmailSender_SendsRealSmtpMessageToLocalServer()
    {
        await using var smtpServer = new LocalTestSmtpServer();
        var options = Options.Create(new SmtpOptions
        {
            Host = "127.0.0.1",
            Port = smtpServer.Port,
            UseSsl = false,
            From = "noreply@flowforge.local",
            TimeoutSeconds = 10
        });

        var sender = new MailKitEmailSender(options);
        var handler = new SendEmailActionHandler(sender, options, NullLogger<SendEmailActionHandler>.Instance);

        var result = await handler.ExecuteAsync(
            "{\"to\":\"ops@example.com\",\"subject\":\"FlowForge Alert\",\"body\":\"Real SMTP body\"}");

        Assert.True(result.Success, result.ErrorMessage);
        Assert.Contains("ops@example.com", result.Output);
        Assert.Contains("ops@example.com", smtpServer.LastTranscript);
        Assert.Contains("FlowForge Alert", smtpServer.LastTranscript);
        Assert.Contains("Real SMTP body", smtpServer.LastTranscript);
    }

    [Fact]
    public void ConfigProtectionService_EncryptsDecryptsRedactsAndHashesWebhookSecret()
    {
        var provider = new EphemeralDataProtectionProvider();
        var sut = new ConfigProtectionService(provider);

        var rawCallApi = "{\"url\":\"https://api.example.com\",\"method\":\"POST\",\"headers\":{\"Authorization\":\"Bearer secret-token\"}}";
        var encrypted = sut.Protect(rawCallApi);

        Assert.StartsWith(ConfigProtectionService.EncryptedPrefix, encrypted);
        Assert.DoesNotContain("secret-token", encrypted);
        Assert.Equal(rawCallApi, sut.Unprotect(encrypted));
        Assert.Equal("{\"plain\":true}", sut.Unprotect("{\"plain\":true}"));

        var redacted = sut.RedactStepConfig(ActionType.CallApi, encrypted);
        Assert.DoesNotContain("secret-token", redacted);
        Assert.Contains("\"Authorization\":\"***\"", redacted);

        var (generatedConfig, generatedSecret) = sut.GenerateWebhookTriggerConfig();
        Assert.False(string.IsNullOrWhiteSpace(generatedSecret));
        Assert.True(generatedSecret.Length >= 40);
        Assert.DoesNotContain(generatedSecret, generatedConfig);
        Assert.Contains("\"secretSha256\":\"", generatedConfig);
        Assert.Equal("{\"secret\":\"***\"}", sut.RedactTriggerConfig(TriggerType.Webhook, generatedConfig));

        var hashedWebhook = sut.HashWebhookTriggerConfig("{\"secret\":\"my-hook-secret\"}");
        Assert.DoesNotContain("my-hook-secret", hashedWebhook);
        Assert.Contains("\"secretSha256\":\"", hashedWebhook);
        Assert.Equal("{\"secret\":\"***\"}", sut.RedactTriggerConfig(TriggerType.Webhook, hashedWebhook));
    }

    [Fact]
    public void ConfigProtectionService_CaseInsensitiveHeadersAndBody_RedactedAndCorruptedPayloadDoesNotThrow()
    {
        var sut = new ConfigProtectionService(new EphemeralDataProtectionProvider());
        var otherKeySut = new ConfigProtectionService(new EphemeralDataProtectionProvider());

        var raw = "{\"Url\":\"https://api.example.com\",\"Method\":\"POST\",\"Headers\":{\"X-Api-Key\":\"secret-1\"},\"Body\":\"secret-payload\"}";
        var encrypted = sut.Protect(raw);

        var redacted = sut.RedactStepConfig(ActionType.CallApi, encrypted);
        Assert.DoesNotContain("secret-1", redacted);
        Assert.DoesNotContain("secret-payload", redacted);
        Assert.Contains("\"X-Api-Key\":\"***\"", redacted);
        Assert.Contains("\"Body\":\"***\"", redacted);

        var corruptedResult = otherKeySut.RedactStepConfig(ActionType.CallApi, encrypted);
        Assert.Contains("cannot be decrypted", corruptedResult);
    }

    [Fact]
    public void ConfigProtectionService_RedactsSensitiveQueryParamsInCallApiUrl()
    {
        var sut = new ConfigProtectionService(new EphemeralDataProtectionProvider());
        var raw = "{\"url\":\"https://api.example.com/hook?api_key=secret123&token=abc&mode=fast\",\"method\":\"GET\"}";
        var encrypted = sut.Protect(raw);

        var redacted = sut.RedactStepConfig(ActionType.CallApi, encrypted);

        Assert.DoesNotContain("secret123", redacted);
        Assert.DoesNotContain("token=abc", redacted);
        Assert.Contains("api_key=***", redacted);
        Assert.Contains("token=***", redacted);
        Assert.Contains("mode=fast", redacted);
    }

    [Fact]
    public void ConfigurationJsonValidator_CaseInsensitiveCallApiHeaders_RejectsForbiddenHeader()
    {
        var valid = ConfigurationJsonValidator.TryValidateStep(
            ActionType.CallApi,
            "{\"Url\":\"https://example.com\",\"Method\":\"GET\",\"Headers\":{\"Host\":\"evil.com\"}}",
            out var error);

        Assert.False(valid);
        Assert.Contains("Host", error);
    }

    [Theory]
    [InlineData("*/1 * * * *", true)]
    [InlineData("0 9 * * 1-5", true)]
    [InlineData("0,30 8-18 * * 0", true)]
    [InlineData("a b c d e", false)]
    [InlineData("99 99 99 99 99", false)]
    [InlineData("*/0 * * * *", false)]
    [InlineData("* * * *", false)]
    public void ConfigurationJsonValidator_ScheduleCron_ValidatesFieldBounds(string cron, bool expectedValid)
    {
        var actual = ConfigurationJsonValidator.TryValidateTrigger(
            TriggerType.Schedule,
            $"{{\"cron\":\"{cron}\"}}",
            out _);

        Assert.Equal(expectedValid, actual);
    }
}

/// <summary>
/// Minimal in-process SMTP server for verifying real MailKit wire delivery without external SMTP credentials.
/// </summary>
internal sealed class LocalTestSmtpServer : IAsyncDisposable
{
    private readonly TcpListener _listener;
    private readonly CancellationTokenSource _cts = new();
    private readonly Task _acceptLoop;
    private string _lastTranscript = string.Empty;

    public int Port => ((IPEndPoint)_listener.LocalEndpoint).Port;
    public string LastTranscript => _lastTranscript;

    public LocalTestSmtpServer()
    {
        _listener = new TcpListener(IPAddress.Loopback, 0);
        _listener.Start();
        _acceptLoop = Task.Run(AcceptLoopAsync);
    }

    private async Task AcceptLoopAsync()
    {
        while (!_cts.IsCancellationRequested)
        {
            try
            {
                using var client = await _listener.AcceptTcpClientAsync(_cts.Token);
                using var stream = client.GetStream();
                using var reader = new StreamReader(stream, Encoding.ASCII);
                using var writer = new StreamWriter(stream, Encoding.ASCII) { AutoFlush = true, NewLine = "\r\n" };

                var transcript = new StringBuilder();
                await writer.WriteLineAsync("220 localhost FlowForge-Test-SMTP");

                while (await reader.ReadLineAsync(_cts.Token) is { } line)
                {
                    transcript.AppendLine(line);
                    if (line.StartsWith("EHLO", StringComparison.OrdinalIgnoreCase) ||
                        line.StartsWith("HELO", StringComparison.OrdinalIgnoreCase))
                    {
                        await writer.WriteLineAsync("250 localhost");
                    }
                    else if (line.StartsWith("MAIL FROM:", StringComparison.OrdinalIgnoreCase) ||
                             line.StartsWith("RCPT TO:", StringComparison.OrdinalIgnoreCase))
                    {
                        await writer.WriteLineAsync("250 OK");
                    }
                    else if (line.Equals("DATA", StringComparison.OrdinalIgnoreCase))
                    {
                        await writer.WriteLineAsync("354 End data with <CR><LF>.<CR><LF>");
                        while (await reader.ReadLineAsync(_cts.Token) is { } dataLine && dataLine != ".")
                        {
                            transcript.AppendLine(dataLine);
                        }
                        await writer.WriteLineAsync("250 Message accepted");
                    }
                    else if (line.Equals("QUIT", StringComparison.OrdinalIgnoreCase))
                    {
                        await writer.WriteLineAsync("221 Bye");
                        break;
                    }
                    else
                    {
                        await writer.WriteLineAsync("250 OK");
                    }
                }

                _lastTranscript = transcript.ToString();
            }
            catch (OperationCanceledException)
            {
                break;
            }
            catch (ObjectDisposedException)
            {
                break;
            }
        }
    }

    public async ValueTask DisposeAsync()
    {
        _cts.Cancel();
        _listener.Stop();
        try { await _acceptLoop; } catch { }
        _cts.Dispose();
    }
}
