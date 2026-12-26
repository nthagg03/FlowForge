using FlowForge.Data;
using FlowForge.Exceptions;
using FlowForge.Models.Entities;
using FlowForge.Repositories.Interfaces;
using Microsoft.Data.SqlClient;
using Microsoft.EntityFrameworkCore;

namespace FlowForge.Repositories;

public class UserRepository : IUserRepository
{
    private readonly AppDbContext _dbContext;

    public UserRepository(AppDbContext dbContext)
    {
        _dbContext = dbContext;
    }

    public Task<User?> GetByIdAsync(int id)
    {
        return _dbContext.Users.SingleOrDefaultAsync(u => u.Id == id);
    }

    public Task<User?> GetByEmailAsync(string normalizedEmail)
    {
        return _dbContext.Users.SingleOrDefaultAsync(u => u.Email == normalizedEmail);
    }

    public Task<bool> EmailExistsAsync(string normalizedEmail)
    {
        return _dbContext.Users.AnyAsync(u => u.Email == normalizedEmail);
    }

    public async Task<User> CreateAsync(User user)
    {
        _dbContext.Users.Add(user);
        try
        {
            await _dbContext.SaveChangesAsync();
        }
        catch (DbUpdateException ex) when (ex.InnerException is SqlException { Number: 2601 or 2627 })
        {
            throw new ConflictException("An account with this email already exists.");
        }

        return user;
    }

    public async Task AddRefreshTokenAsync(RefreshToken refreshToken)
    {
        _dbContext.RefreshTokens.Add(refreshToken);
        await _dbContext.SaveChangesAsync();
    }

    public Task<RefreshToken?> GetRefreshTokenByHashAsync(string tokenHash)
    {
        return _dbContext.RefreshTokens
            .Include(t => t.User)
            .SingleOrDefaultAsync(t => t.TokenHash == tokenHash);
    }

    public Task RevokeAllActiveRefreshTokensForUserAsync(int userId, DateTime revokedAtUtc)
    {
        return _dbContext.RefreshTokens
            .Where(t => t.UserId == userId && t.RevokedAtUtc == null)
            .ExecuteUpdateAsync(setters => setters.SetProperty(t => t.RevokedAtUtc, revokedAtUtc));
    }

    public Task SaveChangesAsync()
    {
        return _dbContext.SaveChangesAsync();
    }
}
