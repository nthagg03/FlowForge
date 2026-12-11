using FlowForge.Models.Enums;

namespace FlowForge.Models.Entities;

public class User
{
    public int Id { get; set; }
    public string Email { get; set; }
    public string PasswordHash { get; set; }
    public UserRole Role { get; set; }
    public DateTime CreatedAt { get; set; }
    public ICollection<Workflow> Workflows { get; set; } = new List<Workflow>();

    public User(string email, string passwordHash, UserRole role = UserRole.User)
    {
        Email = email;
        PasswordHash = passwordHash;
        Role = role;
        CreatedAt = DateTime.UtcNow;
    }
}
