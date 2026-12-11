using FlowForge.Models.Enums;
using System.ComponentModel.DataAnnotations;

namespace FlowForge.Models.DTOs;

public class CreateWorkflowDto
{
    [Required]
    [StringLength(200, MinimumLength = 1)]
    public required string Name { get; set; }
}
