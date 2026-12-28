using System.Security.Cryptography;
using FlowForge.Exceptions;
using FlowForge.Models.Entities;
using FlowForge.Models.Enums;
using FlowForge.Repositories.Interfaces;
using FlowForge.Services.ExecutionEngine;
using FlowForge.Services.Security;
using Microsoft.Extensions.Hosting;
using Microsoft.Extensions.Logging.Abstractions;
using Moq;

namespace FlowForge.Tests;

public class WorkflowExecutorTests
{
    private readonly Mock<IWorkflowRepository> _workflowRepo = new();
    private readonly Mock<IExecutionRepository> _executionRepo = new();
    private readonly Mock<IActionHandlerResolver> _handlerResolver = new();
    private readonly Mock<IConfigProtectionService> _configProtection = new();
    private readonly ExecutionCancellationRegistry _cancellationRegistry = new();
    private readonly Mock<IHostApplicationLifetime> _hostLifetime = new();
    private readonly CancellationTokenSource _appStoppingCts = new();
    private readonly List<StepExecutionLog> _createdLogs = [];

    private WorkflowExecutor CreateSut()
    {
        _hostLifetime
            .Setup(l => l.ApplicationStopping)
            .Returns(_appStoppingCts.Token);

        _configProtection
            .Setup(p => p.Unprotect(It.IsAny<string>()))
            .Returns((string s) => s);

        _configProtection
            .Setup(p => p.Protect(It.IsAny<string>()))
            .Returns((string s) => s);

        _executionRepo
            .Setup(r => r.CreateExecutionAsync(It.IsAny<WorkflowExecution>()))
            .ReturnsAsync((WorkflowExecution e) => { e.Id = 100; return e; });

        _executionRepo
            .Setup(r => r.CreateStepLogAsync(It.IsAny<StepExecutionLog>()))
            .ReturnsAsync((StepExecutionLog l) =>
            {
                l.Id = _createdLogs.Count + 1;
                _createdLogs.Add(l);
                return l;
            });

        _executionRepo
            .Setup(r => r.SaveChangesAsync())
            .Returns(Task.CompletedTask);

        return new WorkflowExecutor(
            _workflowRepo.Object,
            _executionRepo.Object,
            _handlerResolver.Object,
            _configProtection.Object,
            _cancellationRegistry,
            _hostLifetime.Object,
            NullLogger<WorkflowExecutor>.Instance,
            TimeProvider.System);
    }

    private static Workflow CreateActiveWorkflow(params Step[] steps)
    {
        var workflow = new Workflow("Test Pipeline", userId: 1)
        {
            Id = 1,
            Status = WorkflowStatus.Active,
            Steps = steps.ToList()
        };
        return workflow;
    }

    [Fact]
    public async Task ExecuteAsync_MissingWorkflow_ThrowsNotFoundException()
    {
        _workflowRepo.Setup(r => r.GetWorkflowWithStepsAsync(99)).ReturnsAsync((Workflow?)null);

        await Assert.ThrowsAsync<NotFoundException>(() => CreateSut().ExecuteAsync(99, TriggerType.Manual));
    }

    [Fact]
    public async Task ExecuteAsync_NonActiveWorkflow_ThrowsConflictException()
    {
        var workflow = new Workflow("Draft", userId: 1) { Id = 1, Status = WorkflowStatus.Draft };
        _workflowRepo.Setup(r => r.GetWorkflowWithStepsAsync(1)).ReturnsAsync(workflow);

        await Assert.ThrowsAsync<ConflictException>(() => CreateSut().ExecuteAsync(1, TriggerType.Manual));
    }

    [Fact]
    public async Task ExecuteAsync_WorkflowWithNoSteps_ThrowsBadRequestException()
    {
        _workflowRepo.Setup(r => r.GetWorkflowWithStepsAsync(1)).ReturnsAsync(CreateActiveWorkflow());

        await Assert.ThrowsAsync<BadRequestException>(() => CreateSut().ExecuteAsync(1, TriggerType.Manual));
    }

