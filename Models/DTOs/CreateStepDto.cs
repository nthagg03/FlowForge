using FlowForge.Models.Enums;
using System.ComponentModel.DataAnnotations;

namespace FlowForge.Models.DTOs;

public class CreateStepDto
{
    [Range(0, 10000)]
    public int Order { get; set; }
    public ActionType ActionType { get; set; }

    [Required]
    [StringLength(8000, MinimumLength = 1)]
    public required string ConfigJson { get; set; }
}
