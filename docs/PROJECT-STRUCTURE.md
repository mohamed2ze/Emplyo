# Project structure

This is the reference for how the repository is organized: what each directory
owns, where new code belongs, which files are generated, and the naming
conventions to follow. For the reasoning behind the layering, see
[ARCHITECTURE.md](ARCHITECTURE.md); for build/test commands, see
[DEVELOPMENT.md](DEVELOPMENT.md).

## Repository layout

```
Emplyo/
├── Emplyo.sln                     # Solution: 4 production projects + 3 test projects
├── Directory.Build.props          # Shared MSBuild settings, incl. RestorePackagesWithLockFile
├── src/
│   ├── Emplyo.Domain/              # Entities, enums, value objects, exceptions — pure C#
│   ├── Emplyo.Application/        # Use cases: DTOs, service interfaces, services
│   ├── Emplyo.Infrastructure/     # EF Core DbContext, Identity, migrations, integrations
│   └── Emplyo.Web/                # MVC controllers, Razor views, composition root
├── tests/
│   ├── Emplyo.UnitTests/           # Business-rule tests (SQLite in-memory + fakes)
│   ├── Emplyo.IntegrationTests/    # Real HTTP + real SQL Server tests
│   └── Emplyo.E2ETests/            # Real Chromium browser + axe accessibility tests
├── docs/                           # All project documentation (see docs/README.md)
├── assets/                         # Branding source assets (README banner, icon source)
├── scripts/
│   ├── dev.sh                      # SQL Server container helper + run wrapper
│   ├── coverage.sh                 # Unit + integration coverage run and gate
│   └── coverage_gate.py            # Cobertura merge + 65% line / 73% branch ratchet
├── .github/
│   ├── workflows/ci.yml            # Locked restore, format, build, tests, CodeQL, Trivy
│   └── dependabot.yml              # NuGet + GitHub Actions updates
├── .vscode/                        # Workspace-shared VS Code launch/build tasks
├── Dockerfile                      # Multi-stage container image (hardened, non-root)
└── docker-compose.yml              # Optional web-container deployment
```

Dependency direction (never reversed):

```
Emplyo.Web ──▶ Emplyo.Infrastructure ──▶ Emplyo.Application ──▶ Emplyo.Domain
```

## Production projects

### `src/Emplyo.Domain`

Pure C# — no EF Core, no ASP.NET Core references.

| Folder | Contents |
| --- | --- |
| `Entities/` | One file per entity (`Employee`, `LeaveRequest`, …) |
| `Enums/` | All enumerations (`Enums.cs`) |
| `ValueObjects/` | `WorkingDayCalculator`, `EmploymentStatusPolicy` |
| `Authorization/` | `AppRoles` — canonical role names shared across layers |
| `Exceptions/` | `DomainException` hierarchy (`BusinessRule`, `Conflict`, `NotFound`, `Forbidden`) |

### `src/Emplyo.Application`

One folder per business module, named after the module in PascalCase
(`Employees`, `LeaveManagement`, `Organization`, `Attendance`, `Lifecycle`,
`Announcements`, `Documents`, `Notifications`, `Reporting`, `Dashboard`,
`Auditing`, `Users`).

Each module folder contains:

- `<Module>Dtos.cs` — the module's DTOs **and its service interface**
  (e.g. `ILeaveService` lives in `LeaveDtos.cs`).
- `<Module>Service.cs` — the implementation (or more than one, e.g.
  `LeaveTypeAndHolidayServices.cs`).

Shared cross-cutting abstractions live in `Common/`:

- `Common/Interfaces/` — `IApplicationDbContext`, `ICurrentUserService`,
  `IIdentityService`, `IAuditService`, `INotificationService`,
  `IFileStorageService`, `IAppSettingsService`, `IAppEmailSender`,
  `IDateTimeProvider`, plus infrastructure abstractions in
  `IInfrastructureServices.cs` (`ITransactionRunner`, `IMalwareScanner`,
  `IEmailQueue`, `IRealtimeNotifier`). Additional module interfaces include
  `ILeaveAdministrationService`, `IEmployeeImportService`,
  `IDataRetentionService`, and `IDataExportService`.
- `Common/Models/` — `PagedResult`, `AuditEntry`
- `Common/DatabaseErrors.cs` — provider-agnostic unique-constraint detection
  (SQL Server error numbers + SQLite constraint codes/messages).

`DependencyInjection.cs` registers every module service and the background
`AnnouncementEmailProcessor` — a new service must be added there.

### `src/Emplyo.Infrastructure`

