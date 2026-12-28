using System.Security.Cryptography;
using System.Text;
using FlowForge.Exceptions;
using FlowForge.Models.DTOs;
using FlowForge.Models.Entities;
using FlowForge.Models.Enums;
using FlowForge.Repositories.Interfaces;
using FlowForge.Services.Auth;
using FlowForge.Services.Automation;
using FlowForge.Services.ExecutionEngine;
using Hangfire;
using Hangfire.Common;
using Hangfire.States;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.Logging.Abstractions;
using Microsoft.Extensions.Options;
using Moq;

namespace FlowForge.Tests;

public class AuthAndWebhookTests
{
    private static AuthService CreateAuthService(IUserRepository userRepo, IJwtTokenService jwtService) =>
        new(userRepo, jwtService, Options.Create(new JwtOptions()), TimeProvider.System, NullLogger<AuthService>.Instance);

    [Theory]
    [InlineData(null)]
    [InlineData("")]
    [InlineData("too-short")]
    [InlineData("ChangeMe-Replace-With-Strong-32-Plus-Char-Signing-Key!")]
    [InlineData("changeme-lowercase-32-plus-char-signing-key-value")]
    public void JwtOptions_ValidateKey_RejectsWeakOrPlaceholderKeys(string? key)
    {
        Assert.Throws<InvalidOperationException>(() => JwtOptions.ValidateKey(key));
    }

    [Fact]
    public void JwtOptions_ValidateKey_AcceptsStrongKey()
    {
        JwtOptions.ValidateKey("a-strong-random-signing-key-with-at-least-32-bytes!");
    }

    [Theory]
    [InlineData("ChangeMe_Admin123!")]
    [InlineData("changeme-anything-long")]
    [InlineData("Short@1")]
    public void AutomationStartupService_ValidateSeedAdminPassword_RejectsWeakOrPlaceholder(string password)
    {
        Assert.Throws<InvalidOperationException>(() =>
            AutomationStartupService.ValidateSeedAdminPassword(password));
    }

    [Theory]
    [InlineData(null)]
    [InlineData("")]
    [InlineData("Admin@123456")]
    public void AutomationStartupService_ValidateSeedAdminPassword_AllowsEmptyOrStrong(string? password)
    {
        AutomationStartupService.ValidateSeedAdminPassword(password);
    }

    [Fact]
    public async Task AuthService_RegisterAsync_CreatesUserRoleWithNormalizedEmailAndBCryptHash()
    {
        var userRepo = new Mock<IUserRepository>();
        var jwtService = new Mock<IJwtTokenService>();
        User? saved = null;

        userRepo.Setup(r => r.EmailExistsAsync("alice@example.com")).ReturnsAsync(false);
        userRepo
            .Setup(r => r.CreateAsync(It.IsAny<User>()))
            .ReturnsAsync((User u) => { u.Id = 10; saved = u; return u; });
        jwtService
            .Setup(j => j.GenerateToken(It.IsAny<User>()))
            .Returns(("jwt-token", DateTime.UtcNow.AddHours(1)));

        var sut = CreateAuthService(userRepo.Object, jwtService.Object);
        var result = await sut.RegisterAsync(new RegisterDto { Email = "  Alice@Example.com ", Password = "Password@123" });

        Assert.NotNull(saved);
        Assert.Equal("alice@example.com", saved.Email);
        Assert.Equal(UserRole.User, saved.Role);
        Assert.True(BCrypt.Net.BCrypt.Verify("Password@123", saved.PasswordHash));
        Assert.Equal("jwt-token", result.AccessToken);
        Assert.False(string.IsNullOrWhiteSpace(result.RefreshToken));
    }

    [Fact]
    public async Task AuthService_RegisterAsync_DuplicateEmail_ThrowsConflictException()
    {
        var userRepo = new Mock<IUserRepository>();
        userRepo.Setup(r => r.EmailExistsAsync("alice@example.com")).ReturnsAsync(true);

        var sut = CreateAuthService(userRepo.Object, Mock.Of<IJwtTokenService>());

        await Assert.ThrowsAsync<ConflictException>(() =>
            sut.RegisterAsync(new RegisterDto { Email = "alice@example.com", Password = "Password@123" }));
    }

