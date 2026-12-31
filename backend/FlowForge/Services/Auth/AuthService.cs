using System.Security.Cryptography;
using System.Text;
using FlowForge.Exceptions;
using FlowForge.Models.DTOs;
using FlowForge.Models.Entities;
using FlowForge.Models.Enums;
using FlowForge.Repositories.Interfaces;
using Microsoft.Extensions.Options;

namespace FlowForge.Services.Auth;

public class AuthService : IAuthService
{
    // Dummy hash keeps LoginAsync response time similar when the email does not exist.
    private static readonly string DummyPasswordHash = BCrypt.Net.BCrypt.HashPassword("FlowForge.Dummy.Timing.Guard");

    private readonly IUserRepository _userRepository;
    private readonly IJwtTokenService _jwtTokenService;
    private readonly JwtOptions _jwtOptions;
    private readonly TimeProvider _timeProvider;
    private readonly ILogger<AuthService> _logger;

    public AuthService(
        IUserRepository userRepository,
        IJwtTokenService jwtTokenService,
        IOptions<JwtOptions> jwtOptions,
        TimeProvider timeProvider,
        ILogger<AuthService> logger)
    {
        _userRepository = userRepository;
        _jwtTokenService = jwtTokenService;
        _jwtOptions = jwtOptions.Value;
        _timeProvider = timeProvider;
        _logger = logger;
    }

    public async Task<AuthResponseDto> RegisterAsync(RegisterDto dto)
    {
        var normalizedEmail = NormalizeEmail(dto.Email);
        if (await _userRepository.EmailExistsAsync(normalizedEmail))
        {
            throw new ConflictException("An account with this email already exists.");
        }

        var passwordHash = BCrypt.Net.BCrypt.HashPassword(dto.Password);
        var user = await _userRepository.CreateAsync(new User(normalizedEmail, passwordHash, UserRole.User));

        return await IssueAuthResponseAsync(user);
    }

    public async Task<AuthResponseDto> LoginAsync(LoginDto dto)
    {
        var normalizedEmail = NormalizeEmail(dto.Email);
        var user = await _userRepository.GetByEmailAsync(normalizedEmail);

        var hasValidHash = user is not null && user.PasswordHash.StartsWith("$2", StringComparison.Ordinal);
        var passwordMatches = BCrypt.Net.BCrypt.Verify(dto.Password, hasValidHash ? user!.PasswordHash : DummyPasswordHash);
        if (!hasValidHash || !passwordMatches)
        {
            throw new UnauthorizedException("Invalid email or password.");
        }

        return await IssueAuthResponseAsync(user!);
    }

    public async Task<AuthResponseDto> RefreshAsync(RefreshTokenRequestDto dto)
    {
        if (string.IsNullOrWhiteSpace(dto.RefreshToken))
        {
            throw new UnauthorizedException("Refresh token is invalid or expired.");
        }

        var now = _timeProvider.GetUtcNow().UtcDateTime;
        var hash = HashToken(dto.RefreshToken);
        var stored = await _userRepository.GetRefreshTokenByHashAsync(hash);

        if (stored is null)
        {
            throw new UnauthorizedException("Refresh token is invalid or expired.");
        }

        if (stored.RevokedAtUtc is not null)
        {
            await _userRepository.RevokeAllActiveRefreshTokensForUserAsync(stored.UserId, now);
            _logger.LogWarning(
                "Detected refresh token reuse for user {UserId}; revoked all active refresh tokens.",
                stored.UserId);
            throw new UnauthorizedException("Refresh token is invalid or expired.");
        }

        if (stored.ExpiresAtUtc <= now)
        {
            throw new UnauthorizedException("Refresh token is invalid or expired.");
        }

        stored.RevokedAtUtc = now;
        await _userRepository.SaveChangesAsync();

        return await IssueAuthResponseAsync(stored.User);
    }

    public async Task LogoutAsync(RefreshTokenRequestDto dto, int currentUserId)
    {
        if (string.IsNullOrWhiteSpace(dto.RefreshToken))
        {
            return;
        }

        var hash = HashToken(dto.RefreshToken);
        var stored = await _userRepository.GetRefreshTokenByHashAsync(hash);
        if (stored is null || stored.UserId != currentUserId || stored.RevokedAtUtc is not null)
        {
            return;
        }

        stored.RevokedAtUtc = _timeProvider.GetUtcNow().UtcDateTime;
        await _userRepository.SaveChangesAsync();
    }

    private async Task<AuthResponseDto> IssueAuthResponseAsync(User user)
    {
        var now = _timeProvider.GetUtcNow().UtcDateTime;
        var (accessToken, expiresAtUtc) = _jwtTokenService.GenerateToken(user);

        var rawRefreshToken = Convert.ToBase64String(RandomNumberGenerator.GetBytes(32));
        var refreshDays = Math.Clamp(_jwtOptions.RefreshTokenExpirationDays, 1, 90);
        var refreshEntity = new RefreshToken(user.Id, HashToken(rawRefreshToken), now.AddDays(refreshDays), now);
        await _userRepository.AddRefreshTokenAsync(refreshEntity);

        return new AuthResponseDto
        {
            AccessToken = accessToken,
            ExpiresAtUtc = expiresAtUtc,
            RefreshToken = rawRefreshToken,
            UserId = user.Id,
            Email = user.Email,
            Role = user.Role
        };
    }

    private static string HashToken(string token) =>
        Convert.ToHexString(SHA256.HashData(Encoding.UTF8.GetBytes(token)));

    private static string NormalizeEmail(string email) => email.Trim().ToLowerInvariant();
}
