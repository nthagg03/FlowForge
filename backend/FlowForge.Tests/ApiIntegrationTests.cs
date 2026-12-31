using System.Net;
using System.Net.Http.Headers;
using System.Net.Http.Json;
using System.Security.Cryptography;
using System.Security.Cryptography.X509Certificates;
using System.Text.Json;
using FlowForge.Data;
using FlowForge.Models.DTOs;
using FlowForge.Models.Enums;
using FlowForge.Services.Automation;
using FlowForge.Services.Security;
using Hangfire;
using Hangfire.Common;
using Hangfire.States;
using Microsoft.AspNetCore.Builder;
using Microsoft.AspNetCore.Hosting;
using Microsoft.AspNetCore.Mvc.Testing;
using Microsoft.AspNetCore.TestHost;
using Microsoft.Data.Sqlite;
using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Infrastructure;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.DependencyInjection.Extensions;
using Moq;

namespace FlowForge.Tests;

public class ApiIntegrationTests
{
    [Fact]
    public async Task ProductionEnvironment_DisablesHangfireAndOpenApi_AndServesHealthAndProtectedApi()
    {
        await using var smtp = new LocalTestSmtpServer();
        await using var factory = new FlowForgeWebApplicationFactory("Production", smtp.Port);
        using var client = factory.CreateClient();

        var health = await client.GetAsync("/health");
        Assert.Equal(HttpStatusCode.OK, health.StatusCode);
        Assert.Equal("Healthy", await health.Content.ReadAsStringAsync());
        Assert.True(health.Headers.Contains("X-Correlation-ID"));

        using var traceReq = new HttpRequestMessage(HttpMethod.Get, "/health");
        traceReq.Headers.Add("X-Correlation-ID", "trace-check-123");
        var traceResp = await client.SendAsync(traceReq);
        Assert.Equal("trace-check-123", traceResp.Headers.GetValues("X-Correlation-ID").Single());

        var hangfire = await client.GetAsync("/hangfire");
        Assert.Equal(HttpStatusCode.NotFound, hangfire.StatusCode);

        var openApi = await client.GetAsync("/openapi/v1.json");
        Assert.Equal(HttpStatusCode.NotFound, openApi.StatusCode);

        var unauth = await client.GetAsync("/api/workflows");
        Assert.Equal(HttpStatusCode.Unauthorized, unauth.StatusCode);
    }

