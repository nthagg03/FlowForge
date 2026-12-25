using System.Text;
using FlowForge.Data;
using FlowForge.Infrastructure;
using Microsoft.AspNetCore.Authentication.JwtBearer;
using Microsoft.AspNetCore.DataProtection;
using Microsoft.EntityFrameworkCore;
using Microsoft.IdentityModel.Tokens;
using FlowForge.Repositories;
using FlowForge.Repositories.Interfaces;
using FlowForge.Services;
using FlowForge.Services.Auth;
using FlowForge.Services.Automation;
using FlowForge.Services.ExecutionEngine;
using FlowForge.Services.Interfaces;
using FlowForge.Services.Security;
using Hangfire;

var builder = WebApplication.CreateBuilder(args);

builder.Services.AddOpenApi();

var connectionString = builder.Configuration.GetConnectionString("DefaultConnection")
    ?? throw new InvalidOperationException("Connection string 'DefaultConnection' is not configured.");

builder.Services.AddDbContext<AppDbContext>(options =>
    options.UseSqlServer(connectionString));

// Hangfire background job processing backed by SQL Server
var hangfireEnabled = builder.Configuration.GetValue("Hangfire:Enabled", true);
if (hangfireEnabled)
{
    builder.Services.AddHangfire(config => config
        .SetDataCompatibilityLevel(CompatibilityLevel.Version_180)
        .UseSimpleAssemblyNameTypeSerializer()
        .UseRecommendedSerializerSettings()
        .UseSqlServerStorage(connectionString));
    builder.Services.AddHangfireServer();
}

// Data Protection for encrypting Step ConfigJson at rest — keys persisted durably in SQL Server
builder.Services.AddDataProtection()
    .SetApplicationName("FlowForge")
    .PersistKeysToDbContext<AppDbContext>();
builder.Services.AddSingleton<IConfigProtectionService, ConfigProtectionService>();

// Repositories
builder.Services.AddScoped<IUserRepository, UserRepository>();
builder.Services.AddScoped<IWorkflowRepository, WorkflowRepository>();
builder.Services.AddScoped<IStepRepository, StepRepository>();
builder.Services.AddScoped<ITriggerRepository, TriggerRepository>();
builder.Services.AddScoped<IExecutionRepository, ExecutionRepository>();

// Authentication & Authorization (JWT Bearer)
builder.Services.Configure<JwtOptions>(builder.Configuration.GetSection(JwtOptions.SectionName));
var jwtOptions = builder.Configuration.GetSection(JwtOptions.SectionName).Get<JwtOptions>() ?? new JwtOptions();
if (string.IsNullOrWhiteSpace(jwtOptions.Key) || Encoding.UTF8.GetByteCount(jwtOptions.Key) < 32)
{
    throw new InvalidOperationException(
        "Jwt:Key must be configured (via user-secrets or environment variables) and be at least 32 bytes.");
}

builder.Services
    .AddAuthentication(JwtBearerDefaults.AuthenticationScheme)
    .AddJwtBearer(options =>
    {
        options.TokenValidationParameters = new TokenValidationParameters
        {
            ValidateIssuer = true,
            ValidateAudience = true,
            ValidateLifetime = true,
            ValidateIssuerSigningKey = true,
            ValidIssuer = jwtOptions.Issuer,
            ValidAudience = jwtOptions.Audience,
            IssuerSigningKey = new SymmetricSecurityKey(Encoding.UTF8.GetBytes(jwtOptions.Key)),
            ClockSkew = TimeSpan.FromSeconds(30)
        };
    });
builder.Services.AddAuthorization();
builder.Services.AddHttpContextAccessor();
builder.Services.AddScoped<ICurrentUserService, CurrentUserService>();
builder.Services.AddScoped<IJwtTokenService, JwtTokenService>();
builder.Services.AddScoped<IAuthService, AuthService>();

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

// Outbound SMTP email sender (MailKit)
builder.Services.Configure<SmtpOptions>(builder.Configuration.GetSection(SmtpOptions.SectionName));
builder.Services.AddSingleton<IEmailSender, MailKitEmailSender>();

// Action handlers (singleton — stateless, no DB access)
builder.Services.AddSingleton<IActionHandler, WriteLogActionHandler>();
builder.Services.AddSingleton<IActionHandler, SendEmailActionHandler>();
builder.Services.AddSingleton<IActionHandler, CallApiActionHandler>();
builder.Services.AddSingleton<IActionHandlerResolver, ActionHandlerResolver>();
builder.Services.AddSingleton<IExecutionCancellationRegistry, ExecutionCancellationRegistry>();

// TimeProvider — use system clock; can be replaced in tests
builder.Services.AddSingleton(TimeProvider.System);

// Error handling & health checks
builder.Services.AddExceptionHandler<GlobalExceptionHandler>();
builder.Services.AddProblemDetails();
builder.Services.AddHealthChecks();

builder.Services.AddControllers();

// CORS for frontend origins (Development default: http://localhost:5173; Production via Cors__AllowedOrigins__0)
var allowedOrigins = builder.Configuration.GetSection("Cors:AllowedOrigins").Get<string[]>() ?? [];
builder.Services.AddCors(options =>
{
    options.AddPolicy("Frontend", policy =>
    {
        if (allowedOrigins.Length > 0)
        {
            policy.WithOrigins(allowedOrigins)
                .AllowAnyHeader()
                .AllowAnyMethod();
        }
    });
});

var app = builder.Build();

// Optional automatic migration on startup (enabled in Docker Compose via Database__AutoMigrate=true)
if (app.Configuration.GetValue<bool>("Database:AutoMigrate"))
{
    using var scope = app.Services.CreateScope();
    scope.ServiceProvider.GetRequiredService<AppDbContext>().Database.Migrate();
}

// Eagerly resolve ActionHandlerResolver to detect duplicate registrations at startup.
app.Services.GetRequiredService<IActionHandlerResolver>();

if (app.Environment.IsDevelopment())
{
    app.MapOpenApi();
    if (hangfireEnabled)
    {
        // Hangfire Dashboard (Development local requests only)
        app.UseHangfireDashboard("/hangfire");
    }
}

app.UseExceptionHandler();
app.UseHttpsRedirection();
app.UseCors("Frontend");
app.UseAuthentication();
app.UseAuthorization();
app.MapHealthChecks("/health");
app.MapControllers();

app.Run();

public partial class Program { }