    [Fact]
    public async Task ExecuteAsync_AllStepsSucceed_RunsInOrderTruncatesOutputAndFinalizesSuccess()
    {
        var step2 = new Step(1, 1, "{\"message\":\"second\"}", ActionType.WriteLog) { Id = 2 };
        var step1 = new Step(1, 0, "{\"message\":\"first\"}", ActionType.WriteLog) { Id = 1 };
        _workflowRepo.Setup(r => r.GetWorkflowWithStepsAsync(1)).ReturnsAsync(CreateActiveWorkflow(step2, step1));

        var executedConfigs = new List<string>();
        var handler = new Mock<IActionHandler>();
        handler
            .Setup(h => h.ExecuteAsync(It.IsAny<string>(), It.IsAny<CancellationToken>()))
            .ReturnsAsync((string cfg, CancellationToken _) =>
            {
                executedConfigs.Add(cfg);
                return ActionExecutionResult.Succeeded(new string('x', 2500));
            });
        _handlerResolver.Setup(r => r.GetHandler(ActionType.WriteLog)).Returns(handler.Object);

        var execution = await CreateSut().ExecuteAsync(1, TriggerType.Manual);

        Assert.Equal(ExecutionStatus.Success, execution.Status);
        Assert.NotNull(execution.CompletedAt);
        Assert.Equal(["{\"message\":\"first\"}", "{\"message\":\"second\"}"], executedConfigs);
        Assert.Equal(2, _createdLogs.Count);
        Assert.All(_createdLogs, log =>
        {
            Assert.Equal(ExecutionStatus.Success, log.Status);
            Assert.Equal(1, log.AttemptCount);
            Assert.Equal(2000, log.Output?.Length);
        });
    }

    [Fact]
    public async Task ExecuteAsync_RetryableFailureThenSuccess_RetriesAndSucceeds()
    {
        var step = new Step(1, 0, "{\"url\":\"https://example.com\",\"method\":\"GET\"}", ActionType.CallApi) { Id = 1 };
        _workflowRepo.Setup(r => r.GetWorkflowWithStepsAsync(1)).ReturnsAsync(CreateActiveWorkflow(step));

        var attempts = 0;
        var handler = new Mock<IActionHandler>();
        handler
            .Setup(h => h.ExecuteAsync(It.IsAny<string>(), It.IsAny<CancellationToken>()))
            .ReturnsAsync(() => ++attempts == 1
                ? ActionExecutionResult.Failed("500 error", isRetryable: true)
                : ActionExecutionResult.Succeeded("200 OK"));
        _handlerResolver.Setup(r => r.GetHandler(ActionType.CallApi)).Returns(handler.Object);

        var execution = await CreateSut().ExecuteAsync(1, TriggerType.Manual);

        Assert.Equal(ExecutionStatus.Success, execution.Status);
        Assert.Single(_createdLogs);
        Assert.Equal(2, _createdLogs[0].AttemptCount);
        Assert.Equal("200 OK", _createdLogs[0].Output);
    }

    [Fact]
    public async Task ExecuteAsync_AlwaysRetryableFailure_RetriesThreeTimesAndSkipsRemainingSteps()
    {
        var step1 = new Step(1, 0, "{}", ActionType.CallApi) { Id = 1 };
        var step2 = new Step(1, 1, "{}", ActionType.WriteLog) { Id = 2 };
        _workflowRepo.Setup(r => r.GetWorkflowWithStepsAsync(1)).ReturnsAsync(CreateActiveWorkflow(step1, step2));

        var callApiHandler = new Mock<IActionHandler>();
        callApiHandler
            .Setup(h => h.ExecuteAsync(It.IsAny<string>(), It.IsAny<CancellationToken>()))
            .ReturnsAsync(ActionExecutionResult.Failed("503 Service Unavailable", isRetryable: true));
        var writeLogHandler = new Mock<IActionHandler>();

        _handlerResolver.Setup(r => r.GetHandler(ActionType.CallApi)).Returns(callApiHandler.Object);
        _handlerResolver.Setup(r => r.GetHandler(ActionType.WriteLog)).Returns(writeLogHandler.Object);

        var execution = await CreateSut().ExecuteAsync(1, TriggerType.Manual);

        Assert.Equal(ExecutionStatus.Failed, execution.Status);
        Assert.NotNull(execution.CompletedAt);
        Assert.Single(_createdLogs);
        Assert.Equal(3, _createdLogs[0].AttemptCount);
        Assert.Equal(ExecutionStatus.Failed, _createdLogs[0].Status);
        Assert.Equal("503 Service Unavailable", _createdLogs[0].ErrorMessage);
        writeLogHandler.Verify(h => h.ExecuteAsync(It.IsAny<string>(), It.IsAny<CancellationToken>()), Times.Never);
    }

