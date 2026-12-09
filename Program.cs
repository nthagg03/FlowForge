using FlowForge.Data;
using FlowForge.Infrastructure;
using Microsoft.EntityFrameworkCore;
using FlowForge.Repositories;
using FlowForge.Repositories.Interfaces;
using FlowForge.Services;
using FlowForge.Services.Automation;
using FlowForge.Services.ExecutionEngine;
using FlowForge.Services.Interfaces;
using Hangfire;

var builder = WebApplication.CreateBuilder(args);

builder.Services.AddOpenApi();

var connectionString = builder.Configuration.GetConnectionString("DefaultConnection")
    ?? throw new InvalidOperationException("Connection string 'DefaultConnection' is not configured.");

builder.Services.AddDbContext<AppDbContext>(options =>
    options.UseSqlServer(connectionString));

// Hangfire background job processing backed by SQL Server
builder.Services.AddHangfire(config => config
    .SetDataCompatibilityLevel(CompatibilityLevel.Version_180)
    .UseSimpleAssemblyNameTypeSerializer()
    .UseRecommendedSerializerSettings()
    .UseSqlServerStorage(connectionString));
builder.Services.AddHangfireServer();

// Repositories
builder.Services.AddScoped<IWorkflowRepository, WorkflowRepository>();
builder.Services.AddScoped<IStepRepository, StepRepository>();
builder.Services.AddScoped<ITriggerRepository, TriggerRepository>();
builder.Services.AddScoped<IExecutionRepository, ExecutionRepository>();

// Services
builder.Services.AddScoped<IWorkflowService, WorkflowService>();
builder.Services.AddScoped<IStepService, StepService>();
builder.Services.AddScoped<ITriggerService, TriggerService>();
builder.Services.AddScoped<IWorkflowExecutor, WorkflowExecutor>();

// Automation (Hangfire job runner, schedule sync, webhook, startup recovery)
builder.Services.AddScoped<IWorkflowJobRunner, WorkflowJobRunner>();
builder.Services.AddScoped<IWebhookService, WebhookService>();
builder.Services.AddSingleton<IScheduleSyncService, HangfireScheduleSyncService>();
builder.Services.AddHostedService<AutomationStartupService>();

// Outbound HTTP client for CallApi action (SSRF-hardened, redirects disabled)
builder.Services.AddHttpClient(CallApiActionHandler.HttpClientName, client =>
{
    client.Timeout = CallApiActionHandler.RequestTimeout;
})
.ConfigurePrimaryHttpMessageHandler(() => new SocketsHttpHandler
{
    AllowAutoRedirect = false,
    ConnectCallback = SsrfProtection.ConnectCallbackAsync,
    PooledConnectionLifetime = TimeSpan.FromMinutes(2)
});

// Action handlers (singleton — stateless, no DB access)
builder.Services.AddSingleton<IActionHandler, WriteLogActionHandler>();
builder.Services.AddSingleton<IActionHandler, SendEmailActionHandler>();
builder.Services.AddSingleton<IActionHandler, CallApiActionHandler>();
builder.Services.AddSingleton<IActionHandlerResolver, ActionHandlerResolver>();

// TimeProvider — use system clock; can be replaced in tests
builder.Services.AddSingleton(TimeProvider.System);

// Error handling
builder.Services.AddExceptionHandler<GlobalExceptionHandler>();
builder.Services.AddProblemDetails();

builder.Services.AddControllers();

var app = builder.Build();

// Eagerly resolve ActionHandlerResolver to detect duplicate registrations at startup.
app.Services.GetRequiredService<IActionHandlerResolver>();

if (app.Environment.IsDevelopment())
{
    app.MapOpenApi();
}

app.UseExceptionHandler();
app.UseHttpsRedirection();

// Hangfire Dashboard (restricted to local requests by default; secure with auth in Phase 5)
app.UseHangfireDashboard("/hangfire");

app.MapControllers();

app.Run();
