using FlowForge.Models.Enums;
using System.ComponentModel.DataAnnotations;

namespace FlowForge.Models.DTOs;

public class CreateWorkflowDto
{
    [Required]
    [StringLength(200, MinimumLength = 1)]
    public required string Name { get; set; }

    [Required]
    [StringLength(256, MinimumLength = 1)]
    public required string CreatedBy { get; set; }
}