    [Fact]
    public async Task FullHttpFlow_AuthOwnershipEncryptionWebhookAndRealSmtpExecution()
    {
        await using var smtp = new LocalTestSmtpServer();
        await using var factory = new FlowForgeWebApplicationFactory("Production", smtp.Port);
        using var client = factory.CreateClient();

        // 1. Register User A & User B, Login Seeded Admin (explicit body transport for non-browser API client test)
        client.DefaultRequestHeaders.Add("X-Auth-Token-Transport", "body");
        var regA = await client.PostAsJsonAsync("/api/auth/register", new { email = "alice@example.com", password = "Password@123" });
        Assert.Equal(HttpStatusCode.Created, regA.StatusCode);
        var authA = (await regA.Content.ReadFromJsonAsync<AuthResponseDto>())!;

        var dupA = await client.PostAsJsonAsync("/api/auth/register", new { email = "alice@example.com", password = "Password@123" });
        Assert.Equal(HttpStatusCode.Conflict, dupA.StatusCode);

        var regB = await client.PostAsJsonAsync("/api/auth/register", new { email = "bob@example.com", password = "Password@123" });
        var authB = (await regB.Content.ReadFromJsonAsync<AuthResponseDto>())!;

        var loginAdmin = await client.PostAsJsonAsync("/api/auth/login", new { email = "admin@test.local", password = "Admin@123456" });
        Assert.Equal(HttpStatusCode.OK, loginAdmin.StatusCode);
        var authAdmin = (await loginAdmin.Content.ReadFromJsonAsync<AuthResponseDto>())!;
        Assert.Equal(UserRole.Admin, authAdmin.Role);

        // 2. User A creates workflow + WriteLog + SendEmail + CallApi (with secret header) + Webhook trigger
        using var clientA = factory.CreateClient();
        clientA.DefaultRequestHeaders.Authorization = new AuthenticationHeaderValue("Bearer", authA.AccessToken);

        var wfResp = await clientA.PostAsJsonAsync("/api/workflows", new { name = "Prod Integration Flow" });
        Assert.Equal(HttpStatusCode.Created, wfResp.StatusCode);
        var wf = (await wfResp.Content.ReadFromJsonAsync<WorkflowResponseDto>())!;
        Assert.Equal(authA.UserId, wf.UserId);
        Assert.Equal("alice@example.com", wf.OwnerEmail);

        var step1Resp = await clientA.PostAsJsonAsync($"/api/workflows/{wf.Id}/steps", new
        {
            order = 0,
            actionType = ActionType.WriteLog,
            configJson = "{\"message\":\"Integration pipeline started\"}"
        });
        Assert.Equal(HttpStatusCode.Created, step1Resp.StatusCode);
        var step1 = (await step1Resp.Content.ReadFromJsonAsync<StepResponseDto>())!;

        var step2Resp = await clientA.PostAsJsonAsync($"/api/workflows/{wf.Id}/steps", new
        {
            order = 1,
            actionType = ActionType.SendEmail,
            configJson = "{\"to\":\"receiver@example.com\",\"subject\":\"Integration Mail\",\"body\":\"Delivered over real SMTP\"}"
        });
        Assert.Equal(HttpStatusCode.Created, step2Resp.StatusCode);

        var secretStepResp = await clientA.PostAsJsonAsync($"/api/workflows/{wf.Id}/steps", new
        {
            order = 2,
            actionType = ActionType.CallApi,
            configJson = "{\"url\":\"https://example.com\",\"method\":\"GET\",\"headers\":{\"Authorization\":\"Bearer top-secret-key\"}}"
        });
        Assert.Equal(HttpStatusCode.Created, secretStepResp.StatusCode);
        var secretStep = (await secretStepResp.Content.ReadFromJsonAsync<StepResponseDto>())!;
        Assert.DoesNotContain("top-secret-key", secretStep.ConfigJson);
        Assert.Contains("***", secretStep.ConfigJson);

        var triggerResp = await clientA.PostAsJsonAsync($"/api/workflows/{wf.Id}/triggers", new
        {
            triggerType = TriggerType.Webhook,
            configJson = "{}"
        });
        Assert.Equal(HttpStatusCode.Created, triggerResp.StatusCode);
        var trigger = (await triggerResp.Content.ReadFromJsonAsync<TriggerResponseDto>())!;
        Assert.False(string.IsNullOrWhiteSpace(trigger.WebhookSecret));
        var webhookSecret = trigger.WebhookSecret!;
        Assert.DoesNotContain(webhookSecret, trigger.ConfigJson);

        // GET never returns webhookSecret
        var getTrigger = (await clientA.GetFromJsonAsync<TriggerResponseDto>($"/api/workflows/{wf.Id}/triggers/{trigger.Id}"))!;
        Assert.Null(getTrigger.WebhookSecret);
        Assert.Equal("{\"secret\":\"***\"}", getTrigger.ConfigJson);

        // 3. Verify database stores encrypted Step.ConfigJson and SHA-256-hashed Webhook secret (zero plaintext!)
        using (var scope = factory.Services.CreateScope())
        {
            var db = scope.ServiceProvider.GetRequiredService<AppDbContext>();
            var dbStep = await db.Steps.SingleAsync(s => s.Id == secretStep.Id);
            Assert.StartsWith(ConfigProtectionService.EncryptedPrefix, dbStep.ConfigJson);
            Assert.DoesNotContain("top-secret-key", dbStep.ConfigJson);

            var dbTrigger = await db.Triggers.SingleAsync(t => t.Id == trigger.Id);
            Assert.DoesNotContain(webhookSecret, dbTrigger.ConfigJson);
            Assert.Contains("\"secretSha256\":\"", dbTrigger.ConfigJson);
        }

        // Remove CallApi step before running so we run WriteLog + real SMTP SendEmail cleanly offline
        Assert.Equal(HttpStatusCode.NoContent, (await clientA.DeleteAsync($"/api/workflows/{wf.Id}/steps/{secretStep.Id}")).StatusCode);

        // Activate workflow
        var activateResp = await clientA.PutAsJsonAsync($"/api/workflows/{wf.Id}", new { name = "Prod Integration Flow", status = WorkflowStatus.Active });
        Assert.Equal(HttpStatusCode.OK, activateResp.StatusCode);

        // 4. Run workflow -> WriteLog + real SMTP SendEmail succeed
        var runResp = await clientA.PostAsync($"/api/workflows/{wf.Id}/run", null);
        Assert.Equal(HttpStatusCode.OK, runResp.StatusCode);
        var execution = (await runResp.Content.ReadFromJsonAsync<ExecutionResponseDto>())!;
        Assert.Equal(ExecutionStatus.Success, execution.Status);
        Assert.Contains("receiver@example.com", smtp.LastTranscript);
        Assert.Contains("Integration Mail", smtp.LastTranscript);
        Assert.Contains("Delivered over real SMTP", smtp.LastTranscript);

        // 5. Ownership isolation: User B receives 403 Forbidden; Admin receives 200 OK
        using var clientB = factory.CreateClient();
        clientB.DefaultRequestHeaders.Authorization = new AuthenticationHeaderValue("Bearer", authB.AccessToken);
        Assert.Equal(HttpStatusCode.Forbidden, (await clientB.GetAsync($"/api/workflows/{wf.Id}")).StatusCode);
        Assert.Equal(HttpStatusCode.Forbidden, (await clientB.GetAsync($"/api/executions/{execution.Id}")).StatusCode);

        using var clientAdmin = factory.CreateClient();
        clientAdmin.DefaultRequestHeaders.Authorization = new AuthenticationHeaderValue("Bearer", authAdmin.AccessToken);
        Assert.Equal(HttpStatusCode.OK, (await clientAdmin.GetAsync($"/api/workflows/{wf.Id}")).StatusCode);

        // 6. Public Webhook (no JWT): wrong secret / missing trigger -> uniform 401; valid secret -> 202 Accepted
        using var badWhReq = new HttpRequestMessage(HttpMethod.Post, $"/api/webhooks/{trigger.Id}");
        badWhReq.Headers.Add("X-Webhook-Secret", "wrong-secret");
        Assert.Equal(HttpStatusCode.Unauthorized, (await client.SendAsync(badWhReq)).StatusCode);

        using var missingWhReq = new HttpRequestMessage(HttpMethod.Post, "/api/webhooks/999999");
        missingWhReq.Headers.Add("X-Webhook-Secret", "wrong-secret");
        Assert.Equal(HttpStatusCode.Unauthorized, (await client.SendAsync(missingWhReq)).StatusCode);

        using var okWhReq = new HttpRequestMessage(HttpMethod.Post, $"/api/webhooks/{trigger.Id}");
        okWhReq.Headers.Add("X-Webhook-Secret", webhookSecret);
        var okWhResp = await client.SendAsync(okWhReq);
        Assert.Equal(HttpStatusCode.Accepted, okWhResp.StatusCode);

        // 6b. Regular PUT on existing Webhook preserves secret; explicit rotate-secret invalidates old & issues new
        var noopUpdateResp = await clientA.PutAsJsonAsync($"/api/workflows/{wf.Id}/triggers/{trigger.Id}", new
        {
            triggerType = TriggerType.Webhook,
            configJson = "{}"
        });
        Assert.Equal(HttpStatusCode.OK, noopUpdateResp.StatusCode);
        var noopUpdatedTrigger = (await noopUpdateResp.Content.ReadFromJsonAsync<TriggerResponseDto>())!;
        Assert.Null(noopUpdatedTrigger.WebhookSecret);

        using var stillValidWhReq = new HttpRequestMessage(HttpMethod.Post, $"/api/webhooks/{trigger.Id}");
        stillValidWhReq.Headers.Add("X-Webhook-Secret", webhookSecret);
        Assert.Equal(HttpStatusCode.Accepted, (await client.SendAsync(stillValidWhReq)).StatusCode);

        var rotateResp = await clientA.PostAsync($"/api/workflows/{wf.Id}/triggers/{trigger.Id}/rotate-secret", null);
        Assert.Equal(HttpStatusCode.OK, rotateResp.StatusCode);
        var rotatedTrigger = (await rotateResp.Content.ReadFromJsonAsync<TriggerResponseDto>())!;
        Assert.False(string.IsNullOrWhiteSpace(rotatedTrigger.WebhookSecret));
        Assert.NotEqual(webhookSecret, rotatedTrigger.WebhookSecret);

        using var oldWhReq = new HttpRequestMessage(HttpMethod.Post, $"/api/webhooks/{trigger.Id}");
        oldWhReq.Headers.Add("X-Webhook-Secret", webhookSecret);
        Assert.Equal(HttpStatusCode.Unauthorized, (await client.SendAsync(oldWhReq)).StatusCode);

        using var newWhReq = new HttpRequestMessage(HttpMethod.Post, $"/api/webhooks/{trigger.Id}");
        newWhReq.Headers.Add("X-Webhook-Secret", rotatedTrigger.WebhookSecret);
        Assert.Equal(HttpStatusCode.Accepted, (await client.SendAsync(newWhReq)).StatusCode);

        // 6c. Refresh token rotation & reuse detection (replaying revoked token invalidates active session token)
        Assert.False(string.IsNullOrWhiteSpace(authA.RefreshToken));
        var refreshResp = await client.PostAsJsonAsync("/api/auth/refresh", new { refreshToken = authA.RefreshToken });
        Assert.Equal(HttpStatusCode.OK, refreshResp.StatusCode);
        var refreshedA = (await refreshResp.Content.ReadFromJsonAsync<AuthResponseDto>())!;
        Assert.NotEqual(authA.RefreshToken, refreshedA.RefreshToken);

        // Reusing rotated refresh token -> 401 AND revokes all active refresh tokens for user A
        var reuseResp = await client.PostAsJsonAsync("/api/auth/refresh", new { refreshToken = authA.RefreshToken });
        Assert.Equal(HttpStatusCode.Unauthorized, reuseResp.StatusCode);

        var compromisedRefresh = await client.PostAsJsonAsync("/api/auth/refresh", new { refreshToken = refreshedA.RefreshToken });
        Assert.Equal(HttpStatusCode.Unauthorized, compromisedRefresh.StatusCode);

        // Re-login to verify logout revocation
        var reloginA = (await (await client.PostAsJsonAsync("/api/auth/login", new { email = "alice@example.com", password = "Password@123" }))
            .Content.ReadFromJsonAsync<AuthResponseDto>())!;
        var logoutResp = await clientA.PostAsJsonAsync("/api/auth/logout", new { refreshToken = reloginA.RefreshToken });
        Assert.Equal(HttpStatusCode.NoContent, logoutResp.StatusCode);
        var afterLogoutRefresh = await client.PostAsJsonAsync("/api/auth/refresh", new { refreshToken = reloginA.RefreshToken });
        Assert.Equal(HttpStatusCode.Unauthorized, afterLogoutRefresh.StatusCode);

        // 6d. Cancel completed execution -> 409 Conflict; User B cancel -> 403 Forbidden
        Assert.Equal(HttpStatusCode.Conflict, (await clientA.PostAsync($"/api/executions/{execution.Id}/cancel", null)).StatusCode);
        Assert.Equal(HttpStatusCode.Forbidden, (await clientB.PostAsync($"/api/executions/{execution.Id}/cancel", null)).StatusCode);

        // 6e. Verify Data Protection keys were persisted to SQLite/EF Core DataProtectionKeys table
        using (var scope = factory.Services.CreateScope())
        {
            var db = scope.ServiceProvider.GetRequiredService<AppDbContext>();
            Assert.True(await db.DataProtectionKeys.AnyAsync());
        }

        // 7. Deleting step with logs returns 409; deleting workflow cascades cleanly (204)
        Assert.Equal(HttpStatusCode.Conflict, (await clientA.DeleteAsync($"/api/workflows/{wf.Id}/steps/{step1.Id}")).StatusCode);
        Assert.Equal(HttpStatusCode.NoContent, (await clientA.DeleteAsync($"/api/workflows/{wf.Id}")).StatusCode);
    }

