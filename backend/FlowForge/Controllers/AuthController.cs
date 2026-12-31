using FlowForge.Exceptions;
using FlowForge.Models.DTOs;
using FlowForge.Services.Auth;
using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Mvc;
using Microsoft.AspNetCore.Mvc.ModelBinding;
using Microsoft.AspNetCore.RateLimiting;
using Microsoft.Extensions.Options;

namespace FlowForge.Controllers;

[ApiController]
[Route("api/auth")]
[EnableRateLimiting("AuthPolicy")]
public class AuthController : ControllerBase
{
    public const string RefreshTokenCookieName = "flowforge_refresh_token";

    private readonly IAuthService _authService;
    private readonly ICurrentUserService _currentUserService;
    private readonly JwtOptions _jwtOptions;

    public AuthController(
        IAuthService authService,
        ICurrentUserService currentUserService,
        IOptions<JwtOptions> jwtOptions)
    {
        _authService = authService;
        _currentUserService = currentUserService;
        _jwtOptions = jwtOptions.Value;
    }

    [AllowAnonymous]
    [HttpPost("register")]
    public async Task<ActionResult<AuthResponseDto>> Register(RegisterDto dto)
    {
        var result = await _authService.RegisterAsync(dto);
        SetRefreshTokenCookie(result.RefreshToken);
        return StatusCode(StatusCodes.Status201Created, result);
    }

    [AllowAnonymous]
    [HttpPost("login")]
    public async Task<ActionResult<AuthResponseDto>> Login(LoginDto dto)
    {
        var result = await _authService.LoginAsync(dto);
        SetRefreshTokenCookie(result.RefreshToken);
        return Ok(result);
    }

    [AllowAnonymous]
    [HttpPost("refresh")]
    public async Task<ActionResult<AuthResponseDto>> Refresh(
        [FromBody(EmptyBodyBehavior = EmptyBodyBehavior.Allow)] RefreshTokenRequestDto? dto = null)
    {
        var token = ResolveRefreshToken(dto);
        if (string.IsNullOrWhiteSpace(token))
        {
            ClearRefreshTokenCookie();
            throw new UnauthorizedException("Refresh token is invalid or expired.");
        }

        try
        {
            var result = await _authService.RefreshAsync(new RefreshTokenRequestDto { RefreshToken = token });
            SetRefreshTokenCookie(result.RefreshToken);
            return Ok(result);
        }
        catch (UnauthorizedException)
        {
            ClearRefreshTokenCookie();
            throw;
        }
    }

    [Authorize]
    [HttpPost("logout")]
    public async Task<IActionResult> Logout(
        [FromBody(EmptyBodyBehavior = EmptyBodyBehavior.Allow)] RefreshTokenRequestDto? dto = null)
    {
        var token = ResolveRefreshToken(dto);
        if (!string.IsNullOrWhiteSpace(token))
        {
            await _authService.LogoutAsync(new RefreshTokenRequestDto { RefreshToken = token }, _currentUserService.UserId);
        }

        ClearRefreshTokenCookie();
        return NoContent();
    }

    [Authorize]
    [HttpGet("me")]
    public IActionResult Me()
    {
        return Ok(new
        {
            userId = _currentUserService.UserId,
            email = _currentUserService.Email,
            isAdmin = _currentUserService.IsAdmin
        });
    }

    private string? ResolveRefreshToken(RefreshTokenRequestDto? dto) =>
        !string.IsNullOrWhiteSpace(dto?.RefreshToken)
            ? dto.RefreshToken
            : Request.Cookies[RefreshTokenCookieName];

    private CookieOptions BuildRefreshCookieOptions(DateTimeOffset? expires) => new()
    {
        HttpOnly = true,
        Secure = Request.IsHttps,
        SameSite = SameSiteMode.Lax,
        Path = "/api/auth",
        IsEssential = true,
        Expires = expires
    };

    private void SetRefreshTokenCookie(string? refreshToken)
    {
        if (string.IsNullOrWhiteSpace(refreshToken))
        {
            return;
        }

        var refreshDays = Math.Clamp(_jwtOptions.RefreshTokenExpirationDays, 1, 90);
        Response.Cookies.Append(
            RefreshTokenCookieName,
            refreshToken,
            BuildRefreshCookieOptions(DateTimeOffset.UtcNow.AddDays(refreshDays)));
    }

    private void ClearRefreshTokenCookie()
    {
        Response.Cookies.Delete(RefreshTokenCookieName, BuildRefreshCookieOptions(null));
    }
}
