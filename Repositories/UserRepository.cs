using FlowForge.Data;
using FlowForge.Models.Entities;
using FlowForge.Repositories.Interfaces;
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
        await _dbContext.SaveChangesAsync();
        return user;
    }
}
