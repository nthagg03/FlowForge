using System.Net;
using System.Net.Http.Headers;
using System.Net.Http.Json;
using FlowForge.Models.DTOs;
using FlowForge.Models.Enums;
using Microsoft.AspNetCore.Hosting;
using Microsoft.AspNetCore.Mvc.Testing;
using Microsoft.Data.SqlClient;

namespace FlowForge.Tests;

/// <summary>
/// Real SQL Server + Real Hangfire end-to-end integration test.
/// Runs automatically when FLOWFORGE_SQLSERVER_TEST_CONNECTION is configured (e.g., in GitHub Actions CI or locally).
/// </summary>
public class SqlServerHangfireIntegrationTests
{
    private const string EnvVarName = "FLOWFORGE_SQLSERVER_TEST_CONNECTION";

    [Fact]
    public async Task RealSqlServerAndHangfire_ExecutesWebhookInBackground_AndDecryptsStepAfterRestart()
    {
        var baseConnection = Environment.GetEnvironmentVariable(EnvVarName);
        if (string.IsNullOrWhiteSpace(baseConnection))
        {
            return;
        }

        var dbName = $"FlowForgeCiTest_{Guid.NewGuid():N}";
        var csBuilder = new SqlConnectionStringBuilder(baseConnection) { InitialCatalog = dbName };
        var testConnectionString = csBuilder.ConnectionString;

        int workflowId;
        int triggerId;

        try
        {
            // Instance 1: runs EF Core migrations, installs Hangfire SQL tables, seeds Admin,
            // creates encrypted step + BCrypt-hashed webhook trigger, and runs real Hangfire background job.
            await using (var factory1 = new SqlServerWebAppFactory(testConnectionString))
            {
                using var client = factory1.CreateClient();

                var health = await client.GetAsync("/health");
                Assert.Equal(HttpStatusCode.OK, health.StatusCode);

                var login = await client.PostAsJsonAsync("/api/auth/login", new
                {
                    email = "admin@ci.local",
                    password = "Admin@CiPassword123!"
                });
                Assert.Equal(HttpStatusCode.OK, login.StatusCode);
                var auth = (await login.Content.ReadFromJsonAsync<AuthResponseDto>())!;
                client.DefaultRequestHeaders.Authorization = new AuthenticationHeaderValue("Bearer", auth.AccessToken);

                var wf = (await (await client.PostAsJsonAsync("/api/workflows", new { name = "Real Hangfire SQL Flow" }))
                    .Content.ReadFromJsonAsync<WorkflowResponseDto>())!;
                workflowId = wf.Id;

                var stepResp = await client.PostAsJsonAsync($"/api/workflows/{workflowId}/steps", new
                {
                    order = 0,
                    actionType = ActionType.WriteLog,
                    configJson = "{\"message\":\"Executed by real Hangfire on SQL Server\"}"
                });
                Assert.Equal(HttpStatusCode.Created, stepResp.StatusCode);

                var step2Resp = await client.PostAsJsonAsync($"/api/workflows/{workflowId}/steps", new
                {
                    order = 1,
                    actionType = ActionType.WriteLog,
                    configJson = "{\"message\":\"Chained: {{steps.1.output.message}}\"}"
                });
                Assert.Equal(HttpStatusCode.Created, step2Resp.StatusCode);

                var trigger = (await (await client.PostAsJsonAsync($"/api/workflows/{workflowId}/triggers", new
                {
                    triggerType = TriggerType.Webhook,
                    configJson = "{}"
                })).Content.ReadFromJsonAsync<TriggerResponseDto>())!;
                Assert.False(string.IsNullOrWhiteSpace(trigger.WebhookSecret));
                triggerId = trigger.Id;

                var activate = await client.PutAsJsonAsync($"/api/workflows/{workflowId}", new
                {
                    name = "Real Hangfire SQL Flow",
                    status = WorkflowStatus.Active
                });
                Assert.Equal(HttpStatusCode.OK, activate.StatusCode);

                // Invoke public webhook without JWT -> real Hangfire background server picks up and runs it
                using var anonClient = factory1.CreateClient();
                using var whReq = new HttpRequestMessage(HttpMethod.Post, $"/api/webhooks/{triggerId}");
                whReq.Headers.Add("X-Webhook-Secret", trigger.WebhookSecret);
                var whResp = await anonClient.SendAsync(whReq);
                Assert.Equal(HttpStatusCode.Accepted, whResp.StatusCode);

                ExecutionResponseDto? completed = null;
                for (var attempt = 0; attempt < 40; attempt++)
                {
                    var executions = await client.GetFromJsonAsync<List<ExecutionResponseDto>>(
                        $"/api/workflows/{workflowId}/executions");
                    completed = executions?.FirstOrDefault(e =>
                        e.TriggerType == TriggerType.Webhook && e.Status == ExecutionStatus.Success);
                    if (completed is not null)
                    {
                        break;
                    }

                    await Task.Delay(500);
                }

                Assert.NotNull(completed);
            }

            // Instance 2 (full host restart): proves DataProtectionKeys persisted in SQL Server decrypt
            // the Step.ConfigJson created by Instance 1 and execute the workflow cleanly.
            await using (var factory2 = new SqlServerWebAppFactory(testConnectionString))
            {
                using var client2 = factory2.CreateClient();
                var login2 = await client2.PostAsJsonAsync("/api/auth/login", new
                {
                    email = "admin@ci.local",
                    password = "Admin@CiPassword123!"
                });
                var auth2 = (await login2.Content.ReadFromJsonAsync<AuthResponseDto>())!;
                client2.DefaultRequestHeaders.Authorization = new AuthenticationHeaderValue("Bearer", auth2.AccessToken);

                var runAfterRestart = await client2.PostAsync($"/api/workflows/{workflowId}/run", null);
                Assert.Equal(HttpStatusCode.OK, runAfterRestart.StatusCode);
                var exec2 = (await runAfterRestart.Content.ReadFromJsonAsync<ExecutionResponseDto>())!;
                Assert.Equal(ExecutionStatus.Success, exec2.Status);
            }
        }
        finally
        {
            await DropDatabaseAsync(baseConnection, dbName);
        }
    }

