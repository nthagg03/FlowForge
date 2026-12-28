namespace FlowForge.Services.ExecutionEngine;

public interface IEmailSender
{
    Task<string?> SendAsync(string to, string subject, string body, CancellationToken cancellationToken = default);
}
