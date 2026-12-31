using System.ComponentModel.DataAnnotations;

namespace FlowForge.Models.DTOs;

public class RefreshTokenRequestDto
{
    [StringLength(256, MinimumLength = 16)]
    public string? RefreshToken { get; set; }
}
