using FlowForge.Exceptions;
using FlowForge.Models.DTOs;
using FlowForge.Models.Entities;
using FlowForge.Models.Enums;
using FlowForge.Repositories.Interfaces;
using FlowForge.Services;
using FlowForge.Services.Auth;
using FlowForge.Services.Automation;
using Moq;

namespace FlowForge.Tests;

public class WorkflowServiceTests
{
    private readonly Mock<IWorkflowRepository> _workflowRepo = new();
    private readonly Mock<ITriggerRepository> _triggerRepo = new();
    private readonly Mock<IScheduleSyncService> _scheduleSync = new();
    private readonly Mock<ICurrentUserService> _currentUser = new();

    private WorkflowService CreateSut(int userId = 1, bool isAdmin = false)
    {
        _currentUser.Setup(u => u.UserId).Returns(userId);
        _currentUser.Setup(u => u.IsAdmin).Returns(isAdmin);
        return new WorkflowService(
            _workflowRepo.Object,
            _triggerRepo.Object,
            _scheduleSync.Object,
            _currentUser.Object);
    }

    [Fact]
    public async Task CreateWorkflowAsync_AssignsCurrentUserId()
    {
        Workflow? captured = null;
        _workflowRepo
            .Setup(r => r.CreateWorkflowAsync(It.IsAny<Workflow>()))
            .ReturnsAsync((Workflow w) => { captured = w; return w; });

        var result = await CreateSut(userId: 42).CreateWorkflowAsync(new CreateWorkflowDto { Name = "My Flow" });

        Assert.NotNull(captured);
        Assert.Equal(42, result.UserId);
        Assert.Equal("My Flow", result.Name);
        Assert.Equal(WorkflowStatus.Draft, result.Status);
    }

    [Fact]
    public async Task GetAllWorkflowsAsync_RegularUser_QueriesOnlyOwnWorkflows()
    {
        _workflowRepo.Setup(r => r.GetWorkflowsByUserIdAsync(7)).ReturnsAsync([new Workflow("Own", 7)]);

        var result = await CreateSut(userId: 7, isAdmin: false).GetAllWorkflowsAsync();

        Assert.Single(result);
        _workflowRepo.Verify(r => r.GetWorkflowsByUserIdAsync(7), Times.Once);
        _workflowRepo.Verify(r => r.GetAllWorkflowsAsync(), Times.Never);
    }

    [Fact]
    public async Task GetAllWorkflowsAsync_Admin_QueriesAllWorkflows()
    {
        _workflowRepo.Setup(r => r.GetAllWorkflowsAsync()).ReturnsAsync([new Workflow("A", 1), new Workflow("B", 2)]);

        var result = await CreateSut(userId: 99, isAdmin: true).GetAllWorkflowsAsync();

        Assert.Equal(2, result.Count);
        _workflowRepo.Verify(r => r.GetAllWorkflowsAsync(), Times.Once);
    }

    [Fact]
    public async Task GetWorkflowByIdAsync_OtherUsersWorkflow_ThrowsForbiddenException()
    {
        _workflowRepo.Setup(r => r.GetWorkflowByIdAsync(10)).ReturnsAsync(new Workflow("Private", userId: 1) { Id = 10 });

        await Assert.ThrowsAsync<ForbiddenException>(() => CreateSut(userId: 2, isAdmin: false).GetWorkflowByIdAsync(10));
    }

    [Fact]
    public async Task GetWorkflowByIdAsync_AdminAccessingOtherUsersWorkflow_Succeeds()
    {
        var wf = new Workflow("Private", userId: 1) { Id = 10 };
        _workflowRepo.Setup(r => r.GetWorkflowByIdAsync(10)).ReturnsAsync(wf);

        var result = await CreateSut(userId: 99, isAdmin: true).GetWorkflowByIdAsync(10);

        Assert.Same(wf, result);
    }

    [Fact]
    public async Task UpdateWorkflowAsync_InvalidStatus_ThrowsBadRequestException()
    {
        var dto = new UpdateWorkflowDto { Name = "Bad", Status = (WorkflowStatus)999 };

        await Assert.ThrowsAsync<BadRequestException>(() => CreateSut().UpdateWorkflowAsync(1, dto));
    }

    [Fact]
    public async Task UpdateWorkflowAsync_OtherUsersWorkflow_ThrowsForbiddenException()
    {
        _workflowRepo.Setup(r => r.GetWorkflowByIdAsync(5)).ReturnsAsync(new Workflow("Other", userId: 1) { Id = 5 });

        await Assert.ThrowsAsync<ForbiddenException>(() =>
            CreateSut(userId: 2).UpdateWorkflowAsync(5, new UpdateWorkflowDto { Name = "X", Status = WorkflowStatus.Active }));
    }

    [Fact]
    public async Task UpdateWorkflowAsync_OwnerUpdatesStatus_SyncsHangfireSchedules()
    {
        var existing = new Workflow("Flow", userId: 1) { Id = 5, Status = WorkflowStatus.Draft };
        var updated = new Workflow("Flow", userId: 1) { Id = 5, Status = WorkflowStatus.Active };
        List<Trigger> triggers = [new Trigger(5, "{\"cron\":\"*/1 * * * *\"}", TriggerType.Schedule) { Id = 12 }];

        _workflowRepo.Setup(r => r.GetWorkflowByIdAsync(5)).ReturnsAsync(existing);
        _workflowRepo.Setup(r => r.UpdateWorkflowAsync(5, "Flow", WorkflowStatus.Active)).ReturnsAsync(updated);
        _triggerRepo.Setup(r => r.GetTriggersByWorkflowIdAsync(5)).ReturnsAsync(triggers);

        var result = await CreateSut(userId: 1).UpdateWorkflowAsync(5, new UpdateWorkflowDto { Name = "Flow", Status = WorkflowStatus.Active });

        Assert.Equal(WorkflowStatus.Active, result?.Status);
        _scheduleSync.Verify(s => s.SyncWorkflowTriggers(WorkflowStatus.Active, triggers), Times.Once);
    }

    [Fact]
    public async Task DeleteWorkflowAsync_OtherUsersWorkflow_ThrowsForbiddenException()
    {
        _workflowRepo.Setup(r => r.GetWorkflowByIdAsync(5)).ReturnsAsync(new Workflow("Other", userId: 1) { Id = 5 });

        await Assert.ThrowsAsync<ForbiddenException>(() => CreateSut(userId: 2).DeleteWorkflowAsync(5));
    }

    [Fact]
    public async Task DeleteWorkflowAsync_OwnerDeletes_RemovesHangfireSchedules()
    {
        var existing = new Workflow("Flow", userId: 1) { Id = 5 };
        List<Trigger> triggers = [new Trigger(5, "{\"cron\":\"*/1 * * * *\"}", TriggerType.Schedule) { Id = 21 }];

        _workflowRepo.Setup(r => r.GetWorkflowByIdAsync(5)).ReturnsAsync(existing);
        _triggerRepo.Setup(r => r.GetTriggersByWorkflowIdAsync(5)).ReturnsAsync(triggers);
        _workflowRepo.Setup(r => r.DeleteWorkflowAsync(5)).ReturnsAsync(true);

        var deleted = await CreateSut(userId: 1).DeleteWorkflowAsync(5);

        Assert.True(deleted);
        _scheduleSync.Verify(s => s.RemoveTriggers(It.Is<IEnumerable<int>>(ids => ids.SequenceEqual(new[] { 21 }))), Times.Once);
    }
}
