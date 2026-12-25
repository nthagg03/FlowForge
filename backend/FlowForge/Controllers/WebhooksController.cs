using FlowForge.Models.DTOs;
using FlowForge.Services.Automation;
using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Mvc;

namespace FlowForge.Controllers;

[AllowAnonymous]
[ApiController]
[Route("api/webhooks")]
public class WebhooksController : ControllerBase
{
    private readonly IWebhookService _webhookService;

    public WebhooksController(IWebhookService webhookService)
    {
        _webhookService = webhookService;
    }

    /// <summary>
    /// POST /api/webhooks/{triggerId}
    /// Public webhook endpoint authenticated via the X-Webhook-Secret header.
    /// Enqueues workflow execution in Hangfire and returns 202 Accepted.
    /// </summary>
    [HttpPost("{triggerId:int}")]
    public async Task<ActionResult<WebhookTriggerResponseDto>> InvokeWebhook(
        int triggerId,
        [FromHeader(Name = "X-Webhook-Secret")] string? secret)
    {
        var response = await _webhookService.TriggerAsync(triggerId, secret);
        return Accepted(response);
    }
}
