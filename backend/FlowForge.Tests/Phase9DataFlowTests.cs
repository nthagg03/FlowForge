using System.Net;
using System.Net.Http.Headers;
using System.Net.Http.Json;
using System.Text;
using FlowForge.Data;
using FlowForge.Exceptions;
using FlowForge.Models.DTOs;
using FlowForge.Models.Enums;
using FlowForge.Services;
using FlowForge.Services.Automation;
using FlowForge.Services.ExecutionEngine;
using FlowForge.Services.Security;
using Hangfire;
using Hangfire.Common;
using Hangfire.States;
using Microsoft.AspNetCore.Hosting;
using Microsoft.AspNetCore.Mvc.Testing;
using Microsoft.AspNetCore.TestHost;
using Microsoft.Data.Sqlite;
using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Infrastructure;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.DependencyInjection.Extensions;
using Microsoft.Extensions.Logging.Abstractions;
using Moq;

namespace FlowForge.Tests;

public class Phase9DataFlowTests
{
    [Fact]
    public void ExpressionResolver_ResolvesNestedArrayAndCallApiBodyShorthand()
    {
        var context = new WorkflowExecutionContext();
        context.RecordStepOutput(1, """
            {"statusCode":200,"reasonPhrase":"OK","body":{"exchangeRate":25450,"recipient":"ops@example.com","items":[{"name":"first"}]}}
            """);

        var ok = ExecutionExpressionResolver.TryResolveStepConfig(
            ActionType.SendEmail,
            """{"to":"{{steps.1.output.recipient}}","subject":"Rate {{steps.1.output.exchangeRate}}","body":"Status {{steps.1.output.statusCode}} - {{steps.1.output.items.0.name}}"}""",
            currentStepNumber: 2,
            context,
            out var resolved,
            out var error);

        Assert.True(ok, error);
        Assert.Contains("ops@example.com", resolved);
        Assert.Contains("Rate 25450", resolved);
        Assert.Contains("Status 200 - first", resolved);
    }

    [Fact]
    public void ExpressionResolver_RejectsInvalidSyntaxFutureStepMissingPathNullAndCrossContext()
    {
        var ctx1 = new WorkflowExecutionContext();
        var ctx2 = new WorkflowExecutionContext();
        ctx1.RecordStepOutput(1, """{"rate":42,"empty":null}""");

        Assert.False(ExecutionExpressionResolver.TryResolveStepConfig(
            ActionType.WriteLog, """{"message":"{{bad}}"}""", 2, ctx1, out _, out _));

        Assert.False(ExecutionExpressionResolver.TryResolveStepConfig(
            ActionType.WriteLog, """{"message":"{{steps.2.output.rate}}"}""", 2, ctx1, out _, out _));

        Assert.False(ExecutionExpressionResolver.TryResolveStepConfig(
            ActionType.WriteLog, """{"message":"{{steps.1.output.missing}}"}""", 2, ctx1, out _, out _));

        Assert.False(ExecutionExpressionResolver.TryResolveStepConfig(
            ActionType.WriteLog, """{"message":"{{steps.1.output.empty}}"}""", 2, ctx1, out _, out _));

        // Isolation between executions: ctx2 cannot read ctx1 outputs.
        Assert.False(ExecutionExpressionResolver.TryResolveStepConfig(
            ActionType.WriteLog, """{"message":"{{steps.1.output.rate}}"}""", 2, ctx2, out _, out _));
    }