    [Fact]
    public async Task StartupMigration_EncryptsLegacyPlaintextStepsAndHashesLegacyWebhookSecrets()
    {
        await using var smtp = new LocalTestSmtpServer();
        await using var factory = new FlowForgeWebApplicationFactory("Production", smtp.Port);
        using var client = factory.CreateClient();

        int legacyStepId;
        int legacyTriggerId;

        using (var scope = factory.Services.CreateScope())
        {
            var db = scope.ServiceProvider.GetRequiredService<AppDbContext>();
            var admin = await db.Users.SingleAsync(u => u.Email == "admin@test.local");
            var wf = new FlowForge.Models.Entities.Workflow("Legacy Plaintext Flow", admin.Id)
            {
                Status = WorkflowStatus.Active
            };
            db.Workflows.Add(wf);
            await db.SaveChangesAsync();

            var legacyStep = new FlowForge.Models.Entities.Step(wf.Id, 0, "{\"message\":\"legacy plaintext\"}", ActionType.WriteLog);
            var legacyTrigger = new FlowForge.Models.Entities.Trigger(wf.Id, "{\"secret\":\"legacy-plain-secret\"}", TriggerType.Webhook);
            db.Steps.Add(legacyStep);
            db.Triggers.Add(legacyTrigger);
            await db.SaveChangesAsync();
            legacyStepId = legacyStep.Id;
            legacyTriggerId = legacyTrigger.Id;

            // Run AutomationStartupService again to simulate restart migrating legacy rows
            var startup = scope.ServiceProvider.GetServices<Microsoft.Extensions.Hosting.IHostedService>()
                .OfType<AutomationStartupService>()
                .Single();
            await startup.StartAsync(CancellationToken.None);
        }

        using (var scope = factory.Services.CreateScope())
        {
            var db = scope.ServiceProvider.GetRequiredService<AppDbContext>();
            var migratedStep = await db.Steps.AsNoTracking().SingleAsync(s => s.Id == legacyStepId);
            Assert.StartsWith(ConfigProtectionService.EncryptedPrefix, migratedStep.ConfigJson);
            Assert.DoesNotContain("legacy plaintext", migratedStep.ConfigJson);

            var migratedTrigger = await db.Triggers.AsNoTracking().SingleAsync(t => t.Id == legacyTriggerId);
            Assert.DoesNotContain("legacy-plain-secret", migratedTrigger.ConfigJson);
            Assert.Contains("\"secretSha256\":\"", migratedTrigger.ConfigJson);
        }

        // Legacy webhook secret still authenticates after being hashed!
        using var whReq = new HttpRequestMessage(HttpMethod.Post, $"/api/webhooks/{legacyTriggerId}");
        whReq.Headers.Add("X-Webhook-Secret", "legacy-plain-secret");
        Assert.Equal(HttpStatusCode.Accepted, (await client.SendAsync(whReq)).StatusCode);
    }