    [Fact]
    public async Task ExecuteAsync_NonRetryableFailure_StopsAfterOneAttemptAndSkipsNextStep()
    {
        var step1 = new Step(1, 0, "{}", ActionType.CallApi) { Id = 1 };
        var step2 = new Step(1, 1, "{}", ActionType.WriteLog) { Id = 2 };
        _workflowRepo.Setup(r => r.GetWorkflowWithStepsAsync(1)).ReturnsAsync(CreateActiveWorkflow(step1, step2));

        var callApiHandler = new Mock<IActionHandler>();
        callApiHandler
            .Setup(h => h.ExecuteAsync(It.IsAny<string>(), It.IsAny<CancellationToken>()))
            .ReturnsAsync(ActionExecutionResult.Failed("404 Not Found", isRetryable: false));
        _handlerResolver.Setup(r => r.GetHandler(ActionType.CallApi)).Returns(callApiHandler.Object);

        var execution = await CreateSut().ExecuteAsync(1, TriggerType.Manual);

        Assert.Equal(ExecutionStatus.Failed, execution.Status);
        Assert.Single(_createdLogs);
        Assert.Equal(1, _createdLogs[0].AttemptCount);
        callApiHandler.Verify(h => h.ExecuteAsync(It.IsAny<string>(), It.IsAny<CancellationToken>()), Times.Once);
    }

    [Fact]
    public async Task ExecuteAsync_HandlerThrowsUnhandledException_FinalizesAsFailedWithoutPropagating()
    {
        var step = new Step(1, 0, "{}", ActionType.WriteLog) { Id = 1 };
        _workflowRepo.Setup(r => r.GetWorkflowWithStepsAsync(1)).ReturnsAsync(CreateActiveWorkflow(step));

        var handler = new Mock<IActionHandler>();
        handler
            .Setup(h => h.ExecuteAsync(It.IsAny<string>(), It.IsAny<CancellationToken>()))
            .ThrowsAsync(new InvalidOperationException("Boom"));
        _handlerResolver.Setup(r => r.GetHandler(ActionType.WriteLog)).Returns(handler.Object);

        var execution = await CreateSut().ExecuteAsync(1, TriggerType.Manual);

        Assert.Equal(ExecutionStatus.Failed, execution.Status);
        Assert.NotNull(execution.CompletedAt);
        Assert.Contains("Boom", _createdLogs[0].ErrorMessage);
        Assert.Equal(1, _createdLogs[0].AttemptCount);
    }

    [Fact]
    public async Task ExecuteAsync_HandlerThrowsOperationCanceledException_MarksStepAndExecutionFailed()
    {
        var step = new Step(1, 0, "{}", ActionType.CallApi) { Id = 1 };
        _workflowRepo.Setup(r => r.GetWorkflowWithStepsAsync(1)).ReturnsAsync(CreateActiveWorkflow(step));

        var handler = new Mock<IActionHandler>();
        handler
            .Setup(h => h.ExecuteAsync(It.IsAny<string>(), It.IsAny<CancellationToken>()))
            .ThrowsAsync(new OperationCanceledException());
        _handlerResolver.Setup(r => r.GetHandler(ActionType.CallApi)).Returns(handler.Object);

        var execution = await CreateSut().ExecuteAsync(1, TriggerType.Manual);

        Assert.Equal(ExecutionStatus.Failed, execution.Status);
        Assert.Equal(ExecutionStatus.Failed, _createdLogs[0].Status);
        Assert.Equal(1, _createdLogs[0].AttemptCount);
    }