    [Theory]
    [InlineData(ActionType.CallApi, """{"url":"{{steps.1.output.nextUrl}}","method":"GET"}""", true)]
    [InlineData(ActionType.CallApi, """{"url":"https://api.example.com/{{steps.1.output.id}}","method":"GET"}""", true)]
    [InlineData(ActionType.CallApi, """{"url":"https://api.example.com/{{unclosed","method":"GET"}""", false)]
    [InlineData(ActionType.CallApi, """{"url":"https://api.example.com/users","method":"POST","body":"{\"user\":{\"name\":\"a\"}}"}""", true)]
    [InlineData(ActionType.CallApi, """{"url":"https://api.example.com/users","method":"POST","body":"{\"user\":{\"name\":\"{{steps.1.output.name}}\"}}"}""", true)]
    [InlineData(ActionType.SendEmail, """{"to":"{{steps.1.output.email}}","subject":"Hi","body":"Body"}""", true)]
    [InlineData(ActionType.SendEmail, """{"to":"not-an-email","subject":"Hi","body":"Body"}""", false)]
    [InlineData(ActionType.WriteLog, """{"message":"plain literal message"}""", true)]
    [InlineData(ActionType.WriteLog, """{"message":"literal closing braces }}"}""", true)]
    [InlineData(ActionType.WriteLog, """{"message":"escaped \\{{not.an.expr}}"}""", true)]
    [InlineData(ActionType.WriteLog, """{"message":"bad {{foo}}"}""", false)]
    public void ConfigurationJsonValidator_ValidatesExpressionSyntax(ActionType type, string json, bool expected)
    {
        var actual = ConfigurationJsonValidator.TryValidateStep(type, json, out _);
        Assert.Equal(expected, actual);
    }

    [Fact]
    public void ExpressionResolver_AllowsNestedJsonClosingBracesAndEscapedOpenBraces()
    {
        var context = new WorkflowExecutionContext();
        context.RecordStepOutput(1, """{"name":"alice"}""");

        var nestedOk = ExecutionExpressionResolver.TryResolveStepConfig(
            ActionType.CallApi,
            """{"url":"https://api.example.com/users","method":"POST","body":"{\"user\":{\"name\":\"{{steps.1.output.name}}\"}}"}""",
            currentStepNumber: 2,
            context,
            out var nestedResolved,
            out var nestedError);
        Assert.True(nestedOk, nestedError);
        var resolvedDoc = System.Text.Json.JsonDocument.Parse(nestedResolved);
        var resolvedBody = resolvedDoc.RootElement.GetProperty("body").GetString();
        Assert.Equal("{\"user\":{\"name\":\"alice\"}}", resolvedBody);

        var escapedOk = ExecutionExpressionResolver.TryResolveStepConfig(
            ActionType.WriteLog,
            """{"message":"literal \\{{steps.1.output.name}} and }}"}""",
            currentStepNumber: 2,
            context,
            out var escapedResolved,
            out var escapedError);
        Assert.True(escapedOk, escapedError);
        Assert.Contains("literal {{steps.1.output.name}} and }}", escapedResolved);
    }

    [Fact]
    public void ExpressionResolver_RejectsCrLfHeaderInjectionInSendEmailSubjectOrTo()
    {
        var context = new WorkflowExecutionContext();
        context.RecordStepOutput(1, "{\"injected\":\"hello\\r\\nBcc: evil@example.com\"}");

        var subjectOk = ExecutionExpressionResolver.TryResolveStepConfig(
            ActionType.SendEmail,
            """{"to":"ops@example.com","subject":"{{steps.1.output.injected}}","body":"Body"}""",
            currentStepNumber: 2,
            context,
            out _,
            out var subjectError);
        Assert.False(subjectOk);
        Assert.Contains("subject", subjectError, StringComparison.OrdinalIgnoreCase);

        var toOk = ExecutionExpressionResolver.TryResolveStepConfig(
            ActionType.SendEmail,
            """{"to":"{{steps.1.output.injected}}","subject":"Hi","body":"Body"}""",
            currentStepNumber: 2,
            context,
            out _,
            out var toError);
        Assert.False(toOk);
        Assert.Contains("recipient", toError, StringComparison.OrdinalIgnoreCase);
    }

