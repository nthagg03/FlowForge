namespace FlowForge.Models.DTOs;

public class WebhookTriggerResponseDto
{
    public string JobId { get; set; } = string.Empty;
    public int WorkflowId { get; set; }
    public int TriggerId { get; set; }
    public string Status { get; set; } = string.Empty;
}
