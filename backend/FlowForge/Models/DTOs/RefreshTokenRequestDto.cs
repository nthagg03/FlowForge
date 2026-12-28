using System.ComponentModel.DataAnnotations;

namespace FlowForge.Models.DTOs;

public class RefreshTokenRequestDto
{
    [Required]
    [StringLength(256, MinimumLength = 16)]
    public required string RefreshToken { get; set; }
}
