using FlowForge.Models.DTOs;
using FlowForge.Repositories.Interfaces;
using FlowForge.Services.Auth;
using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Mvc;

namespace FlowForge.Controllers;

[Authorize]
[ApiController]
[Route("api/dashboard")]
public class DashboardController : ControllerBase
{
    private readonly IExecutionRepository _executionRepository;
    private readonly ICurrentUserService _currentUserService;

    public DashboardController(
        IExecutionRepository executionRepository,
        ICurrentUserService currentUserService)
    {
        _executionRepository = executionRepository;
        _currentUserService = currentUserService;
    }

    [HttpGet("summary")]
    public async Task<ActionResult<DashboardSummaryDto>> GetSummary()
    {
        var userId = _currentUserService.IsAdmin ? (int?)null : _currentUserService.UserId;
        var summary = await _executionRepository.GetDashboardSummaryAsync(userId);
        return Ok(summary);
    }
}