    private static async Task DropDatabaseAsync(string baseConnection, string dbName)
    {
        var masterCs = new SqlConnectionStringBuilder(baseConnection) { InitialCatalog = "master" }.ConnectionString;
        await using var conn = new SqlConnection(masterCs);
        await conn.OpenAsync();
        await using var cmd = conn.CreateCommand();
        cmd.CommandText = $"""
            IF DB_ID(N'{dbName}') IS NOT NULL
            BEGIN
                ALTER DATABASE [{dbName}] SET SINGLE_USER WITH ROLLBACK IMMEDIATE;
                DROP DATABASE [{dbName}];
            END
            """;
        await cmd.ExecuteNonQueryAsync();
    }

    private sealed class SqlServerWebAppFactory(string connectionString) : WebApplicationFactory<Program>
    {
        protected override void ConfigureWebHost(IWebHostBuilder builder)
        {
            builder.UseEnvironment("Production");
            builder.UseSetting("Database:AutoMigrate", "true");
            builder.UseSetting("Hangfire:Enabled", "true");
            builder.UseSetting("ConnectionStrings:DefaultConnection", connectionString);
            builder.UseSetting("Jwt:Key", "SqlServer-Hangfire-Integration-Key-At-Least-32-Chars!");
            builder.UseSetting("Jwt:Issuer", "FlowForge");
            builder.UseSetting("Jwt:Audience", "FlowForge");
            builder.UseSetting("SeedAdmin:Email", "admin@ci.local");
            builder.UseSetting("SeedAdmin:Password", "Admin@CiPassword123!");
        }
    }
}
