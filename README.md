# FlowForge

[![CI](https://github.com/nthagg03/FlowForge/actions/workflows/ci.yml/badge.svg)](https://github.com/nthagg03/FlowForge/actions/workflows/ci.yml)

FlowForge is a backend workflow automation platform built with **ASP.NET Core Web API (.NET 10)**, **Entity Framework Core**, **SQL Server**, **Hangfire**, and **JWT Authentication**. Users define multi-step workflows triggered manually, on cron schedules, or via authenticated webhooks, with retryable execution tracking and SSRF-hardened outbound HTTP actions.

### Highlights
- **Strategy-based Execution Engine**: Pluggable `IActionHandler` implementations (`WriteLog`, `CallApi`, `SendEmail`) resolved via DI dictionary (`ActionHandlerResolver`), with per-step retries (up to 3 attempts), 60-second execution budgets, and guaranteed finalization + startup crash recovery.
- **Background Automation**: Hangfire backed by SQL Server for recurring cron schedules (`Schedule` triggers with overlap protection) and non-blocking public webhooks (`POST /api/webhooks/{triggerId}` with server-generated 256-bit secrets hashed with SHA-256).
- **Security by Default**: Connection-time SSRF protection (`SocketsHttpHandler.ConnectCallback` blocking loopback/private/metadata/CGNAT/IPv4-mapped ranges and preventing DNS rebinding), ASP.NET Core Data Protection encryption for `Step.ConfigJson`, per-IP rate limiting on `/api/auth/*` and `/api/webhooks/*`, JWT Bearer authentication with BCrypt password hashing & refresh-token reuse revocation, and per-user ownership authorization (`User` vs `Admin`).
- **Automated Verification & Packaging**: 98 xUnit/Moq unit and HTTP `WebApplicationFactory` integration tests (including `Production` mode, live MailKit SMTP wire delivery, real SQL Server + Hangfire background execution & restart key persistence, JWT refresh/logout rotation, legacy plaintext migration, and real HTTP execution cancellation), Docker multi-stage build + `docker-compose.yml`, and GitHub Actions CI with a SQL Server 2022 service container.

---

## Repository Structure

```text
FlowForge/
├── backend/
│   ├── FlowForge/            # ASP.NET Core Web API (.NET 10)
│   ├── FlowForge.Tests/      # xUnit unit & integration tests
│   ├── FlowForge.slnx
│   ├── Dockerfile
│   └── .dockerignore
├── frontend/                 # React + TypeScript + Vite
├── .github/workflows/ci.yml
├── docker-compose.yml
└── .env.example
```

---

## Architecture Overview

```mermaid
flowchart LR
    Client["Client / REST API"] -->|JWT Bearer| Controllers
    WebhookCaller["External Webhook"] -->|X-Webhook-Secret| Webhooks["WebhooksController"]
    HangfireCron["Hangfire Cron Scheduler"] --> JobRunner["WorkflowJobRunner"]

    subgraph API ["ASP.NET Core Web API (.NET 10)"]
        Controllers["Controllers (Auth, Workflows, Steps, Triggers, Executions)"]
        Webhooks --> WebhookSvc["WebhookService"]
        Controllers --> Services["Services (Workflow, Step, Trigger, Auth)"]
        Services --> ConfigProt["ConfigProtectionService (Data Protection + BCrypt)"]
        Services --> Sync["HangfireScheduleSyncService"]
        WebhookSvc --> HangfireQueue["Hangfire Background Queue"]
        HangfireQueue --> JobRunner
        Controllers --> Executor["WorkflowExecutor"]
        JobRunner --> Executor
        Executor --> Resolver["ActionHandlerResolver"]
        Resolver --> WriteLog["WriteLogActionHandler"]
        Resolver --> CallApi["CallApiActionHandler (SSRF ConnectCallback)"]
        Resolver --> SendEmail["SendEmailActionHandler (MailKit SMTP)"]
        Services --> Repos["Repositories (EF Core)"]
        Executor --> Repos
    end

    Repos --> SqlServer[("SQL Server (Domain Tables + Hangfire)")]
    Sync --> SqlServer
```

### Execution Flow (`Trigger -> Engine -> Handlers -> Log`)

```mermaid
sequenceDiagram
    participant T as Trigger (Manual / Webhook / Cron)
    participant E as WorkflowExecutor
    participant P as ConfigProtectionService
    participant H as IActionHandler (WriteLog / CallApi / SendEmail)
    participant DB as SQL Server

    T->>E: ExecuteAsync(workflowId, triggerType)
    E->>DB: Pre-flight check (Exists, Active, has Steps)
    E->>DB: Create WorkflowExecution (Running)
    loop Each Step ordered by Order ASC
        E->>DB: Create StepExecutionLog (Running)
        E->>P: Unprotect(step.ConfigJson)
        loop Up to 3 attempts (backoff 1s, 2s if IsRetryable)
            E->>H: ExecuteAsync(decryptedConfig, ct)
            H-->>E: ActionExecutionResult (Success / Failed + IsRetryable)
        end
        E->>DB: Update StepExecutionLog (Success / Failed, AttemptCount, Output/Error)
        alt Step Failed
            Note over E: Stop immediately; remaining steps do not run
        end
    end
    E->>DB: finally -> Finalize WorkflowExecution (Success / Failed, CompletedAt)
```

- **Controllers**: Thin HTTP controllers that perform request binding and status code mapping.
- **Services**: Business services orchestration (`WorkflowService`, `StepService`, `TriggerService`).
- **Repositories**: Data access layer isolating Entity Framework Core (`WorkflowRepository`, `StepRepository`, `TriggerRepository`, `ExecutionRepository`).
- **Services/ExecutionEngine**: Core workflow execution engine:
  - `IWorkflowExecutor` / `WorkflowExecutor`: Manages workflow lifecycle, step execution loops, retries, and failure handling.
  - `IActionHandler`: Action contracts and concrete implementations (`WriteLogActionHandler`, `SendEmailActionHandler`, `CallApiActionHandler`).
  - `IActionHandlerResolver` / `ActionHandlerResolver`: Singleton resolver dispatching actions by `ActionType`.
- **Services/Automation**: Background job automation powered by Hangfire (SQL Server storage):
  - `IWorkflowJobRunner` / `WorkflowJobRunner`: Executes scheduled and webhook-triggered workflows in Hangfire background workers (with `[AutomaticRetry(Attempts = 0)]` so Hangfire does not stack retries on top of `WorkflowExecutor`).
  - `IScheduleSyncService` / `HangfireScheduleSyncService`: Synchronizes `Schedule` triggers with Hangfire recurring jobs on trigger/workflow create, update, status change, and delete.
  - `IWebhookService` / `WebhookService`: Authenticates public webhook calls with constant-time secret comparison and enqueues execution in Hangfire.
  - `AutomationStartupService`: Startup hosted service that seeds the optional configured Admin account, recovers stale `Running` executions/step logs as `Failed`, and reconciles active `Schedule` triggers with Hangfire.
- **Services/Auth**: Authentication and authorization layer:
  - `IAuthService` / `AuthService`: User registration (`BCrypt.Net-Next` password hashing, always `UserRole.User`) and login.
  - `IJwtTokenService` / `JwtTokenService`: Generates HMAC-SHA256 JWT Bearer access tokens (`sub`, `email`, `role`).
  - `ICurrentUserService` / `CurrentUserService`: Resolves authenticated `UserId`, `Email`, and `IsAdmin` from JWT claims.
- **Services/Security**: Configuration protection at rest (`IConfigProtectionService` / `ConfigProtectionService`) encrypting `Step.ConfigJson` via ASP.NET Core Data Protection, BCrypt-hashing webhook secrets, and redacting secrets in API responses.
- **Infrastructure**: Centralized exception handling (`GlobalExceptionHandler`) implementing `IExceptionHandler` and outputting standard RFC 9457 `ProblemDetails`.

---

## Key Features & Design Decisions

### 1. Centralized Error Handling (`GlobalExceptionHandler`)
- Custom domain exceptions (`NotFoundException`, `ConflictException`, `BadRequestException`, `UnauthorizedException`, `ForbiddenException`) are mapped to HTTP status codes `404`, `409`, `400`, `401`, and `403` respectively.
- All errors are formatted as RFC 9457 `ProblemDetails` for consistency.
- Step order uniqueness collisions (SQL Server error 2601/2627) and foreign key deletion violations (SQL Server error 547) inherit from `ConflictException` and return `409 Conflict`.
- Unhandled or unexpected exceptions return `500 Internal Server Error` with a generic message to prevent leaking internal stack traces.

### 2. Execution Engine (`WorkflowExecutor`)
- **Pre-flight Validation**:
  - Missing workflow: `NotFoundException` (404)
  - Workflow status not `Active`: `ConflictException` (409)
  - Workflow has no steps: `BadRequestException` (400)
- **Execution Lifecycle & Guarantee**:
  - An initial `WorkflowExecution` record with status `Running` is persisted immediately to establish an `Id`.
  - Sequential step execution ordered by `Order` ascending.
  - Each step creates a `StepExecutionLog` persisted immediately for real-time tracking.
  - **Finalization Guarantee**: Handled in a `finally` block so application errors (unexpected exceptions, cancellation, or timeout) always finalize the execution status. If the database itself fails while saving or the process crashes unexpectedly, `AutomationStartupService` marks stale `Running` executions and step logs as `Failed` on the next startup.
- **Retry Mechanism**:
  - Up to 3 attempts with configurable exponential backoff delays (`[1000ms, 2000ms]`).
  - Retries are only performed when `ActionExecutionResult.IsRetryable` is `true`.
  - Missing action handlers or unhandled exceptions are treated as non-retryable failures.
- **Cancellation & Timeouts**:
  - A dedicated `CancellationTokenSource` with a 60-second limit guards against handler deadlocks.
  - Does **not** pass `HttpContext.RequestAborted` directly to the workflow execution loop, ensuring atomic execution recording even if the client disconnects.
- **Data Protection**:
  - Step `Output` is truncated to 2000 characters to match database column limits.
  - Request header values and request bodies are never written to logs, `Output`, or `ErrorMessage`.

### 3. `CallApi` Action Security & Reliability
- **SSRF Protection**:
  - **Runtime URL validation**: Re-validates stored configuration on every execution (`http`/`https` schemes only, no userinfo, URL length ≤ 2048 characters).
  - **Connection-time IP filtering (`SocketsHttpHandler.ConnectCallback`)**: Resolves DNS once, filters out disallowed addresses, and connects directly to the validated IP to prevent DNS rebinding. Blocks loopback (`127.0.0.0/8`, `::1`), private (`10.0.0.0/8`, `172.16.0.0/12`, `192.168.0.0/16`), link-local and cloud metadata (`169.254.0.0/16`, `fe80::/10`), CGNAT (`100.64.0.0/10`), unspecified (`0.0.0.0/8`, `::`), multicast (`224.0.0.0/4`, `ff00::/8`), reserved/broadcast (`240.0.0.0/4`), IPv6 ULA (`fc00::/7`), and IPv4-mapped IPv6 (`::ffff:a.b.c.d`, evaluated against the inner IPv4 address).
  - **No automatic redirects**: `AllowAutoRedirect = false`; any `3xx` response fails immediately without retrying.
  - **Generic block responses**: Blocked targets fail non-retryably with `"Target address is not allowed."` without exposing resolved IPs or internal network details.
- **Size & Header Limits**:
  - Rejects `Host`, `Content-Length`, `Transfer-Encoding`, and `Connection` headers; enforces at most 20 headers and a 4096-character header value limit (validated at step creation with `400 Bad Request` and re-checked at runtime).
  - Request body limited to 64 KB.
  - Response reading uses `HttpCompletionOption.ResponseHeadersRead` and reads at most 64 KB; `Output` records the status code, reason phrase, and up to 1000 characters of the response body (response headers are not persisted).
- **Timeouts & Idempotent Retry Classification**:
  - 15-second per-request timeout using a `CancellationTokenSource` linked to the executor's 60-second token (executor cancellation rethrows `OperationCanceledException`; per-request timeout is classified by method idempotency).
  - `2xx`: success.
  - `429` / `503`: always retryable (explicit pre-processing rejection).
  - `408`, other `5xx`, `HttpRequestException`, and per-request timeouts: retryable for idempotent HTTP methods (`GET`, `PUT`, `DELETE`) or when the caller supplies an `Idempotency-Key` header; non-retryable for `POST`/`PATCH` without `Idempotency-Key` to prevent duplicate side effects.
  - `3xx`, other `4xx`, SSRF blocks, and invalid configuration: non-retryable failure.
- **Data Privacy**: Request header values and request bodies are never written to application logs, `Output`, or `ErrorMessage`.

### 4. Automation (Hangfire Background Jobs, Webhooks & SMTP)
- **Webhook Triggers (`POST /api/webhooks/{triggerId}`)**:
  - When creating a Webhook trigger (or changing a trigger from another type to `Webhook`), the server generates a cryptographically random 32-byte URL-safe secret, returns it **once** in `webhookSecret`, and stores only its SHA-256 hash (`secretSha256`).
  - Regular `PUT /api/workflows/{workflowId}/triggers/{id}` updates on an existing Webhook trigger **preserve** the current secret; use `POST /api/workflows/{workflowId}/triggers/{id}/rotate-secret` to explicitly rotate it and invalidate the old secret.
  - Public endpoint authenticated via the `X-Webhook-Secret` header using `CryptographicOperations.FixedTimeEquals`. Returns the same `401 Unauthorized` response (`"Invalid webhook request."`) for missing secrets, nonexistent triggers, non-webhook triggers, and mismatched secrets to prevent trigger enumeration.
  - Legacy fallback support for pre-SHA256 BCrypt (`secretHash`) and plaintext (`secret`) rows remains temporarily in `WebhookService` for migration compatibility (scheduled for removal after migration completes, target `2027-03-31`).
  - Only triggers workflows in `Active` status with at least one step (`409 Conflict` / `400 Bad Request` otherwise); enqueues execution in Hangfire and returns `202 Accepted` without blocking the caller.
- **Rate Limiting & Reverse Proxy**:
  - Per-IP fixed-window rate limiting (`AddRateLimiter`) protects `/api/auth/*` (`20 req/min` default, configurable via `RateLimiting:AuthPermitLimit`) and `/api/webhooks/*` (`60 req/min` default, configurable via `RateLimiting:WebhookPermitLimit`), returning RFC 9457 `429 Too Many Requests` with `Retry-After`.
  - `UseForwardedHeaders()` runs before `UseRateLimiter()`. When deployed behind Nginx or a load balancer, set `ForwardedHeaders__KnownProxies__0` (and `__1`, etc.) to your proxy IP(s); otherwise all clients share the proxy's `RemoteIpAddress` rate-limit bucket.
- **Real SMTP Delivery (`SendEmailActionHandler`)**:
  - Sends real emails over SMTP using **MailKit** (`MailKitEmailSender`), configured via `Smtp:Host`, `Smtp:Port`, `Smtp:UseSsl`, `Smtp:From`, `Smtp:Username`, `Smtp:Password`, and `Smtp:TimeoutSeconds`.
  - Fails explicitly (non-retryable) when SMTP is not configured or credentials fail; retries explicit transient 4xx SMTP rejections and TCP connect failures (`SocketException`), while **not** auto-retrying uncertain timeouts or mid-stream I/O drops to prevent duplicate email delivery.
- **Schedule Triggers (Cron) & Overlap Guard**:
  - Backed by Hangfire with SQL Server storage (`DefaultConnection`) and Hangfire Dashboard at `/hangfire` (local requests only by default).
  - Recurring jobs (`schedule-trigger-{triggerId}`) are automatically registered, updated, or removed whenever a trigger or workflow is created, edited, activated/deactivated, or deleted, and reconciled on startup.
  - Protected by `[DisableConcurrentExecution]` and a `HasRunningExecutionAsync` check so slow runs never overlap the next cron tick.
- **Startup Recovery (Race-Free)**:
  - `AutomationStartupService` is registered before `AddHangfireServer()` and only marks `Running` executions/step logs whose `StartedAt` precedes the current startup UTC timestamp as `Failed`, preventing newly started jobs from being terminated.

### 5. Authentication & Ownership Authorization (JWT + BCrypt)
- **JWT Bearer Authentication**:
  - `POST /api/auth/register` hashes passwords with BCrypt (`BCrypt.Net-Next`) and always creates accounts with `UserRole.User`.
  - `POST /api/auth/login` verifies credentials and returns a signed HMAC-SHA256 JWT access token (60-minute expiry) plus a 7-day refresh token stored as a SHA-256 hash in SQL Server (`RefreshTokens`).
  - `POST /api/auth/refresh` rotates refresh tokens (revoking the old token and issuing a new pair); `POST /api/auth/logout` revokes the refresh token.
  - An initial `Admin` account is seeded automatically at startup when `SeedAdmin:Email` and `SeedAdmin:Password` are configured.
- **Ownership & Role-Based Access**:
  - Workflows belong to a `User` via foreign key `UserId` (`Users.Id`). `CreateWorkflowDto` no longer accepts `CreatedBy`; ownership is taken directly from the authenticated JWT.
  - Standard users can only view, modify, delete, and run their own workflows, steps, triggers, and executions; accessing another user's resource returns `403 Forbidden` (`ProblemDetails`).
  - `Admin` users can access all workflows and executions across users.
  - `POST /api/webhooks/{triggerId}` remains public (`[AllowAnonymous]`) and authenticates callers via `X-Webhook-Secret`.
  - `/hangfire` Dashboard is enabled only in `Development` (local requests only).

### 6. Secret & Configuration Protection
- **Encrypted `Step.ConfigJson` at Rest**: `StepService` encrypts `ConfigJson` using ASP.NET Core Data Protection (`enc:v1:...`) before persisting to SQL Server; Data Protection keys are persisted durably in SQL Server (`DataProtectionKeys` table via `Microsoft.AspNetCore.DataProtection.EntityFrameworkCore`) so encrypted data survives restarts and server moves. **Threat-model note**: because `DataProtectionKeys` is stored in the same SQL Server database as the encrypted `Step.ConfigJson` column, this encryption primarily mitigates accidental column/log/API exposure rather than full database compromise; production deployments should additionally protect keys with an X.509 certificate or external KMS (e.g., Azure Key Vault / AWS KMS). `WorkflowExecutor` decrypts at runtime; `StepsController` masks `CallApi` header values, request bodies, and sensitive URL query parameters (`key`, `token`, `secret`, `password`, `auth`, `sig`) as `***` in responses.
- **JWT Signing Key, SeedAdmin Guard & Refresh Token Reuse Detection**: The API refuses to start if `Jwt:Key` is shorter than 32 bytes or starts with `ChangeMe`, or if `SeedAdmin:Password` (when `SeedAdmin:Email` and `SeedAdmin:Password` are configured) is shorter than 12 characters or starts with `ChangeMe`. Replaying a revoked refresh token immediately revokes all active refresh tokens for that user. Login always verifies a BCrypt hash (using a dummy hash for unknown emails) to reduce email-enumeration timing leaks.
- **SHA-256 Webhook Secrets & Legacy Migration**: `TriggerService` generates 32-byte random Webhook secrets returned once and stores only their SHA-256 hash (`secretSha256`), redacting them as `{"secret":"***"}` in GET responses. `AutomationStartupService` safely migrates any legacy plaintext `Step.ConfigJson` or Webhook `secret` rows in place on startup (idempotent).
- **Frontend Token Storage & Security Headers (Known Trade-offs)**: The React frontend currently stores access and refresh tokens in `localStorage` (no `dangerouslySetInnerHTML`/`eval`, low XSS surface); for higher-assurance production deployments, move the refresh token into an `HttpOnly; Secure; SameSite` cookie and serve `Content-Security-Policy`, `X-Content-Type-Options: nosniff`, and frame-protection headers from your reverse proxy/static host.
- **Secrets Management & Docker DB Privilege**: `Jwt:Key`, `DB_APP_PASSWORD`, `SeedAdmin`, and `Smtp:Password` must be supplied via `dotnet user-secrets` (local development) or environment variables and never committed to source control. In Docker Compose, SQL Server binds only to `127.0.0.1:1433` and the API connects using a dedicated `flowforge_app` login scoped to `FlowForgeDb` (`db_owner` is granted on that single database so `Database:AutoMigrate=true` can apply EF Core migrations at startup; it has no `sysadmin`/`sa` privileges).

---

## API Endpoints

### Auth
| Method | Route | Description |
|---|---|---|
| `POST` | `/api/auth/register` | Register a new `User` account (BCrypt password hash) and return JWT + refresh token (`201 Created`) |
| `POST` | `/api/auth/login` | Authenticate with email/password and return JWT + refresh token (`200 OK`) |
| `POST` | `/api/auth/refresh` | Rotate a valid refresh token for a new JWT + refresh token (`200 OK`) |
| `POST` | `/api/auth/logout` | Revoke a refresh token (`[Authorize]`, `204 No Content`) |
| `GET` | `/api/auth/me` | Return current authenticated user claims (`[Authorize]`) |

### Workflows (`[Authorize]`)
| Method | Route | Description |
|---|---|---|
| `POST` | `/api/workflows` | Create a new workflow (Draft status by default) |
| `GET` | `/api/workflows` | List all workflows |
| `GET` | `/api/workflows/{id}` | Get workflow by ID |
| `PUT` | `/api/workflows/{id}` | Update workflow name and status (`0 = Draft`, `1 = Active`, `2 = Inactive`) |
| `DELETE` | `/api/workflows/{id}` | Delete workflow and cascade-delete steps & triggers |
| `POST` | `/api/workflows/{id}/run` | Execute workflow synchronously (`TriggerType.Manual`) |

### Steps (`[Authorize]`)
| Method | Route | Description |
|---|---|---|
| `POST` | `/api/workflows/{workflowId}/steps` | Add a step to a workflow |
| `GET` | `/api/workflows/{workflowId}/steps` | Get all steps for a workflow ordered by `Order` |
| `GET` | `/api/workflows/{workflowId}/steps/{id}` | Get step by ID |
| `PUT` | `/api/workflows/{workflowId}/steps/reorder` | Atomically reorder all steps in a single DB transaction (`{ stepIds }`) |
| `PUT` | `/api/workflows/{workflowId}/steps/{id}` | Update step configuration and order (preserves redacted `***` `CallApi` secrets) |
| `DELETE` | `/api/workflows/{workflowId}/steps/{id}` | Delete step (prevents deletion if execution logs exist -> `409 Conflict`) |

### Triggers (`[Authorize]`)
| Method | Route | Description |
|---|---|---|
| `POST` | `/api/workflows/{workflowId}/triggers` | Add a trigger to a workflow (`0 = Schedule`, `1 = Webhook`, `2 = Manual`) |
| `GET` | `/api/workflows/{workflowId}/triggers` | List all triggers for a workflow |
| `GET` | `/api/workflows/{workflowId}/triggers/{id}` | Get trigger by ID |
| `PUT` | `/api/workflows/{workflowId}/triggers/{id}` | Update trigger type and configuration (preserves existing Webhook secret unless transitioning to Webhook) |
| `POST` | `/api/workflows/{workflowId}/triggers/{id}/rotate-secret` | Explicitly rotate a Webhook trigger's 256-bit secret and return the new secret once |
| `DELETE` | `/api/workflows/{workflowId}/triggers/{id}` | Delete trigger |

### Webhooks, Health & Dashboard
| Method | Route | Description |
|---|---|---|
| `POST` | `/api/webhooks/{triggerId}` | Public webhook trigger authenticated via `X-Webhook-Secret` header (`202 Accepted`, enqueued in Hangfire) |
| `GET` | `/health` | Health check endpoint (`200 Healthy`) |
| `GET` | `/hangfire` | Hangfire Dashboard (enabled only in `Development`, local requests only) |

### Dashboard & Executions (`[Authorize]`)
| Method | Route | Description |
|---|---|---|
| `GET` | `/api/dashboard/summary` | Workflow & execution summary counts + 10 recent executions (scoped per user or all for Admin) |
| `GET` | `/api/executions` | Paginated global executions filtered by `workflowId`, `status`, `from`, `to`, `page`, `pageSize` |
| `GET` | `/api/workflows/{workflowId}/executions` | Get paginated executions for a workflow (newest first, `page` & `pageSize`) |
| `GET` | `/api/executions/{id}` | Get execution details with chronological step logs (`0 = Running`, `1 = Success`, `2 = Failed`, `3 = Cancelled`) |
| `POST` | `/api/executions/{id}/cancel` | Request cancellation of an active `Running` execution (`202 Accepted`; `409` if not running) |

---

## Getting Started

### Option A: Run with Docker Compose (Recommended)
1. Copy the environment template and set strong credentials:
```bash
cp .env.example .env
```
2. Start SQL Server 2022 and the FlowForge API (auto-applies EF Core migrations and persists Data Protection keys in a Docker volume):
```bash
docker compose up --build
```
3. Verify the API is healthy:
```bash
curl http://localhost:8080/health
```
*(In `Production` mode, `/hangfire` and `/openapi/v1.json` are disabled by default. Set `ASPNETCORE_ENVIRONMENT=Development` in `.env` to inspect the Hangfire Dashboard locally.)*

### Option B: Run Locally (.NET 10 + SQL Server Express)

#### Prerequisites
- [.NET 10 SDK](https://dotnet.microsoft.com/)
- SQL Server Express / LocalDB

### Configuration
Update the database connection string in `backend/FlowForge/appsettings.json` if needed, then configure `Jwt:Key` (minimum 32 bytes) and optional `SeedAdmin` credentials via `dotnet user-secrets`:
```bash
cd backend/FlowForge
dotnet user-secrets set "Jwt:Key" "your-strong-signing-key-at-least-32-characters"
dotnet user-secrets set "SeedAdmin:Email" "admin@flowforge.local"
dotnet user-secrets set "SeedAdmin:Password" "Admin@123456"
# Optional SMTP settings for SendEmail action
dotnet user-secrets set "Smtp:Host" "smtp.example.com"
dotnet user-secrets set "Smtp:From" "noreply@example.com"
dotnet user-secrets set "Smtp:Username" "smtp-user"
dotnet user-secrets set "Smtp:Password" "smtp-password"
```
```json
{
  "ConnectionStrings": {
    "DefaultConnection": "Server=localhost\\SQLEXPRESS;Database=FlowForgeDb;Trusted_Connection=True;TrustServerCertificate=True;"
  }
}
```

### Apply Migrations
```bash
cd backend/FlowForge
dotnet ef database update
```

### Run the Application
```bash
cd backend/FlowForge
dotnet run
```

### Run the Frontend (React + TypeScript + Vite)
1. Copy the environment file (default points to `http://localhost:5083`):
```bash
cd frontend
cp .env.example .env
```
2. Install dependencies and start the Vite dev server (`http://localhost:5173`):
```bash
npm install
npm run dev
```
3. Build for production:
```bash
npm run build
```
Backend CORS origins are configured via `Cors:AllowedOrigins` (default `http://localhost:5173` in `appsettings.Development.json`; set `Cors__AllowedOrigins__0` in Production).

### Run Unit & Integration Tests
```bash
dotnet test backend/FlowForge.slnx
```

### Testing the Endpoints
Open and run requests in `backend/FlowForge/FlowForge.http` using Visual Studio, VS Code REST Client extension, or JetBrains Rider (run `#0 authLogin` first to populate `{{token}}`).

### CI/CD
GitHub Actions ([`.github/workflows/ci.yml`](.github/workflows/ci.yml)) runs automatically on pushes and pull requests to `main` with a SQL Server 2022 service container:
1. `dotnet restore`, `dotnet build -c Release`, and `dotnet test -c Release` (all 98 unit, HTTP integration, and real SQL Server + Hangfire tests).
2. `npm ci` and `npm run build` in `frontend/` (TypeScript check + Vite production bundle).
3. `docker build` to verify the multi-stage Linux container image.