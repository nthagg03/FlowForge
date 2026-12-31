using System.Diagnostics;
using System.Net;
using System.Security.Cryptography.X509Certificates;
using System.Text;
using System.Threading.RateLimiting;
using FlowForge.Data;
using FlowForge.Infrastructure;
using FlowForge.Repositories;
using FlowForge.Repositories.Interfaces;
using FlowForge.Services;
using FlowForge.Services.Auth;
using FlowForge.Services.Automation;
using FlowForge.Services.ExecutionEngine;
using FlowForge.Services.Interfaces;
using FlowForge.Services.Security;
using Hangfire;
using Microsoft.AspNetCore.Authentication.JwtBearer;
using Microsoft.AspNetCore.DataProtection;
using Microsoft.AspNetCore.HttpOverrides;
using Microsoft.AspNetCore.Mvc;
using Microsoft.EntityFrameworkCore;
using Microsoft.IdentityModel.Tokens;

var builder = WebApplication.CreateBuilder(args);

builder.Services.AddOpenApi();

var connectionString = builder.Configuration.GetConnectionString("DefaultConnection")
    ?? throw new InvalidOperationException("Connection string 'DefaultConnection' is not configured.");

builder.Services.AddDbContext<AppDbContext>(options =>
    options.UseSqlServer(connectionString));

// Hangfire storage registration (server starts AFTER AutomationStartupService below to avoid startup race).
var hangfireEnabled = builder.Configuration.GetValue("Hangfire:Enabled", true);
if (hangfireEnabled)
{
    builder.Services.AddHangfire(config => config
        .SetDataCompatibilityLevel(CompatibilityLevel.Version_180)
        .UseSimpleAssemblyNameTypeSerializer()
        .UseRecommendedSerializerSettings()
        .UseSqlServerStorage(connectionString));
}

// Data Protection for encrypting Step ConfigJson at rest — keys persisted durably in SQL Server
var dataProtectionBuilder = builder.Services.AddDataProtection()
    .SetApplicationName("FlowForge")
    .PersistKeysToDbContext<AppDbContext>();

var dpCertPath = builder.Configuration["DataProtection:CertificatePath"];
if (!string.IsNullOrWhiteSpace(dpCertPath))
{
    var dpCertPassword = builder.Configuration["DataProtection:CertificatePassword"];
    var dpCert = X509CertificateLoader.LoadPkcs12FromFile(dpCertPath, dpCertPassword);
    dataProtectionBuilder
        .ProtectKeysWithCertificate(dpCert)
        .UnprotectKeysWithAnyCertificate(dpCert);
}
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
JwtOptions.ValidateKey(jwtOptions.Key);

// Fail fast if SeedAdmin:Password is configured with a weak or placeholder value.
if (!string.IsNullOrWhiteSpace(builder.Configuration["SeedAdmin:Email"]))
{
    AutomationStartupService.ValidateSeedAdminPassword(builder.Configuration["SeedAdmin:Password"]);
}

// Forwarded headers for accurate client IP rate limiting when deployed behind a reverse proxy.
var knownProxyValues = builder.Configuration.GetSection("ForwardedHeaders:KnownProxies").Get<string[]>() ?? [];
var knownNetworkValues = builder.Configuration.GetSection("ForwardedHeaders:KnownIPNetworks").Get<string[]>() ?? [];
builder.Services.Configure<ForwardedHeadersOptions>(options =>
{
    options.ForwardedHeaders = ForwardedHeaders.XForwardedFor | ForwardedHeaders.XForwardedProto;
    if (knownProxyValues.Length > 0 || knownNetworkValues.Length > 0)
    {
        options.KnownIPNetworks.Clear();
        options.KnownProxies.Clear();
        foreach (var rawIp in knownProxyValues)
        {
            if (IPAddress.TryParse(rawIp, out var proxyIp))
            {
                options.KnownProxies.Add(proxyIp);
            }
        }

        foreach (var rawCidr in knownNetworkValues)
        {
            if (System.Net.IPNetwork.TryParse(rawCidr, out var network))
            {
                options.KnownIPNetworks.Add(network);
            }
        }
    }
});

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