    [Fact]
    public async Task CancelRunningExecution_OverHttp_CancelsInFlightHandlerAndPersistsCancelledStatus()
    {
        var stepStarted = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        var slowHandler = new BlockingTestActionHandler(stepStarted);

        await using var smtp = new LocalTestSmtpServer();
        await using var factory = new FlowForgeWebApplicationFactory("Production", smtp.Port, services =>
        {
            services.RemoveAll<FlowForge.Services.ExecutionEngine.IActionHandler>();
            services.AddSingleton<FlowForge.Services.ExecutionEngine.IActionHandler>(slowHandler);
        });

        using var client = factory.CreateClient();
        var login = await client.PostAsJsonAsync("/api/auth/login", new { email = "admin@test.local", password = "Admin@123456" });
        var auth = (await login.Content.ReadFromJsonAsync<AuthResponseDto>())!;
        client.DefaultRequestHeaders.Authorization = new AuthenticationHeaderValue("Bearer", auth.AccessToken);

        var wf = (await (await client.PostAsJsonAsync("/api/workflows", new { name = "Cancellable Flow" }))
            .Content.ReadFromJsonAsync<WorkflowResponseDto>())!;
        await client.PostAsJsonAsync($"/api/workflows/{wf.Id}/steps", new
        {
            order = 0,
            actionType = ActionType.WriteLog,
            configJson = "{\"message\":\"wait\"}"
        });
        await client.PutAsJsonAsync($"/api/workflows/{wf.Id}", new { name = "Cancellable Flow", status = WorkflowStatus.Active });

        var runTask = client.PostAsync($"/api/workflows/{wf.Id}/run", null);
        await stepStarted.Task.WaitAsync(TimeSpan.FromSeconds(10));

        var execs = (await client.GetFromJsonAsync<List<ExecutionResponseDto>>($"/api/workflows/{wf.Id}/executions"))!;
        var runningExec = Assert.Single(execs);
        Assert.Equal(ExecutionStatus.Running, runningExec.Status);

        var cancelResp = await client.PostAsync($"/api/executions/{runningExec.Id}/cancel", null);
        Assert.Equal(HttpStatusCode.Accepted, cancelResp.StatusCode);

        var runResp = await runTask;
        Assert.Equal(HttpStatusCode.OK, runResp.StatusCode);
        var completedExec = (await runResp.Content.ReadFromJsonAsync<ExecutionResponseDto>())!;
        Assert.Equal(ExecutionStatus.Cancelled, completedExec.Status);

        var detail = (await client.GetFromJsonAsync<ExecutionDetailDto>($"/api/executions/{runningExec.Id}"))!;
        Assert.Equal(ExecutionStatus.Cancelled, detail.Status);
        Assert.Single(detail.StepLogs);
        Assert.Equal(ExecutionStatus.Cancelled, detail.StepLogs[0].Status);
    }

