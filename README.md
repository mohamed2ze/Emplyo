# Emplyo — Employee Management System

<p align="center">
  <img src="assets/Emplyo-banner.png" alt="Emplyo — Employee Management System" width="420" />
</p>

Emplyo is a complete, professional employee management web application built with
**.NET 10 (ASP.NET Core MVC)**, **Entity Framework Core 10**, and
**Microsoft SQL Server**. It provides role-aware dashboards, employee and
organizational management, attendance, leave workflows, lifecycle management,
document storage, announcements, reporting, auditing, and secure account
administration.

> Status: functional and verified. See [Verification](#verification) and
> [Known limitations](#known-limitations).

---

## Table of contents

1. [Feature overview](#feature-overview)
2. [Technology stack](#technology-stack)
3. [Solution architecture](#solution-architecture)
4. [Prerequisites](#prerequisites)
5. [SQL Server setup](#sql-server-setup)
6. [Configuration](#configuration)
7. [Database migrations](#database-migrations)
8. [Administrator provisioning](#administrator-provisioning)
9. [Development data](#development-data)
10. [Running the application](#running-the-application)
11. [Running tests](#running-tests)
12. [Roles and authorization](#roles-and-authorization)
13. [Verification](#verification)
14. [Security notes](#security-notes)
15. [Deployment](#deployment)
16. [Known limitations](#known-limitations)
17. [Further documentation](#further-documentation)

---

## Feature overview

- **Dashboards** tailored to Administrator, HR Manager, and Employee roles using
  real data and charts.
- **Global quick search** (`Ctrl/Cmd+K`) with role-scoped results for pages,
  employees (HR/administrators), and the signed-in employee's leave requests.
- **Accessible, responsive interface** — off-canvas mobile navigation, native
  confirmation dialogs and toasts, keyboard-navigable tables and filters, sticky
  form actions, password visibility toggle, and WebP illustrations with PNG
  fallbacks.
- **Employee management** — rich profiles, search, filters, sorting, server-side
  pagination, status lifecycle, profile photos, and employment history.
- **Departments & positions** — organizational structure, department heads, and
  staff counts.
- **Attendance** — clock in/out, late detection based on a configurable work-day
  start, corrections with audit trail, summaries and reports.
- **Leave management** — configurable leave types, balances, holiday-aware
  working-day calculation, full/three-quarter/half/quarter-day requests with
  optional morning/afternoon sessions, cross-year requests, annual accrual and
  year-end carry-over via explicit CLI commands, request/approval/rejection/
  cancellation workflows with notifications.
- **Onboarding & offboarding** — checklists, templates, task tracking, and
  controlled termination that preserves history.
- **Employee CSV import** — bulk import from a CSV file through the UI or the
  `import-employees` CLI command, with per-row error reporting and duplicate
  skipping.
- **Announcements** — audience targeting, scheduling, publishing, and archiving,
  with one-time announcement notification emails queued through the durable
  outbox.
- **In-app notifications** with real-time SignalR push, linking to authorized pages.
- **Document management** — validated uploads, server-generated filenames, storage
  outside the web root, authorized downloads, confidential documents, cleanup of
  orphaned files on failure, and optional ClamAV malware scanning.
- **Reporting & CSV export** — headcount, status, leave utilization, attendance,
  and employee directory, with formula-injection-safe CSV output, plus a
  per-employee data-subject export and operator-run retention cleanup.
- **Audit logging** of important operations.
- **User & account management** — ASP.NET Core Identity, role assignment, lockout,
  password reset, secure first-administrator provisioning, and opt-in TOTP
  multi-factor authentication with recovery codes (optional enforcement for
  privileged roles).
- **Durable email delivery** — MailKit SMTP transport behind a retried database
  outbox; password-reset and announcement emails are queued rather than sent
  inline.
- **Administrative settings** — organization name, IANA time zone, work-day start.

## Technology stack

| Area | Technology |
| --- | --- |
| Runtime | .NET 10 (net10.0) |
| Web | ASP.NET Core MVC, Razor, Bootstrap 5, Bootstrap Icons, Chart.js, SignalR |
| Data | EF Core 10, `Microsoft.EntityFrameworkCore.SqlServer` |
| Database | Microsoft SQL Server (2022/2025 verified) |
| Identity | ASP.NET Core Identity (cookie authentication, TOTP MFA) |
| Email | MailKit SMTP + durable database outbox |
| Observability | Serilog, OpenTelemetry (OTLP when configured) |
| Security scanning | ClamAV optional malware scan, CodeQL, Trivy, NuGet audit |
| Testing | xUnit, SQLite in-memory unit tests, `Microsoft.AspNetCore.Mvc.Testing`, Microsoft Playwright (with axe WCAG 2.1 AA scans) |
| Tooling | .NET CLI, `dotnet-ef`, User Secrets, Docker Compose, locked NuGet restore |

## Solution architecture

Emplyo is a **modular monolith** following Clean Architecture principles:

```
Emplyo/
├── Emplyo.sln
├── src/
│   ├── Emplyo.Domain/        # Entities, enums, value objects, exceptions (no EF/ASP.NET)
│   ├── Emplyo.Application/   # Use cases, DTOs, service interfaces, business rules
│   ├── Emplyo.Infrastructure/# EF Core DbContext, Identity, migrations, external services
│   └── Emplyo.Web/           # MVC controllers, Razor views, design system, composition root
├── tests/
│   ├── Emplyo.UnitTests/         # Business-rule unit tests (SQLite in-memory)
│   ├── Emplyo.IntegrationTests/  # Real HTTP + real SQL Server tests
│   └── Emplyo.E2ETests/          # Real Chromium browser smoke tests
├── docs/
├── Dockerfile
├── docker-compose.yml
└── README.md
```

Dependency direction: `Web → Infrastructure → Application → Domain`.
The Domain layer has no dependency on EF Core or ASP.NET Core. See
[`docs/ARCHITECTURE.md`](docs/ARCHITECTURE.md) for details and design
decisions, and [`docs/PROJECT-STRUCTURE.md`](docs/PROJECT-STRUCTURE.md) for
the full repository map and where new code belongs.

## Prerequisites

- Ubuntu Linux (tested on Ubuntu 26.04) — other Linux distributions should work.
- [.NET 10 SDK](https://dotnet.microsoft.com/) (`dotnet --version` → 10.x).
- Docker with an accessible **Microsoft SQL Server** instance (the project was
  developed against an existing container publishing port `1433`).
- `dotnet-ef` CLI tool (see [Database migrations](#database-migrations)).

Verify your environment:

```bash
dotnet --info
dotnet --list-sdks
docker ps --format '{{.Names}}\t{{.Ports}}'
```

## SQL Server setup

Emplyo uses your **existing** SQL Server instance — it does not create or manage
one. The development instance used while building this project was a container
named `mssql` (image `mcr.microsoft.com/mssql/server`) publishing `1433` with a
persistent volume.

1. Confirm the server is running and reachable on `localhost:1433`:

   ```bash
   docker ps --format '{{.Names}}\t{{.Ports}}'
   ```

2. The application connects using the connection string named
   **`DefaultConnection`**. For local development, store it in **User Secrets**
   (never in source control):

   ```bash
   cd src/Emplyo.Web
   dotnet user-secrets init
   dotnet user-secrets set "ConnectionStrings:DefaultConnection" \
     "Server=localhost,1433;Database=Emplyo;User Id=sa;Password=<your-password>;TrustServerCertificate=True;MultipleActiveResultSets=True;Encrypt=True"
   ```

   In deployment, set the environment variable instead (double underscore
   separates configuration sections):

   ```bash
   export ConnectionStrings__DefaultConnection="Server=...;Database=Emplyo;..."
   ```

3. The `Emplyo` database is created by **migrations** (see below); it is not
   created automatically at application startup. Only idempotent **role seeding**
   runs on startup.

**Required database permissions.** For development the `sa` account is
sufficient. In production, create a dedicated login with least privilege:

- `db_ddladmin` and `db_datareader` / `db_datawriter` on the `Emplyo` database
  (sufficient to run migrations and normal operations), **or**
- `db_owner` on `Emplyo` if migrations are applied by the same account.

Do not use `sa` in production. No credentials are stored in source control.

## Configuration

| Setting | Purpose | Default |
| --- | --- | --- |
| `ConnectionStrings:DefaultConnection` | SQL Server connection string | *(required)* |
| `Storage:Provider` | Document storage backend (`Local` is the only built-in provider; register a custom `IFileStorageService` for object storage) | `Local` |
| `Storage:DocumentsRoot` | Private document/upload root (outside web root) | `<content-root>/App_Data/documents` |
| `DataProtection:KeysDirectory` | Persistent Data Protection key ring location | `<content-root>/App_Data/DataProtection-Keys` |
| `App:PublicBaseUrl` | Absolute public HTTPS URL used in password-reset links (required in production when email is enabled) | *(empty)* |
| `Security:AuthRateLimitPerMinute` | Per-IP limit for login/reset POSTs | `30` |
| `Security:SecurityStampValidationMinutes` | How often existing sessions revalidate role/activation changes | `5` |
| `Security:KnownProxies` | Trusted reverse-proxy addresses for forwarded headers | loopback only |
| `Security:RequireMfaForPrivileged` | Redirect Administrators/HR Managers without enrolled MFA to setup | `false` |
| `Demo:Enabled` | Show one-click demo accounts on the login page (portfolio/demo deployments only) | `false` |
| `Demo:Password` | Server-side password used by the demo login buttons; must match the seeded demo password | *(empty)* |
| `AllowedHosts` | Host-header allow list enforced by ASP.NET Core | `localhost;127.0.0.1` (set production host names) |
| `Email:Enabled` | Enable SMTP delivery of notification email | `false` |
| `Email:Host` / `Port` / `UseSsl` / `UserName` / `Password` / `TimeoutSeconds` / `FromAddress` / `FromName` | MailKit SMTP configuration | — |
| `EmailOutbox:MaxAttempts` / `BatchSize` / `PollIntervalSeconds` / `BaseRetryDelaySeconds` / `ProcessingTimeoutMinutes` | Durable outbox retry and polling policy | `5` / `20` / `10` / `60` / `5` |
| `Announcements:Email:PollIntervalSeconds` / `BatchSize` | Scheduled announcement email queueing | `60` / `10` |
| `MalwareScanning:Enabled` / `Host` / `Port` / `TimeoutSeconds` | ClamAV `clamd` INSTREAM scanning; disabled by default | `false` / `localhost` / `3310` / `10` |
| `DataRetention:AuditLogRetentionDays` / `NotificationRetentionDays` | Windows used by the explicit `apply-retention` CLI task | `730` / `180` |
| `OpenTelemetry:ServiceName` / `OtlpEndpoint` | OTLP traces/metrics service name and collector endpoint; exporters are no-ops while empty | `Emplyo` / *(empty)* |
| `Serilog` | Structured logging configuration (console plus rolling files under `App_Data/logs`) | see `appsettings.json` |

At runtime, organization name, time zone, and work-day start are stored in the
`AppSettings` table (seeded with `Emplyo`, `UTC` and `09:00`) and edited from
**Settings** (Administrator only).

## Database migrations

Apply migrations with the built-in maintenance command (no web server is started):

```bash
# Ensure the dotnet-ef tool is available (one-time)
dotnet tool install --global dotnet-ef   # or: dotnet tool restore

# Apply migrations + ensure roles/reference settings
dotnet run --project src/Emplyo.Web -- migrate
```

Creating a new migration during development:

```bash
dotnet ef migrations add <Name> \
  --project src/Emplyo.Infrastructure \
  --startup-project src/Emplyo.Web \
  --output-dir Persistence/Migrations
```

> Migrations are **never** applied automatically during normal application
> startup. Existing databases are never dropped or recreated automatically.

## Administrator provisioning

There is **no public administrator registration** and **no hardcoded default
password**. Provision the first administrator explicitly:

```bash
cd src/Emplyo.Web
EMPLYO_ADMIN_EMAIL="admin@yourcompany.com" \
EMPLYO_ADMIN_PASSWORD="<strong-unique-password>" \
EMPLYO_ADMIN_NAME="IT Administrator" \
dotnet run --project src/Emplyo.Web -- seed-admin
```

- The command applies pending migrations, then creates the administrator.
- If a user with that email already exists, or any administrator already exists,
  provisioning is skipped to prevent duplicate privileged accounts.
- Credentials are read from environment variables by preference (arguments such
  as `--email`/`--password` are supported but visible in shell history).
- Passwords are never logged.

If email delivery is not configured (the default), password-reset emails are
suppressed; an administrator can reset a user's password from **User Management**.

## Development data

Fictional seed data for a 20-person company (departments, positions, employees,
leave types, holidays, sample attendance and leave requests, onboarding and
offboarding examples, announcements, and demo accounts) can be created with:

```bash
EMPLYO_DEV_PASSWORD="Emplyo!Dev2026" \
dotnet run --project src/Emplyo.Web -- seed-dev-data
```

`EMPLYO_DEV_PASSWORD` is required; there is no built-in default. The command
refuses to run without it.

Demo accounts created (development only — **never use in production**). Password:
`Emplyo!Dev2026`

| Email | Role |
| --- | --- |
| `admin@emplyo.local` | Administrator |
| `hr@emplyo.local` | HR Manager |
| `manager@emplyo.local` | Employee (manager of Engineering) |
| `employee@emplyo.local` | Employee |

The seed is idempotent and clearly fictional. A full inventory of the fictional
data and a **step-by-step presentation walkthrough** (useful for demonstrating the
project, e.g. for a training program) is in
[`docs/DEMO.md`](docs/DEMO.md).

For a public portfolio/demo deployment, set `Demo__Enabled=true` and
`Demo__Password` to the same password used for seeding. The login page then
shows the four accounts as one-click sign-in buttons; the password stays on the
server and is never rendered into the page. Leave demo mode disabled for any
deployment that contains real data.

## Running the application

```bash
# From the repository root
dotnet run --project src/Emplyo.Web
```

Then browse to the URL printed in the console (e.g. `http://localhost:5076`).
To choose a URL explicitly:

```bash
ASPNETCORE_URLS=http://localhost:5076 dotnet run --project src/Emplyo.Web
```

If SQL Server runs as a local Docker container (the documented setup), the
development host starts the existing `mssql` container automatically when the
configured local SQL Server port is closed:

```bash
dotnet run --project src/Emplyo.Web   # Development startup ensures the container if needed
./scripts/dev.sh                      # runs the same check before building
./scripts/dev.sh migrate              # ensure DB, then run a maintenance command
```

Set `EMPLYO_SKIP_DB_CHECK=1` when using a SQL Server outside Docker (for example,
a remote server or a manually managed local instance) to disable the helper.

Health checks:
- `GET /health/live` — process-only liveness (no dependency checks).
- `GET /health/ready` — readiness including SQL Server connectivity.
- `GET /health` — backwards-compatible alias for readiness.

Maintenance commands (`dotnet run --project src/Emplyo.Web -- <command>`):

| Command | Purpose |
| --- | --- |
| `migrate` | Apply EF Core migrations and ensure roles/baseline settings |
| `seed-admin` | Provision the first administrator |
| `seed-dev-data` | Insert fictional development data (Development only) |
| `accrue-leave --year <YYYY>` | Create missing per-employee leave balances for a year (optional first-year proration) |
| `rollover-leave --year <YYYY>` | Carry unused balances into the next year, capped by `MaxCarryOverDays` |
| `import-employees --file <path>` | Import employees from CSV with per-row reporting |
| `export-employee --employee-id <id> --out <path>` | Write a CSV data-subject export for one employee |
| `apply-retention` | Delete expired audit logs, notifications, and delivered outbox rows |

## Running tests

```bash
# Unit tests (business rules)
dotnet test tests/Emplyo.UnitTests

# Integration tests (real HTTP + real SQL Server)
dotnet test tests/Emplyo.IntegrationTests

# Browser smoke tests (real Chromium + real web server)
# First-time setup:
pwsh tests/Emplyo.E2ETests/bin/Debug/net10.0/playwright.ps1 install --with-deps chromium
dotnet test tests/Emplyo.E2ETests

# Everything
dotnet test
```

Integration tests use a dedicated database named **`Emplyo_Test`** derived from
`DefaultConnection` (override with `EMPLYO_TEST_CONNECTION`). They apply
migrations and seed their own data; they never touch the application database.
Browser tests use a separate **`Emplyo_E2E`** database and fixed test-only demo
credentials; they never touch the application database.

Coverage is collected with the existing Coverlet collector and enforced by
`scripts/coverage.sh`:

```bash
./scripts/coverage.sh
```

The gate requires at least 65% line and 73% branch coverage over application
code (generated EF migration snapshots/designers are excluded); override with
`EMPLYO_MIN_LINE_COVERAGE` / `EMPLYO_MIN_BRANCH_COVERAGE` when reviewing the
ratchet deliberately.

CI (`.github/workflows/ci.yml`) restores with lock files (`--locked-mode`),
verifies formatting, builds in Release with zero warnings, audits vulnerable
NuGet packages, runs unit/integration coverage + TRX logging, enforces the
coverage gate, runs the browser/axe suite, uploads test artifacts, and runs
CodeQL plus Trivy filesystem/image scans. Dependabot (`.github/dependabot.yml`)
keeps NuGet and GitHub Actions versions current. Run the audit locally with:

```bash
dotnet list Emplyo.sln package --vulnerable --include-transitive
```

## Roles and authorization

| Area | Administrator | HR Manager | Employee |
| --- | --- | --- | --- |
| Dashboards | Admin | HR | Personal |
| Employees (directory, create/edit) | ✔ | ✔ | own profile only |
| Departments / Positions | ✔ | ✔ | — |
| Attendance (all / corrections) | ✔ | ✔ | own only |
| Leave (all / approve / reject) | ✔ | ✔ | submit & own only |
| Onboarding / Offboarding | ✔ | ✔ | — |
| Announcements (manage) | ✔ | ✔ | view |
| Documents (manage) | ✔ | ✔ | own, non-confidential |
| Reports & CSV export | ✔ | ✔ | — |
| User management | ✔ | — | — |
| Audit logs | ✔ | — | — |
| Settings | ✔ | — | — |

Authorization is enforced **server-side** via policies and resource checks
(ownership, manager scope, confidentiality). Navigation visibility is never the
only control. See [`docs/SECURITY.md`](docs/SECURITY.md).

## Verification

See [`docs/DEVELOPMENT.md`](docs/DEVELOPMENT.md) for the full verification log.
Summary of the verified build/test state:

- `dotnet build` (Debug and Release) — **succeeded, 0 warnings, 0 errors**.
- `dotnet test tests/Emplyo.UnitTests` — **passed** (business-rule suite).
- `dotnet test tests/Emplyo.IntegrationTests` — **passed** (real SQL Server).
- `dotnet test tests/Emplyo.E2ETests` — **passed** (real Chromium).
- `./scripts/coverage.sh` — **passed** (thresholds live in the script; exact totals vary per run).
- `dotnet list Emplyo.sln package --vulnerable --include-transitive` — no vulnerable packages reported.
- Manual HTTP checks: login/logout, role-based access enforcement, employee
  creation, duplicate rejection, attendance clock in/out, leave submission and
  approval with balance deduction, cross-employee access denial, and CSV export.
- CI workflow builds and runs all suites against SQL Server and publishes
  coverage artifacts; CI is the source of truth for current test and coverage
  totals.

## Security notes

- ASP.NET Core Identity with a 12+ character password policy, lockout after 5
  failed attempts, generic failure messages, and secure cookies.
- Per-IP rate limiting on login, forgot-password, and reset-password POSTs.
- TOTP multi-factor authentication with recovery codes; privileged-role
  enforcement can be enabled with `Security:RequireMfaForPrivileged`.
- Password-reset links use a configured public HTTPS base URL, not the request
  Host header; reset emails are queued through the durable outbox and reset
  responses do not reveal whether an account exists.
- Global CSRF protection (auto-validated antiforgery token on unsafe verbs).
- Resource-based authorization for employee details/photos, leave, attendance,
  and document access.
- Strict security headers: CSP with same-origin scripts **and styles** (no
  `'unsafe-inline'`), nosniff, frame denial, referrer and permissions policy;
  sensitive pages are `no-store`.
- Uploads are stored outside the web root with server-generated filenames;
  content types are server-derived; every download is authorized; optional
  ClamAV scanning (`MalwareScanning:Enabled=true`) rejects infected files.
- Profile photos validated by extension and file signature; replaced uploads
  are deleted, and seeded demo photos are embedded resources served only
  through the authorized photo endpoint.
- CSV exports protect against spreadsheet formula injection.
- Audit logging excludes passwords and tokens.
- Role, activation, and employee-link changes invalidate sessions through the
  Identity security stamp (5-minute revalidation by default).
- The last active administrator cannot be removed or deactivated.
- Demo data seeding is refused outside Development.
- Demo account buttons are off by default; enabling them requires an explicit
  `Demo:Enabled` flag plus a server-side demo password.
- Secrets are kept in User Secrets / environment variables, never in source.
- HTTPS/HSTS enforced outside Development; forwarded headers are trusted only
  from configured proxies.

## Deployment

See [`docs/DEPLOYMENT.md`](docs/DEPLOYMENT.md). A multi-stage [`Dockerfile`](Dockerfile)
and an optional [`docker-compose.yml`](docker-compose.yml) are provided. The
compose file does **not** create or own SQL Server by default. The image runs as
a non-root user, exposes a Docker health check on `/health`, and keeps documents
and Data Protection keys in named volumes.

## Known limitations

- Email delivery is optional and disabled by default; password-reset and
  announcement emails stay queued in the outbox until SMTP is enabled and
  `App:PublicBaseUrl` is configured.
- MFA is available to every user and enforce-able for privileged roles, but
  enforcement defaults to off (`Security:RequireMfaForPrivileged=false`) so
  existing deployments must opt in.
- Only local filesystem document storage ships in the box (`Storage:Provider=Local`);
  object storage requires registering a custom `IFileStorageService`.
- Malware scanning is optional and disabled by default; enable ClamAV
  (`MalwareScanning:Enabled=true`) with a reachable `clamd` instance for active
  scanning.
- Authentication rate limiting uses the directly observed client IP; configure
  `Security:KnownProxies` (or edge rate limits) when behind a reverse proxy.
- CodeQL, Trivy, formatting checks, dependency auditing, and locked restores are
  configured in CI; hosted scan results require a GitHub-hosted run. See
  [`docs/security/SECURITY_AUDIT.md`](docs/security/SECURITY_AUDIT.md).
- Leave policy is configurable but does not encode any specific jurisdiction's
  employment law — review policies for your jurisdiction.
- Leave accrual, rollover, and data retention are explicit operator CLI tasks
  and are not scheduled automatically; run them from your scheduler/cron.
- Real-time notifications use SignalR with in-process backplane; scale-out needs
  a shared backplane.
- Audit logs are append-only through the application; there is no external WORM
  storage guarantee.
- Partial-day leave supports quarter, half, and three-quarter days, optionally
  scoped to a morning or afternoon session; it does not support arbitrary hourly
  leave durations.
- Data-subject exports and retention cleanup are operator CLI workflows; there is
  no self-service privacy portal.

## Further documentation

All documentation is indexed in [`docs/README.md`](docs/README.md).

- [`docs/DEVELOPMENT.md`](docs/DEVELOPMENT.md) — setup, commands, testing, verification log
- [`docs/ARCHITECTURE.md`](docs/ARCHITECTURE.md) — layers, boundaries, design decisions
- [`docs/PROJECT-STRUCTURE.md`](docs/PROJECT-STRUCTURE.md) — repository map and where new code belongs
- [`docs/DATABASE.md`](docs/DATABASE.md)
- [`docs/SECURITY.md`](docs/SECURITY.md)
- [`docs/security/SECURITY_AUDIT.md`](docs/security/SECURITY_AUDIT.md) — security audit report
- [`docs/DEPLOYMENT.md`](docs/DEPLOYMENT.md)
- [`docs/DESIGN.md`](docs/DESIGN.md) — UI/UX design system implemented by the web app
- [`docs/DEMO.md`](docs/DEMO.md) — fictional demo data and presentation walkthrough
