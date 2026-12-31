# FlowForge

[![CI](https://github.com/nthagg03/FlowForge/actions/workflows/ci.yml/badge.svg)](https://github.com/nthagg03/FlowForge/actions/workflows/ci.yml)

FlowForge is a backend workflow automation platform built with **ASP.NET Core Web API (.NET 10)**, **Entity Framework Core**, **SQL Server**, **Hangfire**, and **JWT Authentication**. Users define multi-step workflows triggered manually, on cron schedules, or via authenticated webhooks, with retryable execution tracking and SSRF-hardened outbound HTTP actions.

### Highlights
- **Strategy-based Execution Engine**: Pluggable `IActionHandler` implementations (`WriteLog`, `CallApi`, `SendEmail`) resolved via DI dictionary (`ActionHandlerResolver`), with per-step retries (up to 3 attempts), 60-second execution budgets, and guaranteed finalization + startup crash recovery.
- **Background Automation**: Hangfire backed by SQL Server for recurring cron schedules (`Schedule` triggers with overlap protection) and non-blocking public webhooks (`POST /api/webhooks/{triggerId}` with server-generated 256-bit secrets hashed with SHA-256).
- **Security by Default**: Connection-time SSRF protection (`SocketsHttpHandler.ConnectCallback` blocking loopback/private/metadata/CGNAT/IPv4-mapped ranges and preventing DNS rebinding), ASP.NET Core Data Protection encryption for `Step.ConfigJson`, per-IP rate limiting on `/api/auth/*` and `/api/webhooks/*`, JWT Bearer authentication with BCrypt password hashing & refresh-token reuse revocation, and per-user ownership authorization (`User` vs `Admin`).
- **Automated Verification & Packaging**: 140 xUnit/Moq unit and HTTP `WebApplicationFactory` integration tests (including `Production` mode, cookie-only `HttpOnly; Secure` refresh/logout with header-spoof protection, certificate-encrypted Data Protection keys, live MailKit SMTP wire delivery, real SQL Server + Hangfire background execution & restart key persistence, JWT refresh/logout & reuse revocation, per-IP rate limiting with `ForwardedHeaders`, Phase 9 expression data flow & encrypted snapshot concurrency, and daily execution retention cleanup), 4 frontend `apiClient` unit tests (`node --test`), fullstack Docker Compose (unprivileged Nginx frontend + .NET API + SQL Server with least-privilege login), and GitHub Actions CI with a SQL Server 2022 service container.

---

## Screenshots

| Sign In | Dashboard |
| :---: | :---: |
| ![FlowForge Login](docs/screenshots/login.png) | ![FlowForge Dashboard](docs/screenshots/dashboard.png) |

| Visual Workflow Studio | Execution Detail |
| :---: | :---: |
| ![FlowForge Workflow Builder](docs/screenshots/workflow-builder.png) | ![FlowForge Execution Detail](docs/screenshots/execution-detail.png) |

---

## Repository Structure

```text
FlowForge/
├── backend/
│   ├── FlowForge/            # ASP.NET Core Web API (.NET 10)
│   │   └── Infrastructure/   # GlobalExceptionHandler, DatabaseHealthCheck
│   ├── FlowForge.Tests/      # xUnit unit & integration tests
│   ├── FlowForge.slnx
│   ├── Dockerfile
│   └── .dockerignore
├── frontend/                 # React + TypeScript + Vite
│   ├── Dockerfile            # Multi-stage Node 24 -> Nginx 1.27
│   └── nginx.conf            # SPA fallback, /api proxy & security headers
├── .github/workflows/ci.yml
├── docker-compose.yml
└── .env.example
```

---

## Architecture Overview

```mermaid
flowchart LR
    Browser["Browser"] --> Frontend["Frontend (React + TypeScript + Vite / Nginx)"]
    Frontend -->|"/api (JWT Bearer)"| Controllers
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
  - `UseForwardedHeaders()` runs before `UseRateLimiter()` and supports both `ForwardedHeaders:KnownProxies` (IPs) and `ForwardedHeaders:KnownIPNetworks` (CIDRs). In Docker Compose, `frontend` (Nginx) uses static IP `172.28.0.10` on `flowforge-net` and `api` sets `ForwardedHeaders__KnownProxies__0=172.28.0.10` so each real client IP gets its own rate-limit bucket. When deploying behind an external Nginx/load balancer, configure that proxy's IP/CIDR as well.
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
  - `POST /api/auth/login` verifies credentials and returns a signed HMAC-SHA256 JWT access token (15-minute expiry by default) plus a 7-day refresh token stored as a SHA-256 hash in SQL Server (`RefreshTokens`) and delivered via an `HttpOnly` cookie.
  - `POST /api/auth/refresh` rotates refresh tokens (revoking the old token and issuing a new pair); `POST /api/auth/logout` revokes the refresh token and clears the cookie.
  - An initial `Admin` account is seeded automatically at startup when `SeedAdmin:Email` and `SeedAdmin:Password` are configured.
- **Ownership & Role-Based Access**:
  - Workflows belong to a `User` via foreign key `UserId` (`Users.Id`). `CreateWorkflowDto` no longer accepts `CreatedBy`; ownership is taken directly from the authenticated JWT.
  - Standard users can only view, modify, delete, and run their own workflows, steps, triggers, and executions; accessing another user's resource returns `403 Forbidden` (`ProblemDetails`).
  - `Admin` users can access all workflows and executions across users.
  - `POST /api/webhooks/{triggerId}` remains public (`[AllowAnonymous]`) and authenticates callers via `X-Webhook-Secret`.
  - `/hangfire` Dashboard is enabled only in `Development` (local requests only).

### 6. Secret & Configuration Protection
- **Encrypted `Step.ConfigJson` at Rest**: `StepService` encrypts `ConfigJson` using ASP.NET Core Data Protection (`enc:v1:...`) before persisting to SQL Server; Data Protection keys are persisted durably in SQL Server (`DataProtectionKeys` table via `Microsoft.AspNetCore.DataProtection.EntityFrameworkCore`) so encrypted data survives restarts and server moves. **Optional certificate protection**: set `DataProtection:CertificatePath` and `DataProtection:CertificatePassword` (`DP_CERT_PATH` / `DP_CERT_PASSWORD` in Docker Compose) to wrap stored keys with an X.509 PKCS#12 certificate via `ProtectKeysWithCertificate` so a database-only leak cannot decrypt `ConfigJson` or execution snapshots. (Example: `openssl req -x509 -newkey rsa:2048 -nodes -keyout dp.key -out dp.crt -days 365 -subj "/CN=FlowForge-DP" && openssl pkcs12 -export -out flowforge-dp.pfx -inkey dp.key -in dp.crt`.) `WorkflowExecutor` decrypts at runtime; `StepsController` masks `CallApi` header values, request bodies, and sensitive URL query parameters (`key`, `token`, `secret`, `password`, `auth`, `sig`) as `***` in responses.
- **JWT Signing Key, SeedAdmin Guard & Refresh Token Reuse Detection**: The API refuses to start if `Jwt:Key` is shorter than 32 bytes or starts with `ChangeMe`, or if `SeedAdmin:Password` (when `SeedAdmin:Email` and `SeedAdmin:Password` are configured) is shorter than 12 characters or starts with `ChangeMe`. Replaying a revoked refresh token immediately revokes all active refresh tokens for that user. Login always verifies a BCrypt hash (using a dummy hash for unknown emails) to reduce email-enumeration timing leaks.
- **SHA-256 Webhook Secrets & Legacy Migration**: `TriggerService` generates 32-byte random Webhook secrets returned once and stores only their SHA-256 hash (`secretSha256`), redacting them as `{"secret":"***"}` in GET responses. `AutomationStartupService` safely migrates any legacy plaintext `Step.ConfigJson` or Webhook `secret` rows in place on startup (idempotent).
- **Frontend Token Storage & Security Headers**: The React frontend keeps the short-lived (15-minute) JWT access token **in JavaScript memory only** (no tokens are written to `localStorage` or `sessionStorage`) and uses the `HttpOnly`, `SameSite=Lax` cookie (`flowforge_refresh_token`, `Path=/api/auth`) for refresh, silent reload restoration, and logout. **Cookie-only by default**: browser JSON responses omit `refreshToken` completely so XSS cannot read it from `/api/auth/refresh`; non-browser API clients may opt into JSON-body transport by sending `X-Auth-Token-Transport: body` (never honored for cookie-originated refreshes). The `Secure` flag defaults to `true` outside `Development` (overridable via `Jwt:RefreshCookieSecure`), and Nginx preserves upstream `X-Forwarded-Proto` via `map`. Production frontend runs on non-root `nginxinc/nginx-unprivileged:1.27-alpine` (port `8080`) and serves `Content-Security-Policy`, `X-Content-Type-Options: nosniff`, `X-Frame-Options: DENY`, `Referrer-Policy`, and `Permissions-Policy`.
- **Secrets Management, `AllowedHosts` & Docker DB Privilege**: `Jwt:Key`, `DB_APP_PASSWORD`, `SeedAdmin`, and `Smtp:Password` must be supplied via `dotnet user-secrets` (local development) or environment variables and never committed to source control. Restrict `AllowedHosts` (`ALLOWED_HOSTS` in `.env`) to your exact domain(s) in production. In Docker Compose, SQL Server binds only to `127.0.0.1:1433` and the API connects using a dedicated `flowforge_app` login scoped to `FlowForgeDb` (`db_owner` is granted on that single database so `Database:AutoMigrate=true` can apply EF Core migrations at startup; it has no `sysadmin`/`sa` privileges). Public cloud deployment requires placing a TLS-terminating reverse proxy with HSTS (`Strict-Transport-Security`) in front of Nginx.

### 7. Data Flow & Execution Consistency (Phase 9)
- **Structured Step Outputs**: Every step stores both human-readable `Output` (max 2000 chars) and bounded `OutputJson` (max 4000 chars): `WriteLog` (`{ logged, message }`), `CallApi` (`{ statusCode, reasonPhrase, body }` without request/response headers or request body), and `SendEmail` (`{ sent, to, messageId }`).
- **Expression Resolution**: Downstream steps reference succeeded prior steps via `{{steps.<N>.output(.path)?}}` (including shorthand `{{steps.1.output.exchangeRate}}` for JSON `CallApi` bodies) across `WriteLog.message`, `CallApi.url`/`headers`/`body`, and `SendEmail.to`/`subject`/`body`. Standalone `}}` (such as nested JSON `{"user":{"name":"a"}}`) is treated as plain text; prefix with a backslash (`\{{...}}`) to emit a literal `{{`. Isolated per execution via `WorkflowExecutionContext`; blocks future/failed/null references, validates resolved length and CR/LF bounds for both `CallApi` and `SendEmail`, and enforces full URL + connection-time SSRF validation **after** resolution.
- **Encrypted Execution Snapshots**: On execution start, `WorkflowExecutor` captures and encrypts an immutable snapshot (`StepsSnapshotJson` + `WorkflowNameSnapshot`). Mid-run workflow edits/reorders never alter an in-flight execution, and `ExecutionDetailDto.SnapshotSteps` returns redacted configs.
- **Concurrency & Shutdown Distinction**: Filtered unique index `IX_WorkflowExecutions_WorkflowId_ActiveRunning` (`WHERE [Status] = 0`) enforces at most one active `Running` execution per workflow across multiple workers (`409 Conflict` for manual runs; clean skip for schedule/webhook). `FailureReason` distinguishes user cancellation (`Cancelled`), graceful `ApplicationStopping` shutdown (`Failed`), timeout (`Failed`), and worker crash recovery (`AutomationStartupService`).

### 8. Observability & Operations (Phase 10)
- **Correlation IDs & Structured Logging**: Every HTTP request echoes/generates `X-Correlation-ID` in a logging scope; `WorkflowExecutor` scopes `ExecutionId`, `WorkflowId`, and `TriggerType` around start, retry, step completion, and finalization logs without logging secrets.
- **Database Health Check**: `GET /health` runs `DatabaseHealthCheck` (`CanConnectAsync`) so orchestrators detect SQL Server outages instead of reporting process liveness only.
- **Execution Log Retention**: `AutomationStartupService` prunes completed executions older than `Retention:ExecutionLogDays` (default `30` days; set `0` to disable) on startup AND registers the daily Hangfire recurring job `system-execution-retention` (`0 3 * * *` UTC) so long-running servers keep tables bounded without affecting `Running` records.
- **Production Frontend Proxy & Security Headers**: `frontend/nginx.conf` disables version disclosure (`server_tokens off`), caches immutable `/assets/` (`Cache-Control: public, immutable`), proxies `/api/` and `/health` same-origin to `api:8080` with forwarded IP headers, and sets `Content-Security-Policy` (note: `style-src 'unsafe-inline'` is an intentional trade-off for React/inline styles), `X-Content-Type-Options: nosniff`, `X-Frame-Options: DENY`, `Referrer-Policy`, and `Permissions-Policy`. In production, terminate TLS (HTTPS) with `Strict-Transport-Security` (HSTS) in front of Nginx.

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
2. Start SQL Server 2022, one-shot `sqlserver-init` (creates least-privilege `flowforge_app` login), the FlowForge API, and the Nginx-served React frontend:
```bash
docker compose up --build
```
3. Open the app at `http://localhost:3000` (API bound strictly to `127.0.0.1:8080`, SQL Server bound to `127.0.0.1:1433`). Verify health:
```bash
curl http://localhost:3000/health
```
*(In `Production` mode, `/hangfire` and `/openapi/v1.json` are disabled by default. Set `ASPNETCORE_ENVIRONMENT=Development` in `.env` to inspect the Hangfire Dashboard locally.)*

#### Deployment & Rollback Checklist
- Replace all `ChangeMe*` values in `.env` (`JWT_KEY` ≥ 32 bytes, `SEED_ADMIN_PASSWORD` ≥ 12 chars, `SA_PASSWORD`, `DB_APP_PASSWORD`) and set `ForwardedHeaders__KnownProxies__0` if running behind an external reverse proxy/load balancer.
- Back up SQL Server before deploying schema migrations. Migrations in this repository are additive (non-destructive); roll back by redeploying the previous image tag and reverting only additive columns/indexes if required.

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
1. `dotnet restore`, `dotnet build -c Release`, and `dotnet test -c Release` (all 140 unit, HTTP integration, and real SQL Server + Hangfire tests).
2. `npm ci`, `npm run lint`, `npm test`, and `npm run build` in `frontend/` (oxlint + 4 Node `apiClient` unit tests + TypeScript + Vite production bundle).
3. `docker compose config --quiet` and Docker image builds for both `backend/` and `frontend/`.

---

## Portfolio / CV Highlights
- Built **FlowForge**, a fullstack modular-monolith workflow automation platform with ASP.NET Core (.NET 10), EF Core, SQL Server, Hangfire, and React/TypeScript (8 screens including a 3-pane sequential Workflow Studio and live execution monitoring).
- Designed a resilient execution engine supporting structured step outputs, isolated `{{steps.<N>.output...}}` expression resolution, encrypted execution snapshots, idempotency-aware retries, real MailKit SMTP delivery, user cancellation, and crash/shutdown recovery.
- Implemented layered security: connection-time SSRF protection (`SocketsHttpHandler.ConnectCallback`), ASP.NET Core Data Protection encryption at rest, JWT auth with BCrypt + refresh-token reuse revocation, server-generated SHA-256 webhook secrets (`FixedTimeEquals`), uniform `401` anti-enumeration, and per-IP rate limiting with `ForwardedHeaders`.
- Automated quality & packaging with 140 xUnit/Moq unit and real SQL Server + Hangfire integration tests, 4 frontend `apiClient` unit tests, multi-stage Docker images (API + unprivileged Nginx frontend with CSP headers and least-privilege SQL login), and GitHub Actions CI.