    [Fact]
    public async Task Phase8Apis_CorsDashboardReorderSecretPreservationAndGlobalExecutions_WorkCorrectly()
    {
        await using var smtp = new LocalTestSmtpServer();
        await using var factory = new FlowForgeWebApplicationFactory("Development", smtp.Port);
        using var client = factory.CreateClient();

        // 1. CORS preflight allows configured frontend origin
        using var preflight = new HttpRequestMessage(HttpMethod.Options, "/api/workflows");
        preflight.Headers.Add("Origin", "http://localhost:5173");
        preflight.Headers.Add("Access-Control-Request-Method", "POST");
        preflight.Headers.Add("Access-Control-Request-Headers", "authorization,content-type");
        var corsResp = await client.SendAsync(preflight);
        Assert.Equal("http://localhost:5173", corsResp.Headers.GetValues("Access-Control-Allow-Origin").Single());

        // 2. Register Alice & Bob, login Admin
        var regA = await client.PostAsJsonAsync("/api/auth/register", new { email = "alice8@example.com", password = "Password@123" });
        var authA = (await regA.Content.ReadFromJsonAsync<AuthResponseDto>())!;
        var regB = await client.PostAsJsonAsync("/api/auth/register", new { email = "bob8@example.com", password = "Password@123" });
        var authB = (await regB.Content.ReadFromJsonAsync<AuthResponseDto>())!;
        var loginAdmin = await client.PostAsJsonAsync("/api/auth/login", new { email = "admin@test.local", password = "Admin@123456" });
        var authAdmin = (await loginAdmin.Content.ReadFromJsonAsync<AuthResponseDto>())!;

        using var clientA = factory.CreateClient();
        clientA.DefaultRequestHeaders.Authorization = new AuthenticationHeaderValue("Bearer", authA.AccessToken);
        using var clientB = factory.CreateClient();
        clientB.DefaultRequestHeaders.Authorization = new AuthenticationHeaderValue("Bearer", authB.AccessToken);
        using var clientAdmin = factory.CreateClient();
        clientAdmin.DefaultRequestHeaders.Authorization = new AuthenticationHeaderValue("Bearer", authAdmin.AccessToken);

        // 3. Alice creates workflow with 3 steps (including CallApi with secret header/body/query)
        var wf = (await (await clientA.PostAsJsonAsync("/api/workflows", new { name = "Phase8 Builder Flow" }))
            .Content.ReadFromJsonAsync<WorkflowResponseDto>())!;
        var s1 = (await (await clientA.PostAsJsonAsync($"/api/workflows/{wf.Id}/steps", new
        {
            order = 0,
            actionType = ActionType.WriteLog,
            configJson = "{\"message\":\"step-one\"}"
        })).Content.ReadFromJsonAsync<StepResponseDto>())!;
        var s2 = (await (await clientA.PostAsJsonAsync($"/api/workflows/{wf.Id}/steps", new
        {
            order = 1,
            actionType = ActionType.WriteLog,
            configJson = "{\"message\":\"step-two\"}"
        })).Content.ReadFromJsonAsync<StepResponseDto>())!;
        var s3 = (await (await clientA.PostAsJsonAsync($"/api/workflows/{wf.Id}/steps", new
        {
            order = 2,
            actionType = ActionType.CallApi,
            configJson = "{\"url\":\"https://api.example.com/hook?api_key=real-key\",\"method\":\"POST\",\"headers\":{\"Authorization\":\"Bearer real-token\"},\"body\":\"real-body\"}"
        })).Content.ReadFromJsonAsync<StepResponseDto>())!;

        // 4. Atomic reorder swaps 3 steps cleanly without 409
        var reorderResp = await clientA.PutAsJsonAsync($"/api/workflows/{wf.Id}/steps/reorder", new
        {
            stepIds = new[] { s3.Id, s1.Id, s2.Id }
        });
        Assert.Equal(HttpStatusCode.OK, reorderResp.StatusCode);
        var reordered = (await reorderResp.Content.ReadFromJsonAsync<List<StepResponseDto>>())!;
        Assert.Equal([s3.Id, s1.Id, s2.Id], reordered.Select(x => x.Id).ToArray());
        Assert.Equal([0, 1, 2], reordered.Select(x => x.Order).ToArray());

        // Invalid reorder (missing step) -> 400; Bob reorder -> 403
        Assert.Equal(HttpStatusCode.BadRequest, (await clientA.PutAsJsonAsync($"/api/workflows/{wf.Id}/steps/reorder", new { stepIds = new[] { s1.Id, s2.Id } })).StatusCode);
        Assert.Equal(HttpStatusCode.Forbidden, (await clientB.PutAsJsonAsync($"/api/workflows/{wf.Id}/steps/reorder", new { stepIds = new[] { s1.Id, s2.Id, s3.Id } })).StatusCode);

        // 5. Editing CallApi with redacted "***" preserves original secrets in DB
        var updateRedacted = await clientA.PutAsJsonAsync($"/api/workflows/{wf.Id}/steps/{s3.Id}", new
        {
            order = 0,
            actionType = ActionType.CallApi,
            configJson = s3.ConfigJson.Replace("POST", "PUT")
        });
        Assert.Equal(HttpStatusCode.OK, updateRedacted.StatusCode);
        using (var scope = factory.Services.CreateScope())
        {
            var db = scope.ServiceProvider.GetRequiredService<AppDbContext>();
            var protector = scope.ServiceProvider.GetRequiredService<IConfigProtectionService>();
            var dbStep = await db.Steps.SingleAsync(x => x.Id == s3.Id);
            var plaintext = protector.Unprotect(dbStep.ConfigJson);
            Assert.Contains("PUT", plaintext);
            Assert.Contains("real-key", plaintext);
            Assert.Contains("real-token", plaintext);
            Assert.Contains("real-body", plaintext);
        }

        // Remove CallApi step before running offline, then activate and run
        await clientA.DeleteAsync($"/api/workflows/{wf.Id}/steps/{s3.Id}");
        await clientA.PutAsJsonAsync($"/api/workflows/{wf.Id}", new { name = "Phase8 Builder Flow", status = WorkflowStatus.Active });
        var runResp = await clientA.PostAsync($"/api/workflows/{wf.Id}/run", null);
        Assert.Equal(HttpStatusCode.OK, runResp.StatusCode);

        // 6. Dashboard summary is scoped per user vs Admin
        var summaryA = (await clientA.GetFromJsonAsync<DashboardSummaryDto>("/api/dashboard/summary"))!;
        Assert.Equal(1, summaryA.TotalWorkflows);
        Assert.Equal(1, summaryA.ActiveWorkflows);
        Assert.Equal(1, summaryA.TotalExecutions);
        Assert.Equal(1, summaryA.SuccessExecutions);
        Assert.Single(summaryA.RecentExecutions);

        var summaryB = (await clientB.GetFromJsonAsync<DashboardSummaryDto>("/api/dashboard/summary"))!;
        Assert.Equal(0, summaryB.TotalWorkflows);
        Assert.Equal(0, summaryB.TotalExecutions);

        var summaryAdmin = (await clientAdmin.GetFromJsonAsync<DashboardSummaryDto>("/api/dashboard/summary"))!;
        Assert.True(summaryAdmin.TotalWorkflows >= 1);
        Assert.True(summaryAdmin.TotalExecutions >= 1);

        // 7. Global executions list with filtering and ownership isolation
        var listA = (await clientA.GetFromJsonAsync<PagedResultDto<ExecutionListItemDto>>(
            $"/api/executions?workflowId={wf.Id}&status={(int)ExecutionStatus.Success}&page=1&pageSize=10"))!;
        Assert.Equal(1, listA.TotalCount);
        Assert.Single(listA.Items);
        Assert.Equal("Phase8 Builder Flow", listA.Items[0].WorkflowName);

        var listB = (await clientB.GetFromJsonAsync<PagedResultDto<ExecutionListItemDto>>("/api/executions?page=1&pageSize=10"))!;
        Assert.Equal(0, listB.TotalCount);
        Assert.Equal(HttpStatusCode.Forbidden, (await clientB.GetAsync($"/api/executions?workflowId={wf.Id}")).StatusCode);
    }

    [Fact]
    public async Task RateLimiting_PerIp_RejectsExcessAuthAndWebhookRequestsWith429()
    {
        await using var smtp = new LocalTestSmtpServer();
        await using var factory = new FlowForgeWebApplicationFactory(
            "Production",
            smtp.Port,
            extraSettings: new Dictionary<string, string>
            {
                ["RateLimiting:AuthPermitLimit"] = "2",
                ["RateLimiting:WebhookPermitLimit"] = "2"
            });
        using var client = factory.CreateClient();

        Assert.Equal(HttpStatusCode.Unauthorized, (await client.PostAsJsonAsync("/api/auth/login", new { email = "a@b.com", password = "bad" })).StatusCode);
        Assert.Equal(HttpStatusCode.Unauthorized, (await client.PostAsJsonAsync("/api/auth/login", new { email = "a@b.com", password = "bad" })).StatusCode);
        Assert.Equal(HttpStatusCode.TooManyRequests, (await client.PostAsJsonAsync("/api/auth/login", new { email = "a@b.com", password = "bad" })).StatusCode);

        using var wh1 = new HttpRequestMessage(HttpMethod.Post, "/api/webhooks/1");
        wh1.Headers.Add("X-Webhook-Secret", "wrong");
        Assert.Equal(HttpStatusCode.Unauthorized, (await client.SendAsync(wh1)).StatusCode);

        using var wh2 = new HttpRequestMessage(HttpMethod.Post, "/api/webhooks/1");
        wh2.Headers.Add("X-Webhook-Secret", "wrong");
        Assert.Equal(HttpStatusCode.Unauthorized, (await client.SendAsync(wh2)).StatusCode);

        using var wh3 = new HttpRequestMessage(HttpMethod.Post, "/api/webhooks/1");
        wh3.Headers.Add("X-Webhook-Secret", "wrong");
        Assert.Equal(HttpStatusCode.TooManyRequests, (await client.SendAsync(wh3)).StatusCode);
    }