| Folder | Contents |
| --- | --- |
| `Persistence/` | `AppDbContext`, `DatabaseInitializer` (role seeding, admin/dev-data commands) |
| `Persistence/Migrations/` | **Generated** EF Core migrations (committed intentionally) |
| `Identity/` | `ApplicationUser` |
| `Services/` | Implementations of Application abstractions: `FileStorageService` (Local provider), `IdentityService`, `AuditService`, `AppSettingsService`, `SystemClock`, `MailKitEmailSender`, `EmailOutboxService` + `EmailOutboxProcessor` (durable retry outbox), `EfTransactionRunner` (transaction + retry execution strategy), `ClamAvMalwareScanner` (optional ClamAV INSTREAM) |

It is the only project referencing `Microsoft.EntityFrameworkCore.SqlServer`
(plus MailKit for SMTP).

### `src/Emplyo.Web`

The composition root and presentation layer.

| Folder | Contents |
| --- | --- |
| `Controllers/` | One controller per feature area (thin; delegate to Application services); `SearchController` exposes the authenticated, role-scoped `GET /Search?q=` JSON endpoint used by the global search dialog |
| `Views/` | `Views/<Controller>/<Action>.cshtml` + `Views/Shared/` partials/layouts |
| `ViewModels/` | Strongly typed form/view models for complex pages (entities are never bound directly) |
| `Services/` | HTTP-specific services: `CurrentUserService`, `EmployeePhotoService`, `TimeZoneProvider`, `Csv`, `Ui` (status badges, enum labels, `ProgressClass`, and `HumanizeIdentifier`/`HumanizeAction`/`HumanizeKey`/`HumanizeMetadata` audit formatting), `ImageUploads`, `CliCommands`, `DemoAccountCatalog`, `ApplicationUserClaimsPrincipalFactory`, `SignalRRealtimeNotifier` |
| `Authorization/` | `Roles` (re-exporting `AppRoles`) and `Policies` constants (including `RequireMfa`) |
| `Security/` | Security-headers middleware (strict CSP, nosniff, framing, cache/referrer policy) and `MfaEnforcementMiddleware` (opt-in privileged MFA enforcement) |
| `Filters/` | `DomainExceptionFilter` (domain exceptions/concurrency conflicts → 409/404/403/400 responses) |
| `HealthChecks/` | `DatabaseHealthCheck` (`/health/ready` and `/health`) |
| `Hubs/` | `NotificationHub` (`/hubs/notifications`, authenticated SignalR hub) |
| `Views/Account/` | Login, forgot/reset password, `LoginWithTwoFactor`, `TwoFactorSetup`, `RecoveryCodes` |
| `Views/Employees/` | CRUD views plus `Import.cshtml` for CSV employee import |
| `wwwroot/` | `css/emplyo.css` (design-system components and responsive rules, no inline styles), `js/emplyo.js` (toasts, sidebar, confirm dialog, dirty guard, validation wiring, charts, clock, password toggle, partial-day leave preview, notifications + realtime SignalR client, global search, focusable table wraps), `js/two-factor.js`, `img/`, `lib/` (Bootstrap, jQuery, Chart.js, Inter, vendored SignalR) |

Entry points:

- `Program.cs` — composition root; builds the app, wires Identity, policies,
  filters, Serilog/OpenTelemetry, Data Protection, health checks, SignalR, rate
  limiting, and the request pipeline.
- `Services/CliCommands.cs` — maintenance commands (`migrate`, `seed-admin`,
  `seed-dev-data`, `accrue-leave`, `rollover-leave`, `import-employees`,
  `export-employee`, `apply-retention`) run via
  `dotnet run --project src/Emplyo.Web -- <command>`.

## Tests

| Project | Scope | Layout |
| --- | --- | --- |
| `Emplyo.UnitTests` | Domain + Application business rules and infrastructure helpers using per-test SQLite in-memory connections | One file per area (`LeaveServiceTests`, …) + `TestSupport/` (`TestDb` SQLite harness, fakes) |
| `Emplyo.IntegrationTests` | Real HTTP, real Identity, real SQL Server, database constraints, search scoping, leave preview, MFA enrollment/login/recovery/disable, management page coverage, health endpoints | `EmplyoWebAppFactory` (boots the app against `Emplyo_Test` derived via `SqlConnectionStringBuilder`) + `TestInfrastructure` helpers + test classes |
| `Emplyo.E2ETests` | Real Chromium browser through Playwright against the running app | `EmplyoE2EFixture` (starts Kestrel, migrates/seeds `Emplyo_E2E`) + workflow tests, `AccessibilityTests.cs` (axe-core WCAG 2.1 AA via vendored `Assets/axe.min.js`), confirm dialog, global search, mobile sidebar, login toggle checks |