// Per-IP rate limiting for anonymous auth and webhook endpoints
var authPermitLimit = builder.Configuration.GetValue("RateLimiting:AuthPermitLimit", 20);
var webhookPermitLimit = builder.Configuration.GetValue("RateLimiting:WebhookPermitLimit", 60);
builder.Services.AddRateLimiter(options =>
{
    options.RejectionStatusCode = StatusCodes.Status429TooManyRequests;
    options.OnRejected = async (context, cancellationToken) =>
    {
        if (context.Lease.TryGetMetadata(MetadataName.RetryAfter, out var retryAfter))
        {
            context.HttpContext.Response.Headers.RetryAfter =
                Math.Max(1, (int)Math.Ceiling(retryAfter.TotalSeconds)).ToString();
        }

        context.HttpContext.Response.StatusCode = StatusCodes.Status429TooManyRequests;
        await context.HttpContext.Response.WriteAsJsonAsync(new ProblemDetails
        {
            Status = StatusCodes.Status429TooManyRequests,
            Title = "Too Many Requests",
            Detail = "Too many requests. Please try again later.",
            Instance = context.HttpContext.Request.Path
        }, cancellationToken);
    };

    options.AddPolicy("AuthPolicy", httpContext =>
        RateLimitPartition.GetFixedWindowLimiter(
            partitionKey: httpContext.Connection.RemoteIpAddress?.ToString() ?? "unknown",
            factory: _ => new FixedWindowRateLimiterOptions
            {
                PermitLimit = authPermitLimit,
                Window = TimeSpan.FromMinutes(1),
                QueueLimit = 0,
                AutoReplenishment = true
            }));

    options.AddPolicy("WebhookPolicy", httpContext =>
        RateLimitPartition.GetFixedWindowLimiter(
            partitionKey: httpContext.Connection.RemoteIpAddress?.ToString() ?? "unknown",
            factory: _ => new FixedWindowRateLimiterOptions
            {
                PermitLimit = webhookPermitLimit,
                Window = TimeSpan.FromMinutes(1),
                QueueLimit = 0,
                AutoReplenishment = true
            }));
});

// Services
builder.Services.AddScoped<IWorkflowService, WorkflowService>();
builder.Services.AddScoped<IStepService, StepService>();
builder.Services.AddScoped<ITriggerService, TriggerService>();
builder.Services.AddScoped<IExecutionService, ExecutionService>();
builder.Services.AddScoped<IWorkflowExecutor, WorkflowExecutor>();

// Automation (startup recovery MUST run before Hangfire server begins picking up jobs)
builder.Services.AddScoped<IWorkflowJobRunner, WorkflowJobRunner>();
builder.Services.AddScoped<IWebhookService, WebhookService>();
builder.Services.AddSingleton<IScheduleSyncService, HangfireScheduleSyncService>();
builder.Services.AddHostedService<AutomationStartupService>();
if (hangfireEnabled)
{
    builder.Services.AddHangfireServer();
}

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
builder.Services.AddHealthChecks()
    .AddCheck<DatabaseHealthCheck>("database");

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
                .AllowAnyMethod()
                .AllowCredentials();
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

// Correlation ID middleware so every HTTP log line can be traced end-to-end.
app.Use(async (context, next) =>
{
    const string headerName = "X-Correlation-ID";
    var incoming = context.Request.Headers[headerName].FirstOrDefault();
    var correlationId = !string.IsNullOrWhiteSpace(incoming) &&
        incoming.Length <= 64 &&
        incoming.All(c => c is >= '!' and <= '~')
            ? incoming
            : Activity.Current?.Id ?? context.TraceIdentifier;

    context.Response.Headers[headerName] = correlationId;
    var logger = context.RequestServices.GetRequiredService<ILoggerFactory>().CreateLogger("FlowForge.Request");
    using (logger.BeginScope(new Dictionary<string, object> { ["CorrelationId"] = correlationId }))
    {
        await next();
    }
});

app.UseForwardedHeaders();
app.UseHttpsRedirection();
app.UseCors("Frontend");
app.UseRateLimiter();
app.UseAuthentication();
app.UseAuthorization();
app.MapHealthChecks("/health");
app.MapControllers();

app.Run();

public partial class Program { }