    [Fact]
    public async Task RateLimiting_WithTrustedForwardedProxy_IsolatesBucketsByClientIp()
    {
        await using var smtp = new LocalTestSmtpServer();
        await using var factory = new FlowForgeWebApplicationFactory(
            "Production",
            smtp.Port,
            extraSettings: new Dictionary<string, string>
            {
                ["RateLimiting:AuthPermitLimit"] = "2",
                ["ForwardedHeaders:KnownProxies:0"] = "172.28.0.10"
            },
            extraServices: services =>
            {
                // Simulate requests arriving from the trusted Nginx container IP.
                services.AddSingleton<IStartupFilter>(new FakeRemoteIpStartupFilter(IPAddress.Parse("172.28.0.10")));
            });
        using var client = factory.CreateClient();

        async Task<HttpStatusCode> LoginFromAsync(string clientIp)
        {
            using var req = new HttpRequestMessage(HttpMethod.Post, "/api/auth/login")
            {
                Content = JsonContent.Create(new { email = "a@b.com", password = "bad" })
            };
            req.Headers.Add("X-Forwarded-For", clientIp);
            return (await client.SendAsync(req)).StatusCode;
        }

        Assert.Equal(HttpStatusCode.Unauthorized, await LoginFromAsync("203.0.113.10"));
        Assert.Equal(HttpStatusCode.Unauthorized, await LoginFromAsync("203.0.113.10"));
        Assert.Equal(HttpStatusCode.TooManyRequests, await LoginFromAsync("203.0.113.10"));

        // Different client IP behind the same Nginx proxy must still have its own bucket.
        Assert.Equal(HttpStatusCode.Unauthorized, await LoginFromAsync("203.0.113.20"));
    }

    private sealed class FakeRemoteIpStartupFilter(IPAddress remoteIp) : IStartupFilter
    {
        public Action<Microsoft.AspNetCore.Builder.IApplicationBuilder> Configure(
            Action<Microsoft.AspNetCore.Builder.IApplicationBuilder> next) => app =>
        {
            app.Use(async (ctx, nextMiddleware) =>
            {
                ctx.Connection.RemoteIpAddress = remoteIp;
                await nextMiddleware();
            });
            next(app);
        };
    }

    [Fact]
    public async Task StartupRecovery_MarksOnlyExecutionsStartedBeforeCutoffAsFailed()
    {
        await using var smtp = new LocalTestSmtpServer();
        await using var factory = new FlowForgeWebApplicationFactory("Production", smtp.Port);

        int oldExecId;
        int freshExecId;

        using (var scope = factory.Services.CreateScope())
        {
            var db = scope.ServiceProvider.GetRequiredService<AppDbContext>();
            var admin = await db.Users.SingleAsync(u => u.Email == "admin@test.local");
            var wf1 = new FlowForge.Models.Entities.Workflow("Recovery Test Old", admin.Id) { Status = WorkflowStatus.Active };
            var wf2 = new FlowForge.Models.Entities.Workflow("Recovery Test Fresh", admin.Id) { Status = WorkflowStatus.Active };
            db.Workflows.AddRange(wf1, wf2);
            await db.SaveChangesAsync();

            var oldExec = new FlowForge.Models.Entities.WorkflowExecution(wf1.Id, TriggerType.Manual)
            {
                StartedAt = DateTime.UtcNow.AddMinutes(-5)
            };
            var freshExec = new FlowForge.Models.Entities.WorkflowExecution(wf2.Id, TriggerType.Manual)
            {
                StartedAt = DateTime.UtcNow.AddMinutes(5)
            };
            db.WorkflowExecutions.AddRange(oldExec, freshExec);
            await db.SaveChangesAsync();
            oldExecId = oldExec.Id;
            freshExecId = freshExec.Id;

            var repo = scope.ServiceProvider.GetRequiredService<FlowForge.Repositories.Interfaces.IExecutionRepository>();
            await repo.MarkStaleRunningExecutionsAsFailedAsync(DateTime.UtcNow, DateTime.UtcNow, "Interrupted");
        }

        using (var scope = factory.Services.CreateScope())
        {
            var db = scope.ServiceProvider.GetRequiredService<AppDbContext>();
            var oldAfter = await db.WorkflowExecutions.AsNoTracking().SingleAsync(e => e.Id == oldExecId);
            var freshAfter = await db.WorkflowExecutions.AsNoTracking().SingleAsync(e => e.Id == freshExecId);
            Assert.Equal(ExecutionStatus.Failed, oldAfter.Status);
            Assert.Equal(ExecutionStatus.Running, freshAfter.Status);
        }
    }

    [Fact]
    public async Task ExecutionRetention_DeletesOnlyOldCompletedExecutions()
    {
        await using var smtp = new LocalTestSmtpServer();
        await using var factory = new FlowForgeWebApplicationFactory("Production", smtp.Port);

        int oldDoneId;
        int recentDoneId;
        int runningId;

        using (var scope = factory.Services.CreateScope())
        {
            var db = scope.ServiceProvider.GetRequiredService<AppDbContext>();
            var admin = await db.Users.SingleAsync(u => u.Email == "admin@test.local");
            var wf = new FlowForge.Models.Entities.Workflow("Retention Flow", admin.Id) { Status = WorkflowStatus.Active };
            db.Workflows.Add(wf);
            await db.SaveChangesAsync();

            var oldDone = new FlowForge.Models.Entities.WorkflowExecution(wf.Id, TriggerType.Manual)
            {
                Status = ExecutionStatus.Success,
                StartedAt = DateTime.UtcNow.AddDays(-40),
                CompletedAt = DateTime.UtcNow.AddDays(-40)
            };
            var recentDone = new FlowForge.Models.Entities.WorkflowExecution(wf.Id, TriggerType.Manual)
            {
                Status = ExecutionStatus.Success,
                StartedAt = DateTime.UtcNow.AddDays(-2),
                CompletedAt = DateTime.UtcNow.AddDays(-2)
            };
            var running = new FlowForge.Models.Entities.WorkflowExecution(wf.Id, TriggerType.Manual)
            {
                Status = ExecutionStatus.Running,
                StartedAt = DateTime.UtcNow.AddDays(-40)
            };
            db.WorkflowExecutions.AddRange(oldDone, recentDone, running);
            await db.SaveChangesAsync();
            oldDoneId = oldDone.Id;
            recentDoneId = recentDone.Id;
            runningId = running.Id;

            var repo = scope.ServiceProvider.GetRequiredService<FlowForge.Repositories.Interfaces.IExecutionRepository>();
            var deleted = await repo.DeleteCompletedExecutionsOlderThanAsync(DateTime.UtcNow.AddDays(-30));
            Assert.Equal(1, deleted);
        }

        using (var scope = factory.Services.CreateScope())
        {
            var db = scope.ServiceProvider.GetRequiredService<AppDbContext>();
            Assert.False(await db.WorkflowExecutions.AnyAsync(e => e.Id == oldDoneId));
            Assert.True(await db.WorkflowExecutions.AnyAsync(e => e.Id == recentDoneId));
            Assert.True(await db.WorkflowExecutions.AnyAsync(e => e.Id == runningId));
        }
    }

