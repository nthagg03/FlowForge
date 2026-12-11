using FlowForge.Exceptions;
using Microsoft.AspNetCore.Diagnostics;

namespace FlowForge.Infrastructure;

/// <summary>
/// Centralized exception handler: maps domain exceptions to RFC 9457 ProblemDetails.
/// Unknown exceptions return 500 without leaking internal details.
/// </summary>
public sealed class GlobalExceptionHandler : IExceptionHandler
{
    private readonly ILogger<GlobalExceptionHandler> _logger;
    private readonly IProblemDetailsService _problemDetailsService;

    public GlobalExceptionHandler(ILogger<GlobalExceptionHandler> logger, IProblemDetailsService problemDetailsService)
    {
        _logger = logger;
        _problemDetailsService = problemDetailsService;
    }

    public async ValueTask<bool> TryHandleAsync(
        HttpContext httpContext,
        Exception exception,
        CancellationToken cancellationToken)
    {
        if (httpContext.RequestAborted.IsCancellationRequested)
        {
            return true;
        }

        var (statusCode, detail) = exception switch
        {
            NotFoundException ex     => (StatusCodes.Status404NotFound,      ex.Message),
            ConflictException ex     => (StatusCodes.Status409Conflict,       ex.Message),
            BadRequestException ex   => (StatusCodes.Status400BadRequest,     ex.Message),
            UnauthorizedException ex => (StatusCodes.Status401Unauthorized,   ex.Message),
            ForbiddenException ex    => (StatusCodes.Status403Forbidden,      ex.Message),
            _                        => (StatusCodes.Status500InternalServerError, "An unexpected error occurred.")
        };

        if (statusCode == StatusCodes.Status500InternalServerError)
        {
            _logger.LogError(exception, "Unhandled exception");
        }

        httpContext.Response.StatusCode = statusCode;

        await _problemDetailsService.WriteAsync(new ProblemDetailsContext
        {
            HttpContext = httpContext,
            ProblemDetails = new Microsoft.AspNetCore.Mvc.ProblemDetails
            {
                Status = statusCode,
                Detail = detail
            }
        });
        return true;
    }
}
