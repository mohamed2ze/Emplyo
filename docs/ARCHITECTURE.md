# Architecture

## Overview

Emplyo is a **modular monolith** built with ASP.NET Core MVC and EF Core. It is
organized into four production projects plus two test projects, with a strict,
one-directional dependency graph:

```
Emplyo.Web  ──▶  Emplyo.Infrastructure  ──▶  Emplyo.Application  ──▶  Emplyo.Domain
```

| Project | Responsibility | Key dependencies |
| --- | --- | --- |
| `Emplyo.Domain` | Entities, enums, value objects (e.g. `WorkingDayCalculator`, `EmploymentStatusPolicy`), domain exceptions. Pure C#. | none |
| `Emplyo.Application` | Use cases / application services, DTOs, abstraction interfaces. Contains business workflows. | Domain, EF Core (abstractions only) |
| `Emplyo.Infrastructure` | EF Core `AppDbContext`, ASP.NET Core Identity, migrations, file storage, audit, settings, clock, MailKit email + outbox processor, transaction runner, ClamAV scanner. | Application, EF Core SqlServer, Identity, MailKit |
| `Emplyo.Web` | MVC controllers, Razor views, view models, design system, filters, SignalR hub/notifier, security middleware, health checks, composition root (`Program.cs`). | Infrastructure, Serilog, OpenTelemetry, SignalR |

Dependency inversion is used for cross-cutting concerns: the Application layer
declares interfaces such as `IApplicationDbContext`, `ICurrentUserService`,
`IAuditService`, `INotificationService`, `IFileStorageService`, `IIdentityService`,
`IAppSettingsService`, `ITransactionRunner`, `IMalwareScanner`, `IEmailQueue`,
`IRealtimeNotifier`, `IDataExportService`, `IDataRetentionService`,
`IEmployeeImportService`, and `ILeaveAdministrationService`; Infrastructure (or
the Web layer, for HTTP/SignalR-specific concerns such as `ICurrentUserService`
and `IRealtimeNotifier`) provides the implementations.

## Layer rules

- **Domain** does not reference EF Core or ASP.NET Core.
- **Application** services contain business rules and orchestrate persistence via
  `IApplicationDbContext`. They never reference HTTP or Razor.
- **Infrastructure** implements persistence and external integrations. It is the
  only project that references `Microsoft.EntityFrameworkCore.SqlServer`.
- **Web** handles HTTP, presentation, and request-level authorization. Controllers
  are kept thin and delegate to Application services; strongly typed view models
  are used for all forms (entities are never bound directly).

## Application services

Business workflows live in cohesive services grouped by module:

| Module | Service | Highlights |
| --- | --- | --- |
| Leave | `LeaveService`, `LeaveTypeService`, `HolidayService`, `LeaveAdministrationService` | holiday-aware working-day calculation, partial-day (quarter/half/three-quarter, morning/afternoon) and cross-year requests, overlap detection, race-safe submission, balance deduction/restoration, self-approval prevention, idempotent accrual and rollover |
| Employees | `EmployeeService`, `EmployeeImportService` | uniqueness of number/email, status transitions, manager/department validation, contact updates, CSV bulk import with per-row reporting |
| Lifecycle | `LifecycleService` | onboarding templates, offboarding checklists, controlled termination |
| Announcements | `AnnouncementService`, `AnnouncementEmailProcessor` | audience targeting, scheduling, publish/archive, one-time announcement email queueing into the outbox |
| Documents | `DocumentService` | extension/size/content-type validation, optional ClamAV scan, safe storage, orphan cleanup on failure, audited lifecycle |
| Notifications | `NotificationService` | in-app notifications to users and roles plus best-effort SignalR push |
| Reporting | `ReportService` | aggregations for reports and CSV export |
| Dashboard | `DashboardService` | role-specific dashboards using grouped aggregate queries |
| Users | `UserAdminService` | Identity-backed account administration |
| Auditing | `AuditQueryService`, `DataRetentionService`, `DataExportService` | append-only audit querying, operator-run retention cleanup, per-employee CSV data-subject export |

## Key design decisions

- **Pragmatic clean architecture.** Rather than adding a mediator/CQRS layer that
  would increase indirection without benefit at this size, the Application layer
  exposes cohesive services. This keeps the code readable while preserving
  separation of concerns.
- **`IApplicationDbContext` abstraction.** The Application layer depends on an
  interface exposing `DbSet<T>` and `SaveChangesAsync`, implemented by
  `AppDbContext`. This avoids generic repositories that duplicate EF Core, while
  keeping infrastructure substitutable and testable.
- **No business logic in views or controllers.** Controllers map HTTP to service
  calls and shape view models; all rules live in Application/Domain.