    private sealed class BlockingTestActionHandler(TaskCompletionSource started) : FlowForge.Services.ExecutionEngine.IActionHandler
    {
        public ActionType ActionType => ActionType.WriteLog;

        public async Task<FlowForge.Services.ExecutionEngine.ActionExecutionResult> ExecuteAsync(
            string configJson,
            CancellationToken cancellationToken = default)
        {
            started.TrySetResult();
            await Task.Delay(TimeSpan.FromSeconds(30), cancellationToken);
            return FlowForge.Services.ExecutionEngine.ActionExecutionResult.Succeeded("should-not-complete");
        }
    }

    [Fact]
    public async Task AuthEndpoints_SetHttpOnlySecureRefreshCookie_OmitTokenFromBody_AndBlockHeaderSpoofing()
    {
        await using var smtp = new LocalTestSmtpServer();
        await using var factory = new FlowForgeWebApplicationFactory("Production", smtp.Port);
        using var client = factory.CreateClient(new WebApplicationFactoryClientOptions
        {
            BaseAddress = new Uri("https://localhost"),
            HandleCookies = true
        });

        var registerResp = await client.PostAsJsonAsync("/api/auth/register", new
        {
            email = "cookie-user@example.com",
            password = "Password@123"
        });
        Assert.Equal(HttpStatusCode.Created, registerResp.StatusCode);

        var registerJson = await registerResp.Content.ReadAsStringAsync();
        Assert.DoesNotContain("refreshToken", registerJson, StringComparison.OrdinalIgnoreCase);

        var setCookie = Assert.Single(registerResp.Headers.GetValues("Set-Cookie"));
        Assert.Contains("flowforge_refresh_token=", setCookie, StringComparison.Ordinal);
        Assert.Contains("httponly", setCookie, StringComparison.OrdinalIgnoreCase);
        Assert.Contains("secure", setCookie, StringComparison.OrdinalIgnoreCase);
        Assert.Contains("samesite=lax", setCookie, StringComparison.OrdinalIgnoreCase);
        Assert.Contains("path=/api/auth", setCookie, StringComparison.OrdinalIgnoreCase);

        // Cookie-only refresh ignores spoofed X-Auth-Token-Transport: body and omits refreshToken from JSON
        using var spoofedRefreshReq = new HttpRequestMessage(HttpMethod.Post, "/api/auth/refresh")
        {
            Content = JsonContent.Create(new { })
        };
        spoofedRefreshReq.Headers.Add("X-Auth-Token-Transport", "body");
        var refreshResp = await client.SendAsync(spoofedRefreshReq);
        Assert.Equal(HttpStatusCode.OK, refreshResp.StatusCode);

        var refreshJson = await refreshResp.Content.ReadAsStringAsync();
        Assert.DoesNotContain("refreshToken", refreshJson, StringComparison.OrdinalIgnoreCase);
        var refreshed = JsonSerializer.Deserialize<AuthResponseDto>(refreshJson, new JsonSerializerOptions { PropertyNameCaseInsensitive = true })!;
        Assert.False(string.IsNullOrWhiteSpace(refreshed.AccessToken));
        Assert.Null(refreshed.RefreshToken);
        var rotatedCookie = Assert.Single(refreshResp.Headers.GetValues("Set-Cookie"));
        Assert.Contains("flowforge_refresh_token=", rotatedCookie, StringComparison.Ordinal);
        Assert.Contains("httponly", rotatedCookie, StringComparison.OrdinalIgnoreCase);
        Assert.Contains("secure", rotatedCookie, StringComparison.OrdinalIgnoreCase);

        // Cookie-only logout revokes the refresh token and clears the cookie
        client.DefaultRequestHeaders.Authorization = new AuthenticationHeaderValue("Bearer", refreshed.AccessToken);
        var logoutResp = await client.PostAsJsonAsync("/api/auth/logout", new { });
        Assert.Equal(HttpStatusCode.NoContent, logoutResp.StatusCode);
        var clearedCookie = Assert.Single(logoutResp.Headers.GetValues("Set-Cookie"));
        Assert.Contains("flowforge_refresh_token=;", clearedCookie, StringComparison.OrdinalIgnoreCase);

        // Refresh after logout fails with 401
        client.DefaultRequestHeaders.Authorization = null;
        var afterLogoutRefresh = await client.PostAsJsonAsync("/api/auth/refresh", new { });
        Assert.Equal(HttpStatusCode.Unauthorized, afterLogoutRefresh.StatusCode);
    }

