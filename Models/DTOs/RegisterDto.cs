using System.ComponentModel.DataAnnotations;

namespace FlowForge.Models.DTOs;

public class RegisterDto
{
    [Required]
    [EmailAddress]
    [StringLength(256)]
    public required string Email { get; set; }

    [Required]
    [StringLength(128, MinimumLength = 8)]
    public required string Password { get; set; }
}
