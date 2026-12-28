using FlowForge.Models.Enums;

namespace FlowForge.Models.DTOs;

public class AuthResponseDto
{
    public required string AccessToken { get; set; }
    public DateTime ExpiresAtUtc { get; set; }
    public string? RefreshToken { get; set; }
    public int UserId { get; set; }
    public required string Email { get; set; }
    public UserRole Role { get; set; }
}