    [Fact]
    public async Task AuthService_LoginAsync_WrongPassword_ThrowsUnauthorizedException()
    {
        var userRepo = new Mock<IUserRepository>();
        var user = new User("alice@example.com", BCrypt.Net.BCrypt.HashPassword("Correct@123"));
        userRepo.Setup(r => r.GetByEmailAsync("alice@example.com")).ReturnsAsync(user);

        var sut = CreateAuthService(userRepo.Object, Mock.Of<IJwtTokenService>());

        await Assert.ThrowsAsync<UnauthorizedException>(() =>
            sut.LoginAsync(new LoginDto { Email = "alice@example.com", Password = "WrongPassword" }));
    }

    [Fact]
    public async Task AuthService_LoginAsync_NonExistentEmail_ThrowsUnauthorizedException()
    {
        var userRepo = new Mock<IUserRepository>();
        userRepo.Setup(r => r.GetByEmailAsync("nobody@example.com")).ReturnsAsync((User?)null);

        var sut = CreateAuthService(userRepo.Object, Mock.Of<IJwtTokenService>());

        await Assert.ThrowsAsync<UnauthorizedException>(() =>
            sut.LoginAsync(new LoginDto { Email = "nobody@example.com", Password = "WrongPassword" }));
    }

    [Fact]
    public async Task AuthService_LoginAsync_LockedMigratedAccount_ThrowsUnauthorizedException()
    {
        var userRepo = new Mock<IUserRepository>();
        var lockedUser = new User("legacy-admin@flowforge.local", "!LOCKED_MIGRATED_ACCOUNT!", UserRole.Admin);
        userRepo.Setup(r => r.GetByEmailAsync("legacy-admin@flowforge.local")).ReturnsAsync(lockedUser);

        var sut = CreateAuthService(userRepo.Object, Mock.Of<IJwtTokenService>());

        await Assert.ThrowsAsync<UnauthorizedException>(() =>
            sut.LoginAsync(new LoginDto { Email = "legacy-admin@flowforge.local", Password = "any-password" }));
    }

    [Fact]
    public async Task AuthService_RefreshAsync_RevokedToken_RevokesAllUserTokensAndThrowsUnauthorized()
    {
        var userRepo = new Mock<IUserRepository>();
        var revoked = new RefreshToken(42, "hash", DateTime.UtcNow.AddDays(1), DateTime.UtcNow)
        {
            RevokedAtUtc = DateTime.UtcNow.AddMinutes(-1)
        };
        userRepo.Setup(r => r.GetRefreshTokenByHashAsync(It.IsAny<string>())).ReturnsAsync(revoked);

        var sut = CreateAuthService(userRepo.Object, Mock.Of<IJwtTokenService>());

        await Assert.ThrowsAsync<UnauthorizedException>(() =>
            sut.RefreshAsync(new RefreshTokenRequestDto { RefreshToken = "12345678901234567890" }));

        userRepo.Verify(r => r.RevokeAllActiveRefreshTokensForUserAsync(42, It.IsAny<DateTime>()), Times.Once);
    }

    [Theory]
    [InlineData(null)]
    [InlineData("")]
    [InlineData("   ")]
    [InlineData("wrong-secret")]
    public async Task WebhookService_TriggerAsync_InvalidSecret_ThrowsUnauthorizedException(string? providedSecret)
    {
        var triggerRepo = new Mock<ITriggerRepository>();
        triggerRepo.Setup(r => r.GetTriggerWithWorkflowByIdAsync(1)).ReturnsAsync(CreateWebhookTrigger(WorkflowStatus.Active));

        var sut = new WebhookService(triggerRepo.Object, Mock.Of<IBackgroundJobClient>(), NullLogger<WebhookService>.Instance);

        await Assert.ThrowsAsync<UnauthorizedException>(() => sut.TriggerAsync(1, providedSecret));
    }

    [Fact]
    public async Task WebhookService_TriggerAsync_MissingTrigger_ThrowsUnauthorizedException()
    {
        var triggerRepo = new Mock<ITriggerRepository>();
        triggerRepo.Setup(r => r.GetTriggerWithWorkflowByIdAsync(999)).ReturnsAsync((Trigger?)null);

        var sut = new WebhookService(triggerRepo.Object, Mock.Of<IBackgroundJobClient>(), NullLogger<WebhookService>.Instance);

        var ex = await Assert.ThrowsAsync<UnauthorizedException>(() => sut.TriggerAsync(999, "some-secret"));
        Assert.Equal("Invalid webhook request.", ex.Message);
    }

