using FlowForge.Repositories.Interfaces;

namespace FlowForge.Services.Automation;

/// <summary>
/// Runs once at application startup to:
/// 1. Mark stale Running executions and step logs as Failed (crash/DB-failure recovery).
/// 2. Reconcile Hangfire recurring jobs with active Schedule triggers in the database.
/// </summary>
public class AutomationStartupService : IHostedService
{
    private readonly IServiceScopeFactory _scopeFactory;
    private readonly TimeProvider _timeProvider;
    private readonly ILogger<AutomationStartupService> _logger;

    public AutomationStartupService(
        IServiceScopeFactory scopeFactory,
        TimeProvider timeProvider,
        ILogger<AutomationStartupService> logger)
    {
        _scopeFactory = scopeFactory;
        _timeProvider = timeProvider;
        _logger = logger;
    }

    public async Task StartAsync(CancellationToken cancellationToken)
    {
        using var scope = _scopeFactory.CreateScope();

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
}
