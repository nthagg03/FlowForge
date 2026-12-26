using FlowForge.Models.DTOs;
using FlowForge.Services.Interfaces;
using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Mvc;

namespace FlowForge.Controllers;

[Authorize]
[ApiController]
[Route("api/dashboard")]
public class DashboardController : ControllerBase
{
    private readonly IExecutionService _executionService;

    public DashboardController(IExecutionService executionService)
    {
        _executionService = executionService;
    }

    [HttpGet("summary")]
    public async Task<ActionResult<DashboardSummaryDto>> GetSummary()
    {
        return Ok(await _executionService.GetDashboardSummaryAsync());
    }
}
