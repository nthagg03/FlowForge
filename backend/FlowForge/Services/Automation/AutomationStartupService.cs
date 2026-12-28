using FlowForge.Data;
using FlowForge.Models.Entities;
using FlowForge.Models.Enums;
using FlowForge.Repositories.Interfaces;
using FlowForge.Services.Security;
using Hangfire;
using Microsoft.EntityFrameworkCore;

namespace FlowForge.Services.Automation;

/// <summary>
/// Runs once at application startup to:
/// 1. Seed the optional configured Admin account if it does not exist yet.
/// 2. Safely migrate any legacy plaintext Step.ConfigJson or Webhook Trigger secrets in place.
/// 3. Mark stale Running executions and step logs as Failed (crash/DB-failure recovery).
/// 4. Reconcile Hangfire recurring jobs with active Schedule triggers in the database.
/// </summary>
public class AutomationStartupService : IHostedService
{
    public const string RetentionJobId = "system-execution-retention";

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
        var startupUtc = _timeProvider.GetUtcNow().UtcDateTime;
        using var scope = _scopeFactory.CreateScope();

        await SeedAdminIfConfiguredAsync(scope.ServiceProvider);
        await MigrateLegacyPlaintextConfigsAsync(scope.ServiceProvider, cancellationToken);

        var executionRepository = scope.ServiceProvider.GetRequiredService<IExecutionRepository>();
        var triggerRepository = scope.ServiceProvider.GetRequiredService<ITriggerRepository>();
        var scheduleSyncService = scope.ServiceProvider.GetRequiredService<IScheduleSyncService>();

        var completedAt = _timeProvider.GetUtcNow().UtcDateTime;
        var recoveredCount = await executionRepository.MarkStaleRunningExecutionsAsFailedAsync(
            startupUtc,
            completedAt,
            "Execution interrupted by worker crash or restart.");

        if (recoveredCount > 0)
        {
            _logger.LogWarning(
                "Marked {Count} stale Running workflow execution(s) as Failed on startup.",
                recoveredCount);
        }

        var retentionDays = _configuration.GetValue("Retention:ExecutionLogDays", 30);
        if (retentionDays > 0)
        {
            var prunedCount = await executionRepository.DeleteCompletedExecutionsOlderThanAsync(
                startupUtc.AddDays(-retentionDays));
            if (prunedCount > 0)
            {
                _logger.LogInformation(
                    "Pruned {Count} completed workflow execution(s) older than {RetentionDays} day(s).",
                    prunedCount,
                    retentionDays);
            }
        }

        var recurringJobManager = scope.ServiceProvider.GetService<IRecurringJobManager>();
        if (recurringJobManager is not null)
        {
            if (retentionDays > 0)
            {
                recurringJobManager.AddOrUpdate<IWorkflowJobRunner>(
                    RetentionJobId,
                    runner => runner.PruneOldExecutionsAsync(),
                    "0 3 * * *",
                    new RecurringJobOptions { TimeZone = TimeZoneInfo.Utc });
            }
            else
            {
                recurringJobManager.RemoveIfExists(RetentionJobId);
            }
        }

        var activeScheduleTriggers = await triggerRepository.GetActiveScheduleTriggersAsync();
        scheduleSyncService.ReconcileActiveScheduleTriggers(activeScheduleTriggers);

        _logger.LogInformation(
            "Startup reconciliation completed for {Count} active schedule trigger(s).",
            activeScheduleTriggers.Count);
    }

    public Task StopAsync(CancellationToken cancellationToken) => Task.CompletedTask;

    public static void ValidateSeedAdminPassword(string? password)
    {
        if (string.IsNullOrWhiteSpace(password))
        {
            return;
        }

        if (password.Trim().StartsWith("ChangeMe", StringComparison.OrdinalIgnoreCase))
        {
            throw new InvalidOperationException(
                "SeedAdmin:Password must not use a placeholder value starting with 'ChangeMe'.");
        }

        if (password.Length < 12)
        {
            throw new InvalidOperationException(
                "SeedAdmin:Password must be at least 12 characters long.");
        }
    }

    private async Task SeedAdminIfConfiguredAsync(IServiceProvider serviceProvider)
    {
        var email = _configuration["SeedAdmin:Email"]?.Trim().ToLowerInvariant();
        var password = _configuration["SeedAdmin:Password"];

        if (string.IsNullOrWhiteSpace(email) || string.IsNullOrWhiteSpace(password))
        {
            return;
        }

        ValidateSeedAdminPassword(password);

        var userRepository = serviceProvider.GetRequiredService<IUserRepository>();
        if (await userRepository.EmailExistsAsync(email))
        {
            return;
        }

        var passwordHash = BCrypt.Net.BCrypt.HashPassword(password);
        await userRepository.CreateAsync(new User(email, passwordHash, UserRole.Admin));
        _logger.LogInformation("Seeded initial Admin account for {Email}.", email);
    }

    private async Task MigrateLegacyPlaintextConfigsAsync(
        IServiceProvider serviceProvider,
        CancellationToken cancellationToken)
    {
        var db = serviceProvider.GetRequiredService<AppDbContext>();
        var configProtection = serviceProvider.GetRequiredService<IConfigProtectionService>();

        var plaintextSteps = await db.Steps
            .Where(s => !s.ConfigJson.StartsWith(ConfigProtectionService.EncryptedPrefix))
            .ToListAsync(cancellationToken);

        var migratedSteps = 0;
        foreach (var step in plaintextSteps)
        {
            var encrypted = configProtection.Protect(step.ConfigJson);
            if (encrypted.Length <= 8000)
            {
                step.ConfigJson = encrypted;
                migratedSteps++;
            }
            else
            {
                _logger.LogWarning("Skipped encrypting legacy Step {StepId}: encrypted payload exceeds 8000 characters.", step.Id);
            }
        }

        var webhookTriggers = await db.Triggers
            .Where(t => t.TriggerType == TriggerType.Webhook)
            .ToListAsync(cancellationToken);

        var migratedTriggers = 0;
        foreach (var trigger in webhookTriggers)
        {
            if (!trigger.ConfigJson.Contains("\"secretSha256\"", StringComparison.OrdinalIgnoreCase) &&
                !trigger.ConfigJson.Contains("\"secretHash\"", StringComparison.OrdinalIgnoreCase) &&
                trigger.ConfigJson.Contains("\"secret\"", StringComparison.OrdinalIgnoreCase))
            {
                try
                {
                    trigger.ConfigJson = configProtection.HashWebhookTriggerConfig(trigger.ConfigJson);
                    migratedTriggers++;
                }
                catch (Exception ex)
                {
                    _logger.LogWarning(ex, "Skipped hashing legacy Webhook Trigger {TriggerId}.", trigger.Id);
                }
            }
        }

        if (migratedSteps > 0 || migratedTriggers > 0)
        {
            await db.SaveChangesAsync(cancellationToken);
            _logger.LogInformation(
                "Migrated {StepCount} legacy plaintext step(s) and {TriggerCount} legacy webhook trigger(s).",
                migratedSteps,
                migratedTriggers);
        }
    }
}
