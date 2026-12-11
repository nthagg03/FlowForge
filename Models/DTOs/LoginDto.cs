using System.ComponentModel.DataAnnotations;

namespace FlowForge.Models.DTOs;

public class LoginDto
{
    [Required]
    [EmailAddress]
    [StringLength(256)]
    public required string Email { get; set; }

    [Required]
    [StringLength(128, MinimumLength = 1)]
    public required string Password { get; set; }
}
