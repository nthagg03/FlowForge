using System.ComponentModel.DataAnnotations;

namespace FlowForge.Models.DTOs;

public class ReorderStepsDto
{
    [Required]
    public required List<int> StepIds { get; set; }
}
