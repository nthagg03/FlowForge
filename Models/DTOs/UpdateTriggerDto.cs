using FlowForge.Models.Enums;
using System.ComponentModel.DataAnnotations;

namespace FlowForge.Models.DTOs;

public class UpdateTriggerDto
{
    public TriggerType TriggerType { get; set; }

    [Required]
    [StringLength(8000, MinimumLength = 1)]
    public required string ConfigJson { get; set; }
}