    [Fact]
    public async Task ExecuteAsync_UnreadableEncryptedConfig_MarksNonRetryableFailedWithoutCallingHandler()
    {
        var step = new Step(1, 0, "enc:v1:corrupted", ActionType.CallApi) { Id = 1 };
        _workflowRepo.Setup(r => r.GetWorkflowWithStepsAsync(1)).ReturnsAsync(CreateActiveWorkflow(step));

        var handler = new Mock<IActionHandler>();
        _handlerResolver.Setup(r => r.GetHandler(ActionType.CallApi)).Returns(handler.Object);

        var sut = CreateSut();
        _configProtection.Setup(p => p.Unprotect("enc:v1:corrupted")).Throws(new CryptographicException("bad key"));

        var execution = await sut.ExecuteAsync(1, TriggerType.Manual);

        Assert.Equal(ExecutionStatus.Failed, execution.Status);
        Assert.Equal(1, _createdLogs[0].AttemptCount);
        Assert.Contains("decrypted", _createdLogs[0].ErrorMessage);
        handler.Verify(h => h.ExecuteAsync(It.IsAny<string>(), It.IsAny<CancellationToken>()), Times.Never);
    }

    [Fact]
    public async Task ExecuteAsync_LongErrorMessage_TruncatesTo4000Characters()
    {
        var step = new Step(1, 0, "{}", ActionType.WriteLog) { Id = 1 };
        _workflowRepo.Setup(r => r.GetWorkflowWithStepsAsync(1)).ReturnsAsync(CreateActiveWorkflow(step));

        var handler = new Mock<IActionHandler>();
        handler
            .Setup(h => h.ExecuteAsync(It.IsAny<string>(), It.IsAny<CancellationToken>()))
            .ReturnsAsync(ActionExecutionResult.Failed(new string('e', 5000), isRetryable: false));
        _handlerResolver.Setup(r => r.GetHandler(ActionType.WriteLog)).Returns(handler.Object);

        var execution = await CreateSut().ExecuteAsync(1, TriggerType.Manual);

        Assert.Equal(ExecutionStatus.Failed, execution.Status);
        Assert.Equal(4000, _createdLogs[0].ErrorMessage?.Length);
    }

    [Fact]
    public async Task ExecuteAsync_CancelledViaRegistry_MarksStepAndExecutionCancelled()
    {
        var step1 = new Step(1, 0, "{}", ActionType.CallApi) { Id = 1 };
        var step2 = new Step(1, 1, "{}", ActionType.WriteLog) { Id = 2 };
        _workflowRepo.Setup(r => r.GetWorkflowWithStepsAsync(1)).ReturnsAsync(CreateActiveWorkflow(step1, step2));

        var started = new TaskCompletionSource();
        var handler = new Mock<IActionHandler>();
        handler
            .Setup(h => h.ExecuteAsync(It.IsAny<string>(), It.IsAny<CancellationToken>()))
            .Returns(async (string _, CancellationToken ct) =>
            {
                started.SetResult();
                await Task.Delay(TimeSpan.FromSeconds(30), ct);
                return ActionExecutionResult.Succeeded("never");
            });
        _handlerResolver.Setup(r => r.GetHandler(ActionType.CallApi)).Returns(handler.Object);

        var runTask = CreateSut().ExecuteAsync(1, TriggerType.Manual);
        await started.Task;
        Assert.True(_cancellationRegistry.TryCancel(100));

        var execution = await runTask;

        Assert.Equal(ExecutionStatus.Cancelled, execution.Status);
        Assert.Single(_createdLogs);
        Assert.Equal(ExecutionStatus.Cancelled, _createdLogs[0].Status);
        Assert.False(_cancellationRegistry.TryCancel(100));
    }
}