    [Fact]
    public async Task AuthEndpoints_RespectCookieSecureDefaultsAndExplicitOverride()
    {
        await using var smtp = new LocalTestSmtpServer();

        // Production over plain HTTP behind an internal proxy still marks refresh cookie Secure by default
        await using (var prodFactory = new FlowForgeWebApplicationFactory("Production", smtp.Port))
        using (var prodClient = prodFactory.CreateClient(new WebApplicationFactoryClientOptions { BaseAddress = new Uri("http://localhost") }))
        {
            var resp = await prodClient.PostAsJsonAsync("/api/auth/register", new { email = "prod-http@example.com", password = "Password@123" });
            Assert.Equal(HttpStatusCode.Created, resp.StatusCode);
            var setCookie = Assert.Single(resp.Headers.GetValues("Set-Cookie"));
            Assert.Contains("secure", setCookie, StringComparison.OrdinalIgnoreCase);
        }

        // Development over plain HTTP omits Secure; explicit RefreshCookieSecure=false overrides Production default
        await using (var devFactory = new FlowForgeWebApplicationFactory("Development", smtp.Port))
        using (var devClient = devFactory.CreateClient(new WebApplicationFactoryClientOptions { BaseAddress = new Uri("http://localhost") }))
        {
            var resp = await devClient.PostAsJsonAsync("/api/auth/register", new { email = "dev-http@example.com", password = "Password@123" });
            Assert.Equal(HttpStatusCode.Created, resp.StatusCode);
            var setCookie = Assert.Single(resp.Headers.GetValues("Set-Cookie"));
            Assert.DoesNotContain("; secure", setCookie, StringComparison.OrdinalIgnoreCase);
        }

        await using (var overrideFactory = new FlowForgeWebApplicationFactory(
            "Production",
            smtp.Port,
            extraSettings: new Dictionary<string, string> { ["Jwt:RefreshCookieSecure"] = "false" }))
        using (var overrideClient = overrideFactory.CreateClient(new WebApplicationFactoryClientOptions { BaseAddress = new Uri("http://localhost") }))
        {
            var resp = await overrideClient.PostAsJsonAsync("/api/auth/register", new { email = "override-http@example.com", password = "Password@123" });
            Assert.Equal(HttpStatusCode.Created, resp.StatusCode);
            var setCookie = Assert.Single(resp.Headers.GetValues("Set-Cookie"));
            Assert.DoesNotContain("; secure", setCookie, StringComparison.OrdinalIgnoreCase);
        }
    }

    [Fact]
    public async Task DataProtection_WithConfiguredCertificate_EncryptsStoredKeysInDatabase()
    {
        const string certPassword = "TempCertPassword!2026";
        var tempCertPath = Path.Combine(Path.GetTempPath(), $"flowforge-dp-test-{Guid.NewGuid():N}.pfx");

        using (var rsa = RSA.Create(2048))
        {
            var req = new CertificateRequest("CN=FlowForge-DP-Test", rsa, HashAlgorithmName.SHA256, RSASignaturePadding.Pkcs1);
            using var cert = req.CreateSelfSigned(DateTimeOffset.UtcNow.AddMinutes(-5), DateTimeOffset.UtcNow.AddDays(1));
            await File.WriteAllBytesAsync(tempCertPath, cert.Export(X509ContentType.Pfx, certPassword));
        }

        try
        {
            await using var smtp = new LocalTestSmtpServer();
            await using var factory = new FlowForgeWebApplicationFactory(
                "Production",
                smtp.Port,
                extraSettings: new Dictionary<string, string>
                {
                    ["DataProtection:CertificatePath"] = tempCertPath,
                    ["DataProtection:CertificatePassword"] = certPassword
                });

            using var scope = factory.Services.CreateScope();
            var protector = scope.ServiceProvider.GetRequiredService<IConfigProtectionService>();
            const string secretConfig = "{\"url\":\"https://example.com\",\"method\":\"GET\",\"headers\":{\"Authorization\":\"Bearer top-secret\"}}";
            var protectedConfig = protector.Protect(secretConfig);
            Assert.StartsWith("enc:v1:", protectedConfig, StringComparison.Ordinal);
            Assert.Equal(secretConfig, protector.Unprotect(protectedConfig));

            var db = scope.ServiceProvider.GetRequiredService<AppDbContext>();
            var storedKeys = await db.DataProtectionKeys.AsNoTracking().ToListAsync();
            Assert.NotEmpty(storedKeys);
            Assert.All(storedKeys, key =>
            {
                Assert.NotNull(key.Xml);
                Assert.Contains("encryptedKey", key.Xml, StringComparison.OrdinalIgnoreCase);
            });
        }
        finally
        {
            if (File.Exists(tempCertPath))
            {
                File.Delete(tempCertPath);
            }
        }
    }

    private sealed class FlowForgeWebApplicationFactory : WebApplicationFactory<Program>, IAsyncDisposable
    {
        private readonly string _environment;
        private readonly int _smtpPort;
        private readonly Action<IServiceCollection>? _extraServices;
        private readonly Dictionary<string, string>? _extraSettings;
        private readonly SqliteConnection _connection;

        public FlowForgeWebApplicationFactory(
            string environment,
            int smtpPort,
            Action<IServiceCollection>? extraServices = null,
            Dictionary<string, string>? extraSettings = null)
        {
            _environment = environment;
            _smtpPort = smtpPort;
            _extraServices = extraServices;
            _extraSettings = extraSettings;
            _connection = new SqliteConnection("DataSource=:memory:");
            _connection.Open();
        }

        protected override void ConfigureWebHost(IWebHostBuilder builder)
        {
            builder.UseEnvironment(_environment);
            builder.UseSetting("Hangfire:Enabled", "false");
            builder.UseSetting("Jwt:Key", "Integration-Test-Signing-Key-At-Least-32-Chars!");
            builder.UseSetting("Jwt:Issuer", "FlowForge");
            builder.UseSetting("Jwt:Audience", "FlowForge");
            builder.UseSetting("Jwt:ExpirationMinutes", "60");
            builder.UseSetting("SeedAdmin:Email", "admin@test.local");
            builder.UseSetting("SeedAdmin:Password", "Admin@123456");
            builder.UseSetting("Smtp:Host", "127.0.0.1");
            builder.UseSetting("Smtp:Port", _smtpPort.ToString());
            builder.UseSetting("Smtp:UseSsl", "false");
            builder.UseSetting("Smtp:From", "noreply@flowforge.local");
            builder.UseSetting("Cors:AllowedOrigins:0", "http://localhost:5173");
            if (_extraSettings is not null)
            {
                foreach (var (key, value) in _extraSettings)
                {
                    builder.UseSetting(key, value);
                }
            }

            builder.ConfigureTestServices(services =>
            {
                services.RemoveAll<IDbContextOptionsConfiguration<AppDbContext>>();
                services.RemoveAll<DbContextOptions<AppDbContext>>();
                services.RemoveAll<AppDbContext>();
                services.AddDbContext<AppDbContext>(options => options.UseSqlite(_connection));

                var jobClient = new Mock<IBackgroundJobClient>();
                jobClient
                    .Setup(c => c.Create(It.IsAny<Job>(), It.IsAny<IState>()))
                    .Returns("test-job-1");
                services.RemoveAll<IBackgroundJobClient>();
                services.AddSingleton(jobClient.Object);

                services.RemoveAll<IScheduleSyncService>();
                services.AddSingleton(Mock.Of<IScheduleSyncService>());

                services.RemoveAll<IRecurringJobManager>();
                services.AddSingleton(Mock.Of<IRecurringJobManager>());

                _extraServices?.Invoke(services);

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
