using FlowForge.Models.Entities;

namespace FlowForge.Services.Auth;

public interface IJwtTokenService
{
    (string Token, DateTime ExpiresAtUtc) GenerateToken(User user);
}
