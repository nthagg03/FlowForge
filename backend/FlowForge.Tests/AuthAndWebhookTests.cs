using FlowForge.Exceptions;
using FlowForge.Models.DTOs;
using FlowForge.Models.Entities;
using FlowForge.Models.Enums;
using FlowForge.Repositories.Interfaces;
using FlowForge.Services.Auth;
using FlowForge.Services.Automation;
using Hangfire;
using Hangfire.Common;
using Hangfire.States;
using Microsoft.Extensions.Logging.Abstractions;
using Microsoft.Extensions.Options;
using Moq;

namespace FlowForge.Tests;

public class AuthAndWebhookTests
{
    private static AuthService CreateAuthService(IUserRepository userRepo, IJwtTokenService jwtService) =>
        new(userRepo, jwtService, Options.Create(new JwtOptions()), TimeProvider.System);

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
    public async Task AuthService_RefreshAsync_RevokedToken_ThrowsUnauthorizedException()
    {
        var userRepo = new Mock<IUserRepository>();
        var revoked = new RefreshToken(1, "hash", DateTime.UtcNow.AddDays(1), DateTime.UtcNow)
        {
            RevokedAtUtc = DateTime.UtcNow.AddMinutes(-1)
        };
        userRepo.Setup(r => r.GetRefreshTokenByHashAsync(It.IsAny<string>())).ReturnsAsync(revoked);

        var sut = CreateAuthService(userRepo.Object, Mock.Of<IJwtTokenService>());

        await Assert.ThrowsAsync<UnauthorizedException>(() =>
            sut.RefreshAsync(new RefreshTokenRequestDto { RefreshToken = "12345678901234567890" }));
    }

    [Theory]
    [InlineData(null)]
    [InlineData("")]
    [InlineData("wrong-secret")]
    public async Task WebhookService_TriggerAsync_InvalidSecret_ThrowsUnauthorizedException(string? providedSecret)
    {
        var triggerRepo = new Mock<ITriggerRepository>();
        triggerRepo.Setup(r => r.GetTriggerWithWorkflowByIdAsync(1)).ReturnsAsync(CreateWebhookTrigger(WorkflowStatus.Active));

        var sut = new WebhookService(triggerRepo.Object, Mock.Of<IBackgroundJobClient>(), NullLogger<WebhookService>.Instance);

        await Assert.ThrowsAsync<UnauthorizedException>(() => sut.TriggerAsync(1, providedSecret));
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
    public async Task WebhookService_TriggerAsync_NonWebhookTrigger_ThrowsBadRequestException()
    {
        var trigger = new Trigger(1, "{\"cron\":\"*/1 * * * *\"}", TriggerType.Schedule)
        {
            Id = 1,
            Workflow = new Workflow("Flow", 1) { Id = 1, Status = WorkflowStatus.Active }
        };
        var triggerRepo = new Mock<ITriggerRepository>();
        triggerRepo.Setup(r => r.GetTriggerWithWorkflowByIdAsync(1)).ReturnsAsync(trigger);

        var sut = new WebhookService(triggerRepo.Object, Mock.Of<IBackgroundJobClient>(), NullLogger<WebhookService>.Instance);

        await Assert.ThrowsAsync<BadRequestException>(() => sut.TriggerAsync(1, "valid-secret"));
    }

    [Fact]
    public async Task WebhookService_TriggerAsync_ValidSecretAndActiveWorkflow_EnqueuesHangfireJob()
    {
        var triggerRepo = new Mock<ITriggerRepository>();
        triggerRepo.Setup(r => r.GetTriggerWithWorkflowByIdAsync(1)).ReturnsAsync(CreateWebhookTrigger(WorkflowStatus.Active));

        var jobClient = new Mock<IBackgroundJobClient>();
        jobClient
            .Setup(c => c.Create(It.IsAny<Job>(), It.IsAny<IState>()))
            .Returns("job-42");

        var sut = new WebhookService(triggerRepo.Object, jobClient.Object, NullLogger<WebhookService>.Instance);

        var response = await sut.TriggerAsync(1, "valid-secret");

        Assert.Equal("job-42", response.JobId);
        Assert.Equal("Enqueued", response.Status);
        jobClient.Verify(c => c.Create(
            It.Is<Job>(j => j.Type == typeof(IWorkflowJobRunner) && j.Method.Name == nameof(IWorkflowJobRunner.RunWebhookWorkflowAsync)),
            It.IsAny<EnqueuedState>()), Times.Once);
    }

    [Fact]
    public async Task WebhookService_TriggerAsync_HashedSecretAndActiveWorkflow_EnqueuesHangfireJob()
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