    [Fact]
    public async Task WebhookService_TriggerAsync_NonWebhookTrigger_ThrowsUnauthorizedException()
    {
        var trigger = new Trigger(1, "{\"cron\":\"*/1 * * * *\"}", TriggerType.Schedule)
        {
            Id = 1,
            Workflow = new Workflow("Flow", 1) { Id = 1, Status = WorkflowStatus.Active }
        };
        var triggerRepo = new Mock<ITriggerRepository>();
        triggerRepo.Setup(r => r.GetTriggerWithWorkflowByIdAsync(1)).ReturnsAsync(trigger);

        var sut = new WebhookService(triggerRepo.Object, Mock.Of<IBackgroundJobClient>(), NullLogger<WebhookService>.Instance);

        var ex = await Assert.ThrowsAsync<UnauthorizedException>(() => sut.TriggerAsync(1, "valid-secret"));
        Assert.Equal("Invalid webhook request.", ex.Message);
    }

    [Fact]
    public async Task WebhookService_TriggerAsync_DraftWorkflow_ThrowsConflictException()
    {
        var triggerRepo = new Mock<ITriggerRepository>();
        triggerRepo.Setup(r => r.GetTriggerWithWorkflowByIdAsync(1)).ReturnsAsync(CreateWebhookTrigger(WorkflowStatus.Draft));

        var sut = new WebhookService(triggerRepo.Object, Mock.Of<IBackgroundJobClient>(), NullLogger<WebhookService>.Instance);

        await Assert.ThrowsAsync<ConflictException>(() => sut.TriggerAsync(1, "valid-secret"));
    }

    [Fact]
    public async Task WebhookService_TriggerAsync_Sha256SecretAndActiveWorkflow_EnqueuesHangfireJob()
    {
        var rawSecret = "server-generated-32-byte-secret";
        var sha256Hex = Convert.ToHexString(SHA256.HashData(Encoding.UTF8.GetBytes(rawSecret)));
        var workflow = new Workflow("Webhook Flow", userId: 1)
        {
            Id = 10,
            Status = WorkflowStatus.Active,
            Steps = [new Step(10, 0, "{\"message\":\"ok\"}", ActionType.WriteLog) { Id = 1 }]
        };
        var trigger = new Trigger(10, $"{{\"secretSha256\":\"{sha256Hex}\"}}", TriggerType.Webhook)
        {
            Id = 2,
            Workflow = workflow
        };

        var triggerRepo = new Mock<ITriggerRepository>();
        triggerRepo.Setup(r => r.GetTriggerWithWorkflowByIdAsync(2)).ReturnsAsync(trigger);

        var jobClient = new Mock<IBackgroundJobClient>();
        jobClient.Setup(c => c.Create(It.IsAny<Job>(), It.IsAny<IState>())).Returns("job-42");

        var sut = new WebhookService(triggerRepo.Object, jobClient.Object, NullLogger<WebhookService>.Instance);

        var response = await sut.TriggerAsync(2, rawSecret);

        Assert.Equal("job-42", response.JobId);
        Assert.Equal("Enqueued", response.Status);
        jobClient.Verify(c => c.Create(
            It.Is<Job>(j => j.Type == typeof(IWorkflowJobRunner) && j.Method.Name == nameof(IWorkflowJobRunner.RunWebhookWorkflowAsync)),
            It.IsAny<EnqueuedState>()), Times.Once);
    }

