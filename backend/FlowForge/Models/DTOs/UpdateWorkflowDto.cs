using FlowForge.Models.Enums;
using System.ComponentModel.DataAnnotations;

namespace FlowForge.Models.DTOs;

public class UpdateWorkflowDto
{
    [Required]
    [StringLength(200, MinimumLength = 1)]
    public required string Name { get; set; }
    public WorkflowStatus Status { get; set; }


}