Integration tests use a dedicated **`Emplyo_Test`** database derived from
`DefaultConnection` (override with `EMPLYO_TEST_CONNECTION`). The database is
migrated and seeded but **never reset**, so tests must tolerate data left by
previous runs. Browser tests use a separate **`Emplyo_E2E`** database with fixed
test-only credentials.

## Where new code belongs

To add a feature (e.g. a new business module):

1. Entity (if needed) → `src/Emplyo.Domain/Entities/<Name>.cs`
2. Migration → `dotnet ef migrations add <Name> --project src/Emplyo.Infrastructure --startup-project src/Emplyo.Web --output-dir Persistence/Migrations`
3. DTOs + service interface + service → `src/Emplyo.Application/<Module>/`
4. DI registration → `src/Emplyo.Application/DependencyInjection.cs`
5. Controller + views → `src/Emplyo.Web/Controllers/`, `src/Emplyo.Web/Views/<Controller>/`
6. Unit tests → `tests/Emplyo.UnitTests/<Module>ServiceTests.cs`
7. Integration tests → `tests/Emplyo.IntegrationTests/`
8. Browser-level flows → `tests/Emplyo.E2ETests/`

Rules to respect: no business logic in controllers or views; the Domain layer
stays free of framework references; no automatic or destructive database
operations at startup. See [ARCHITECTURE.md](ARCHITECTURE.md).

## Assets and static files

- `assets/` — high-resolution **branding sources** (README banner, 1254×1254
  icon source). Not part of the build.
- `src/Emplyo.Web/wwwroot/img/` — optimized runtime copies of the branding
  (e.g. 512×512 icon). Used by the application. `wwwroot/img/illustrations/`
  holds the transparent vector-style login, error, and empty-state illustrations.
  Static images ship as PNG fallbacks plus `.webp` partners served through
  `<picture>`; regenerate a WebP copy with
  `ffmpeg -y -i image.png -c:v libwebp -quality 82 -compression_level 6 image.webp`
  (no build step is required, and the source files in `assets/` are kept as-is).
- `src/Emplyo.Web/Resources/EmployeePhotos/` — downscaled seeded demo employee
  photos embedded as assembly resources. They are not in `wwwroot` and are served
  only through the authorized `/Employees/Photo/{id}` action.
- `src/Emplyo.Web/wwwroot/lib/` — **vendored, intentionally committed**
  frontend libraries (Bootstrap, Bootstrap Icons, jQuery + validation, Chart.js,
  self-hosted Inter font). Never edit by hand; update by replacing the vendored
  copy deliberately.
- `src/Emplyo.Web/wwwroot/css/emplyo.css` — the hand-written design system
  implementing the tokens defined in [DESIGN.md](DESIGN.md).

## Generated and never-edited files

| Path | Generated by | Committed? |
| --- | --- | --- |
| `src/Emplyo.Infrastructure/Persistence/Migrations/*` | `dotnet-ef` | Yes — schema history |
| `packages.lock.json` (one per project) | `dotnet restore --use-lock-file` | Yes — locked restore |
| `tests/Emplyo.E2ETests/Assets/axe.min.js` | Vendored axe-core | Yes — self-hosted accessibility scans |
| `src/Emplyo.Web/wwwroot/lib/*` | Vendored upstream releases | Yes — self-hosting by design |
| `src/*/bin/`, `src/*/obj/` | Build | No (ignored) |
| `src/Emplyo.Web/App_Data/` | Runtime (uploads, logs, Data Protection keys) | No (ignored) |

## Naming conventions

- Application modules: PascalCase folder, `<Module>Dtos.cs` + `<Module>Service.cs`;
  DTOs end in `Dto` (`EmployeeDetailDto`), list items in `ListItemDto`, forms in
  `FormDto`, query inputs in `Filter`.
- Controllers: one per feature area, pluralized where grammatical
  (`EmployeesController`, `LeaveController` — uncountable nouns stay singular).
- Views: match the controller name and action exactly.
- Tests: `<Subject>Tests.cs`; integration test classes describe workflows.
- Canonical role constants live in `src/Emplyo.Domain/Authorization/AppRoles.cs`;
  `src/Emplyo.Web/Authorization/Roles.cs` re-exports them for policies and views,
  and `Policies.cs` holds policy names — never hardcode role strings elsewhere.