    [Fact]
    public async Task WebhookService_TriggerAsync_LegacyBCryptHash_StillAuthenticates()
    {
        var hashedConfig = $"{{\"secretHash\":\"{BCrypt.Net.BCrypt.HashPassword("hashed-secret")}\"}}";
        var workflow = new Workflow("Webhook Flow", userId: 1)
        {
            Id = 10,
            Status = WorkflowStatus.Active,
            Steps = [new Step(10, 0, "{\"message\":\"ok\"}", ActionType.WriteLog) { Id = 1 }]
        };
        var trigger = new Trigger(10, hashedConfig, TriggerType.Webhook) { Id = 2, Workflow = workflow };

        var triggerRepo = new Mock<ITriggerRepository>();
        triggerRepo.Setup(r => r.GetTriggerWithWorkflowByIdAsync(2)).ReturnsAsync(trigger);

        var jobClient = new Mock<IBackgroundJobClient>();
        jobClient.Setup(c => c.Create(It.IsAny<Job>(), It.IsAny<IState>())).Returns("job-99");

        var sut = new WebhookService(triggerRepo.Object, jobClient.Object, NullLogger<WebhookService>.Instance);

        var response = await sut.TriggerAsync(2, "hashed-secret");

        Assert.Equal("job-99", response.JobId);
        Assert.Equal("Enqueued", response.Status);
    }

    [Fact]
    public async Task WorkflowJobRunner_RunScheduledWorkflowAsync_SkipsWhenExecutionAlreadyRunning()
    {
        var workflow = new Workflow("Scheduled Flow", userId: 1)
        {
            Id = 5,
            Status = WorkflowStatus.Active,
            Steps = [new Step(5, 0, "{\"message\":\"tick\"}", ActionType.WriteLog) { Id = 1 }]
        };
        var trigger = new Trigger(5, "{\"cron\":\"*/1 * * * *\"}", TriggerType.Schedule)
        {
            Id = 7,
            Workflow = workflow
        };

        var triggerRepo = new Mock<ITriggerRepository>();
        triggerRepo.Setup(r => r.GetTriggerWithWorkflowByIdAsync(7)).ReturnsAsync(trigger);

        var execRepo = new Mock<IExecutionRepository>();
        execRepo.Setup(r => r.HasRunningExecutionAsync(5)).ReturnsAsync(true);

        var executor = new Mock<IWorkflowExecutor>();

        var sut = new WorkflowJobRunner(
            triggerRepo.Object,
            Mock.Of<IWorkflowRepository>(),
            execRepo.Object,
            executor.Object,
            Mock.Of<IRecurringJobManager>(),
            new ConfigurationBuilder().Build(),
            TimeProvider.System,
            NullLogger<WorkflowJobRunner>.Instance);

        await sut.RunScheduledWorkflowAsync(5, 7);

        executor.Verify(e => e.ExecuteAsync(It.IsAny<int>(), It.IsAny<TriggerType>()), Times.Never);
    }

    [Fact]
    public async Task WorkflowJobRunner_PruneOldExecutionsAsync_CallsRepositoryWithConfiguredRetention()
    {
        var execRepo = new Mock<IExecutionRepository>();
        execRepo.Setup(r => r.DeleteCompletedExecutionsOlderThanAsync(It.IsAny<DateTime>())).ReturnsAsync(3);

        var config = new ConfigurationBuilder()
            .AddInMemoryCollection(new Dictionary<string, string?> { ["Retention:ExecutionLogDays"] = "14" })
            .Build();

        var sut = new WorkflowJobRunner(
            Mock.Of<ITriggerRepository>(),
            Mock.Of<IWorkflowRepository>(),
            execRepo.Object,
            Mock.Of<IWorkflowExecutor>(),
            Mock.Of<IRecurringJobManager>(),
            config,
            TimeProvider.System,
            NullLogger<WorkflowJobRunner>.Instance);

        await sut.PruneOldExecutionsAsync();

        execRepo.Verify(r => r.DeleteCompletedExecutionsOlderThanAsync(
            It.Is<DateTime>(dt => dt < DateTime.UtcNow.AddDays(-13) && dt > DateTime.UtcNow.AddDays(-15))),
            Times.Once);
    }

    private static Trigger CreateWebhookTrigger(WorkflowStatus status)
    {
        var workflow = new Workflow("Webhook Flow", userId: 1)
        {
            Id = 10,
            Status = status,
            Steps = [new Step(10, 0, "{\"message\":\"ok\"}", ActionType.WriteLog) { Id = 1 }]
        };

        return new Trigger(10, "{\"secret\":\"valid-secret\"}", TriggerType.Webhook)
        {
            Id = 1,
            Workflow = workflow
        };
    }
}
