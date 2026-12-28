using FlowForge.Models.DTOs;

namespace FlowForge.Services.Automation;

public interface IWebhookService
{
    Task<WebhookTriggerResponseDto> TriggerAsync(int triggerId, string? providedSecret);
}
