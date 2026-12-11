namespace FlowForge.Services.Auth;

public interface ICurrentUserService
{
    int UserId { get; }
    string Email { get; }
    bool IsAdmin { get; }
}