    [Fact]
    public async Task DataFlow_CallApiToWriteLogAndSendEmail_PassesStructuredOutputAndRedactsSnapshot()
    {
        await using var smtp = new LocalTestSmtpServer();
        var stubHttp = new StubHttpClientFactory(_ =>
            new HttpResponseMessage(HttpStatusCode.OK)
            {
                Content = new StringContent(
                    """{"exchangeRate":25100,"recipient":"finance@example.com"}""",
                    Encoding.UTF8,
                    "application/json")
            });

        await using var factory = new Phase9WebAppFactory(smtp.Port, services =>
        {
            services.RemoveAll<IHttpClientFactory>();
            services.AddSingleton<IHttpClientFactory>(stubHttp);
        });

        using var client = await factory.CreateAuthenticatedAdminClientAsync();

        var wf = (await (await client.PostAsJsonAsync("/api/workflows", new { name = "FX Rate Pipeline" }))
            .Content.ReadFromJsonAsync<WorkflowResponseDto>())!;

        await client.PostAsJsonAsync($"/api/workflows/{wf.Id}/steps", new
        {
            order = 0,
            actionType = ActionType.CallApi,
            configJson = """{"url":"https://api.example.com/fx","method":"GET","headers":{"Authorization":"Bearer fx-secret"}}"""
        });
        await client.PostAsJsonAsync($"/api/workflows/{wf.Id}/steps", new
        {
            order = 1,
            actionType = ActionType.WriteLog,
            configJson = """{"message":"Rate is {{steps.1.output.exchangeRate}} (status {{steps.1.output.statusCode}})"}"""
        });
        await client.PostAsJsonAsync($"/api/workflows/{wf.Id}/steps", new
        {
            order = 2,
            actionType = ActionType.SendEmail,
            configJson = """{"to":"{{steps.1.output.recipient}}","subject":"Daily FX {{steps.1.output.exchangeRate}}","body":"{{steps.2.output.message}}"}"""
        });
        await client.PutAsJsonAsync($"/api/workflows/{wf.Id}", new { name = "FX Rate Pipeline", status = WorkflowStatus.Active });

        var runResp = await client.PostAsync($"/api/workflows/{wf.Id}/run", null);
        Assert.Equal(HttpStatusCode.OK, runResp.StatusCode);
        var execution = (await runResp.Content.ReadFromJsonAsync<ExecutionResponseDto>())!;
        Assert.Equal(ExecutionStatus.Success, execution.Status);

        var detail = (await client.GetFromJsonAsync<ExecutionDetailDto>($"/api/executions/{execution.Id}"))!;
        Assert.Equal("FX Rate Pipeline", detail.WorkflowName);
        Assert.Equal(3, detail.StepLogs.Count);
        Assert.Contains("25100", detail.StepLogs[1].Output);
        Assert.Contains("finance@example.com", smtp.LastTranscript);
        Assert.Contains("Daily FX 25100", smtp.LastTranscript);
        Assert.Contains("Rate is 25100 (status 200)", smtp.LastTranscript);

        // Snapshot exists, is encrypted in DB (no plaintext secret), and is redacted in API detail response.
        Assert.NotNull(detail.SnapshotSteps);
        Assert.Equal(3, detail.SnapshotSteps!.Count);
        Assert.DoesNotContain("fx-secret", detail.SnapshotSteps[0].ConfigJson);
        Assert.Contains("***", detail.SnapshotSteps[0].ConfigJson);

        using var scope = factory.Services.CreateScope();
        var db = scope.ServiceProvider.GetRequiredService<AppDbContext>();
        var dbExec = await db.WorkflowExecutions.AsNoTracking().SingleAsync(e => e.Id == execution.Id);
        Assert.StartsWith(ConfigProtectionService.EncryptedPrefix, dbExec.StepsSnapshotJson);
        Assert.DoesNotContain("fx-secret", dbExec.StepsSnapshotJson);
    }

    [Fact]
    public async Task DataFlow_ExpressionResolvingToInternalUrl_IsBlockedBySsrfProtection()
    {
        await using var smtp = new LocalTestSmtpServer();
        var ssrfClientFactory = new SsrfEnforcingHttpClientFactory();

        await using var factory = new Phase9WebAppFactory(smtp.Port, services =>
        {
            services.RemoveAll<IActionHandler>();
            services.AddSingleton<IActionHandler, WriteLogActionHandler>();
            services.AddSingleton<IActionHandler, SendEmailActionHandler>();
            services.AddSingleton<IActionHandler>(_ =>
                new CallApiActionHandler(ssrfClientFactory, NullLogger<CallApiActionHandler>.Instance));
        });

        using var client = await factory.CreateAuthenticatedAdminClientAsync();
        var wf = (await (await client.PostAsJsonAsync("/api/workflows", new { name = "SSRF Expr Flow" }))
            .Content.ReadFromJsonAsync<WorkflowResponseDto>())!;

        await client.PostAsJsonAsync($"/api/workflows/{wf.Id}/steps", new
        {
            order = 0,
            actionType = ActionType.WriteLog,
            configJson = """{"message":"http://127.0.0.1:8080/internal"}"""
        });
        await client.PostAsJsonAsync($"/api/workflows/{wf.Id}/steps", new
        {
            order = 1,
            actionType = ActionType.CallApi,
            configJson = """{"url":"{{steps.1.output.message}}","method":"GET"}"""
        });
        await client.PutAsJsonAsync($"/api/workflows/{wf.Id}", new { name = "SSRF Expr Flow", status = WorkflowStatus.Active });

        var run = (await (await client.PostAsync($"/api/workflows/{wf.Id}/run", null))
            .Content.ReadFromJsonAsync<ExecutionResponseDto>())!;
        Assert.Equal(ExecutionStatus.Failed, run.Status);

        var detail = (await client.GetFromJsonAsync<ExecutionDetailDto>($"/api/executions/{run.Id}"))!;
        Assert.Equal(SsrfProtection.BlockedMessage, detail.StepLogs[1].ErrorMessage);
        Assert.Equal(1, detail.StepLogs[1].AttemptCount);
    }

