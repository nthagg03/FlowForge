using FlowForge.Models.Entities;
using FlowForge.Models.Enums;
using FlowForge.Repositories.Interfaces;

namespace FlowForge.Services.Automation;

/// <summary>
/// Runs once at application startup to:
/// 1. Seed the optional configured Admin account if it does not exist yet.
/// 2. Mark stale Running executions and step logs as Failed (crash/DB-failure recovery).
/// 3. Reconcile Hangfire recurring jobs with active Schedule triggers in the database.
/// </summary>
public class AutomationStartupService : IHostedService
{
    private readonly IServiceScopeFactory _scopeFactory;
    private readonly IConfiguration _configuration;
    private readonly TimeProvider _timeProvider;
    private readonly ILogger<AutomationStartupService> _logger;

    public AutomationStartupService(
        IServiceScopeFactory scopeFactory,
        IConfiguration configuration,
        TimeProvider timeProvider,
        ILogger<AutomationStartupService> logger)
    {
        _scopeFactory = scopeFactory;
        _configuration = configuration;
        _timeProvider = timeProvider;
        _logger = logger;
    }

    public async Task StartAsync(CancellationToken cancellationToken)
    {
        using var scope = _scopeFactory.CreateScope();

        await SeedAdminIfConfiguredAsync(scope.ServiceProvider);

        var executionRepository = scope.ServiceProvider.GetRequiredService<IExecutionRepository>();
        var triggerRepository = scope.ServiceProvider.GetRequiredService<ITriggerRepository>();
        var scheduleSyncService = scope.ServiceProvider.GetRequiredService<IScheduleSyncService>();

        var now = _timeProvider.GetUtcNow().UtcDateTime;
        var recoveredCount = await executionRepository.MarkStaleRunningExecutionsAsFailedAsync(
            now,
            "Execution interrupted by server restart.");

        if (recoveredCount > 0)
        {
            _logger.LogWarning(
                "Marked {Count} stale Running workflow execution(s) as Failed on startup.",
                recoveredCount);
        }

        var activeScheduleTriggers = await triggerRepository.GetActiveScheduleTriggersAsync();
        scheduleSyncService.ReconcileActiveScheduleTriggers(activeScheduleTriggers);

        _logger.LogInformation(
            "Startup reconciliation completed for {Count} active schedule trigger(s).",
            activeScheduleTriggers.Count);
    }

    public Task StopAsync(CancellationToken cancellationToken) => Task.CompletedTask;

    private async Task SeedAdminIfConfiguredAsync(IServiceProvider serviceProvider)
    {
        var email = _configuration["SeedAdmin:Email"]?.Trim().ToLowerInvariant();
        var password = _configuration["SeedAdmin:Password"];

        if (string.IsNullOrWhiteSpace(email) || string.IsNullOrWhiteSpace(password))
        {
            return;
        }

        var userRepository = serviceProvider.GetRequiredService<IUserRepository>();
        if (await userRepository.EmailExistsAsync(email))
        {
            return;
        }

        var passwordHash = BCrypt.Net.BCrypt.HashPassword(password);
        await userRepository.CreateAsync(new User(email, passwordHash, UserRole.Admin));
        _logger.LogInformation("Seeded initial Admin account for {Email}.", email);
    }
}