- **Domain exceptions mapped to HTTP.** `DomainException` (and subclasses
  `BusinessRuleException`, `ConflictException`, `NotFoundException`,
  `ForbiddenException`) are translated by `DomainExceptionFilter` into friendly
  responses (409 for conflicts/concurrency tokens, 403/404 pages, 400 JSON/toast).
- **Time handling.** Timestamps are persisted in UTC. A configurable IANA time
  zone (`AppSettings`) is used for display and for computing attendance and leave
  dates via `TimeZoneProvider`. The server's local time zone is never assumed.
- **Concurrency.** Sensitive entities (`Employee`, `LeaveRequest`, `LeaveBalance`,
  `AttendanceRecord`, `EmployeeDocument`, `Announcement`, `EmailOutboxMessage`)
  use SQL Server `rowversion` concurrency tokens. Multi-step write workflows use
  `ITransactionRunner` (`EfTransactionRunner`), which executes inside an explicit
  transaction with the SQL Server retry execution strategy so retries and
  transactions compose safely.
- **Partial-day leave and balances.** `LeaveRequest` persists `DayPortion`
  (`FullDay=100`, `ThreeQuarterDay=75`, `HalfDay=50`, `QuarterDay=25`) and
  `DaySession` (`None`/`Morning`/`Afternoon`); a `[NotMapped] IsHalfDay` shim
  keeps legacy code compatible. `LeaveBalance` stores `CarriedOverDays` and
  `CarriedOverFromYear`; remaining days include carry-over. Accrual and rollover
  are idempotent operator CLI tasks, never startup work.
- **Durable email outbox.** Password-reset and announcement emails are written to
  `EmailOutboxMessages` inside the business transaction and delivered by the
  hosted `EmailOutboxProcessor` through MailKit with exponential backoff, attempt
  limits, and stale-lease recovery. `AnnouncementEmailProcessor` queues each
  published/due announcement once (`EmailQueuedAtUtc`). Disabled email is a
  successful no-op.
- **Upload safety.** `IFileStorageService` is swappable via `Storage:Provider`
  (only the local filesystem provider ships; unsupported values fail fast with
  guidance). `IMalwareScanner` (`ClamAvMalwareScanner`, host/port configurable)
  runs before persistence when `MalwareScanning:Enabled`; failed uploads delete
  the stored file.
- **Real-time notifications.** Notifications are persisted first, then pushed
  best-effort to the recipient's SignalR group through `IRealtimeNotifier`; the
  hub `/hubs/notifications` requires authentication and enables server-side
  SignalR.
- **Observability and health.** Serilog writes structured console and rolling
  file logs. OpenTelemetry traces/metrics export over OTLP only when
  `OpenTelemetry:OtlpEndpoint` is configured. `/health/live` is process-only,
  `/health/ready` checks SQL Server (tagged `ready`), and `/health` remains an
  alias for readiness. Data Protection keys persist under `App_Data`.
- **Controlled initialization.** Migrations, administrator provisioning, dev
  seeding, leave accrual/rollover, CSV import/export, and retention are explicit
  CLI commands. Ordinary startup only performs idempotent role seeding and starts
  the background email processors.

## Request pipeline

1. `UseForwardedHeaders` (trusted proxies only) and
   `UseExceptionHandler` (production) / `UseDeveloperExceptionPage` (development).
2. `UseStatusCodePagesWithReExecute` → friendly status pages.
3. `UseStaticFiles`, security-headers middleware, `UseRouting`,
   `UseRateLimiter`, `UseAuthentication`, `UseAuthorization`,
   `UseMfaEnforcement` (only active when `Security:RequireMfaForPrivileged`).
4. MVC with global `AutoValidateAntiforgeryToken` and `DomainExceptionFilter`.
5. `MapHub<NotificationHub>("/hubs/notifications")` (authenticated SignalR hub).
6. Health checks: `/health/live` (no checks), `/health/ready` (database tagged
   `ready`), and `/health` (readiness alias).

Security-headers middleware adds a strict CSP (`script-src 'self'`,
`style-src 'self'`, no inline styles/scripts), `nosniff`, frame denial, referrer
and permissions policy, and `no-store`/`no-referrer` for sensitive pages. The
rate limiter protects the anonymous authentication POST endpoints by client IP.
Hosted services `EmailOutboxProcessor` and `AnnouncementEmailProcessor` drain
the outbox and queue scheduled announcement emails. See
[SECURITY.md](SECURITY.md).

## Extensibility

The module boundaries make it straightforward to add new bounded modules
(e.g. payroll, performance reviews) by adding an entity, a migration, an
Application service, and a controller/views, without modifying unrelated modules.