    [Fact]
    public async Task SnapshotAndConcurrency_MidRunEditDoesNotAffectRunningExecution_AndSecondRunReturns409()
    {
        var step1Started = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        var releaseStep1 = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        var handler = new ControlledWriteLogHandler(step1Started, releaseStep1);

        await using var smtp = new LocalTestSmtpServer();
        await using var factory = new Phase9WebAppFactory(smtp.Port, services =>
        {
            services.RemoveAll<IActionHandler>();
            services.AddSingleton<IActionHandler>(handler);
        });

        using var client = await factory.CreateAuthenticatedAdminClientAsync();
        var wf = (await (await client.PostAsJsonAsync("/api/workflows", new { name = "Snapshot Flow" }))
            .Content.ReadFromJsonAsync<WorkflowResponseDto>())!;

        var s1 = (await (await client.PostAsJsonAsync($"/api/workflows/{wf.Id}/steps", new
        {
            order = 0,
            actionType = ActionType.WriteLog,
            configJson = """{"message":"original-step-1"}"""
        })).Content.ReadFromJsonAsync<StepResponseDto>())!;

        var s2 = (await (await client.PostAsJsonAsync($"/api/workflows/{wf.Id}/steps", new
        {
            order = 1,
            actionType = ActionType.WriteLog,
            configJson = """{"message":"original-step-2"}"""
        })).Content.ReadFromJsonAsync<StepResponseDto>())!;

        await client.PutAsJsonAsync($"/api/workflows/{wf.Id}", new { name = "Snapshot Flow", status = WorkflowStatus.Active });

        var run1Task = client.PostAsync($"/api/workflows/{wf.Id}/run", null);
        await step1Started.Task.WaitAsync(TimeSpan.FromSeconds(10));

        // Second concurrent execution on the same workflow -> 409 Conflict (filtered unique index).
        var concurrentResp = await client.PostAsync($"/api/workflows/{wf.Id}/run", null);
        Assert.Equal(HttpStatusCode.Conflict, concurrentResp.StatusCode);

        // Edit workflow name and step 2 mid-execution.
        await client.PutAsJsonAsync($"/api/workflows/{wf.Id}", new { name = "Renamed Mid-Run", status = WorkflowStatus.Active });
        await client.PutAsJsonAsync($"/api/workflows/{wf.Id}/steps/{s2.Id}", new
        {
            order = 1,
            actionType = ActionType.WriteLog,
            configJson = """{"message":"MUTATED-step-2"}"""
        });

        releaseStep1.SetResult();
        var run1 = (await (await run1Task).Content.ReadFromJsonAsync<ExecutionResponseDto>())!;
        Assert.Equal(ExecutionStatus.Success, run1.Status);

        var detail = (await client.GetFromJsonAsync<ExecutionDetailDto>($"/api/executions/{run1.Id}"))!;
        Assert.Equal("Snapshot Flow", detail.WorkflowName);
        Assert.Contains("original-step-2", detail.StepLogs[1].Output);
        Assert.DoesNotContain("MUTATED-step-2", detail.StepLogs[1].Output);
        Assert.Equal(s1.Id, detail.StepLogs[0].StepId);
    }

