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
    public const string TokenTransportHeaderName = "X-Auth-Token-Transport";
    public const string BodyTokenTransportValue = "body";

    private readonly IAuthService _authService;
    private readonly ICurrentUserService _currentUserService;
    private readonly JwtOptions _jwtOptions;
    private readonly IHostEnvironment _environment;

    public AuthController(
        IAuthService authService,
        ICurrentUserService currentUserService,
        IOptions<JwtOptions> jwtOptions,
        IHostEnvironment environment)
    {
        _authService = authService;
        _currentUserService = currentUserService;
        _jwtOptions = jwtOptions.Value;
        _environment = environment;
    }

    [AllowAnonymous]
    [HttpPost("register")]
    public async Task<ActionResult<AuthResponseDto>> Register(RegisterDto dto)
    {
        var result = await _authService.RegisterAsync(dto);
        ApplyRefreshTokenTransport(result, allowBodyTransport: IsBodyTokenTransportRequested());
        return StatusCode(StatusCodes.Status201Created, result);
    }

    [AllowAnonymous]
    [HttpPost("login")]
    public async Task<ActionResult<AuthResponseDto>> Login(LoginDto dto)
    {
        var result = await _authService.LoginAsync(dto);
        ApplyRefreshTokenTransport(result, allowBodyTransport: IsBodyTokenTransportRequested());
        return Ok(result);
    }

    [AllowAnonymous]
    [HttpPost("refresh")]
    public async Task<ActionResult<AuthResponseDto>> Refresh(
        [FromBody(EmptyBodyBehavior = EmptyBodyBehavior.Allow)] RefreshTokenRequestDto? dto = null)
    {
        var hasBodyToken = !string.IsNullOrWhiteSpace(dto?.RefreshToken);
        var token = ResolveRefreshToken(dto);
        if (string.IsNullOrWhiteSpace(token))
        {
            ClearRefreshTokenCookie();
            throw new UnauthorizedException("Refresh token is invalid or expired.");
        }

        try
        {
            var result = await _authService.RefreshAsync(new RefreshTokenRequestDto { RefreshToken = token });
            // Never return a cookie-originated refresh token in the JSON body, even if the header requests body transport.
            ApplyRefreshTokenTransport(result, allowBodyTransport: hasBodyToken && IsBodyTokenTransportRequested());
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

    private bool IsBodyTokenTransportRequested() =>
        string.Equals(
            Request.Headers[TokenTransportHeaderName].ToString(),
            BodyTokenTransportValue,
            StringComparison.OrdinalIgnoreCase);

    private void ApplyRefreshTokenTransport(AuthResponseDto result, bool allowBodyTransport)
    {
        if (allowBodyTransport)
        {
            return;
        }

        SetRefreshTokenCookie(result.RefreshToken);
        result.RefreshToken = null;
    }

    private string? ResolveRefreshToken(RefreshTokenRequestDto? dto) =>
        !string.IsNullOrWhiteSpace(dto?.RefreshToken)
            ? dto.RefreshToken
            : Request.Cookies[RefreshTokenCookieName];

    private CookieOptions BuildRefreshCookieOptions(DateTimeOffset? expires) => new()
    {
        HttpOnly = true,
        Secure = _jwtOptions.RefreshCookieSecure ?? (!_environment.IsDevelopment() || Request.IsHttps),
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
