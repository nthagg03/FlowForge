using FlowForge.Models.Entities;

namespace FlowForge.Repositories.Interfaces;

public interface IUserRepository
{
    Task<User?> GetByIdAsync(int id);
    Task<User?> GetByEmailAsync(string normalizedEmail);
    Task<bool> EmailExistsAsync(string normalizedEmail);
    Task<User> CreateAsync(User user);
    Task AddRefreshTokenAsync(RefreshToken refreshToken);
    Task<RefreshToken?> GetRefreshTokenByHashAsync(string tokenHash);
    Task RevokeAllActiveRefreshTokensForUserAsync(int userId, DateTime revokedAtUtc);
    Task SaveChangesAsync();
}