    private sealed class ControlledWriteLogHandler(
        TaskCompletionSource started,
        TaskCompletionSource release) : IActionHandler
    {
        public ActionType ActionType => ActionType.WriteLog;

        public async Task<ActionExecutionResult> ExecuteAsync(string configJson, CancellationToken cancellationToken = default)
        {
            if (configJson.Contains("original-step-1", StringComparison.Ordinal))
            {
                started.TrySetResult();
                await release.Task.WaitAsync(cancellationToken);
            }

            return ActionExecutionResult.Succeeded(configJson, "{\"logged\":true}");
        }
    }

    private sealed class StubHttpClientFactory(Func<HttpRequestMessage, HttpResponseMessage> responder) : IHttpClientFactory
    {
        public HttpClient CreateClient(string name) => new(new StubHandler(responder));

        private sealed class StubHandler(Func<HttpRequestMessage, HttpResponseMessage> responder) : HttpMessageHandler
        {
            protected override Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken cancellationToken) =>
                Task.FromResult(responder(request));
        }
    }

    private sealed class SsrfEnforcingHttpClientFactory : IHttpClientFactory
    {
        public HttpClient CreateClient(string name) =>
            new(new SocketsHttpHandler
            {
                AllowAutoRedirect = false,
                ConnectCallback = SsrfProtection.ConnectCallbackAsync
            });
    }

    private sealed class Phase9WebAppFactory(int smtpPort, Action<IServiceCollection>? extraServices = null)
        : WebApplicationFactory<Program>, IAsyncDisposable
    {
        private readonly SqliteConnection _connection = OpenInMemory();

        private static SqliteConnection OpenInMemory()
        {
            var conn = new SqliteConnection("DataSource=:memory:");
            conn.Open();
            return conn;
        }

        public async Task<HttpClient> CreateAuthenticatedAdminClientAsync()
        {
            var client = CreateClient();
            var login = await client.PostAsJsonAsync("/api/auth/login", new
            {
                email = "admin@phase9.local",
                password = "Admin@123456"
            });
            login.EnsureSuccessStatusCode();
            var auth = (await login.Content.ReadFromJsonAsync<AuthResponseDto>())!;
            client.DefaultRequestHeaders.Authorization = new AuthenticationHeaderValue("Bearer", auth.AccessToken);
            return client;
        }

        protected override void ConfigureWebHost(IWebHostBuilder builder)
        {
            builder.UseEnvironment("Production");
            builder.UseSetting("Hangfire:Enabled", "false");
            builder.UseSetting("Jwt:Key", "Phase9-Integration-Test-Key-At-Least-32-Chars!");
            builder.UseSetting("Jwt:Issuer", "FlowForge");
            builder.UseSetting("Jwt:Audience", "FlowForge");
            builder.UseSetting("SeedAdmin:Email", "admin@phase9.local");
            builder.UseSetting("SeedAdmin:Password", "Admin@123456");
            builder.UseSetting("Smtp:Host", "127.0.0.1");
            builder.UseSetting("Smtp:Port", smtpPort.ToString());
            builder.UseSetting("Smtp:UseSsl", "false");
            builder.UseSetting("Smtp:From", "noreply@flowforge.local");

            builder.ConfigureTestServices(services =>
            {
                services.RemoveAll<IDbContextOptionsConfiguration<AppDbContext>>();
                services.RemoveAll<DbContextOptions<AppDbContext>>();
                services.RemoveAll<AppDbContext>();
                services.AddDbContext<AppDbContext>(options => options.UseSqlite(_connection));

                var jobClient = new Mock<IBackgroundJobClient>();
                jobClient.Setup(c => c.Create(It.IsAny<Job>(), It.IsAny<IState>())).Returns("p9-job");
                services.RemoveAll<IBackgroundJobClient>();
                services.AddSingleton(jobClient.Object);

                services.RemoveAll<IScheduleSyncService>();
                services.AddSingleton(Mock.Of<IScheduleSyncService>());
                services.RemoveAll<IRecurringJobManager>();
                services.AddSingleton(Mock.Of<IRecurringJobManager>());

                extraServices?.Invoke(services);

                using var sp = services.BuildServiceProvider();
                using var scope = sp.CreateScope();
                scope.ServiceProvider.GetRequiredService<AppDbContext>().Database.EnsureCreated();
            });
        }

        public override async ValueTask DisposeAsync()
        {
            await base.DisposeAsync();
            await _connection.DisposeAsync();
        }
    }
}
