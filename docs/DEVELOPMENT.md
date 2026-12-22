# Development guide

## Environment

- Ubuntu Linux (developed on Ubuntu 26.04).
- .NET SDK 10 (`10.0.112` used during development).
- An existing Microsoft SQL Server reachable at `localhost:1433` (Docker) — Emplyo
  does not create or manage it.

## First-time setup

```bash
# 1. Restore and build
dotnet restore
dotnet build

# 2. Configure the connection string (User Secrets; never commit)
cd src/Emplyo.Web
dotnet user-secrets init
dotnet user-secrets set "ConnectionStrings:DefaultConnection" \
  "Server=localhost,1433;Database=Emplyo;User Id=sa;Password=<pw>;TrustServerCertificate=True;MultipleActiveResultSets=True;Encrypt=True"
cd ../..

# 3. Install EF Core CLI (if needed)
dotnet tool install --global dotnet-ef    # ensure ~/.dotnet/tools is on PATH

# 4. Apply migrations
dotnet run --project src/Emplyo.Web -- migrate

# 5. Provision the first administrator
EMPLYO_ADMIN_EMAIL="admin@yourcompany.com" EMPLYO_ADMIN_PASSWORD="<strong-pw>" \
  dotnet run --project src/Emplyo.Web -- seed-admin

# 6. (Optional) seed fictional development data
EMPLYO_DEV_PASSWORD="Emplyo!Dev2026" dotnet run --project src/Emplyo.Web -- seed-dev-data
# Demo accounts and a presentation walkthrough: see docs/DEMO.md

# 7. Run
./scripts/dev.sh    # starts the mssql container if needed, then runs the app
```

## Common commands

| Task | Command |
| --- | --- |
| Build | `dotnet build` |
| Run | `./scripts/dev.sh` (ensures the `mssql` container before building) or `dotnet run --project src/Emplyo.Web` (Development startup also ensures it when needed) |
| Apply migrations | `dotnet run --project src/Emplyo.Web -- migrate` |
| Add migration | `dotnet ef migrations add <Name> --project src/Emplyo.Infrastructure --startup-project src/Emplyo.Web --output-dir Persistence/Migrations` |
| Unit tests | `dotnet test tests/Emplyo.UnitTests` |
| Integration tests | `dotnet test tests/Emplyo.IntegrationTests` |
| Browser smoke tests | `dotnet test tests/Emplyo.E2ETests` |
| All tests | `dotnet test` |
| Install Playwright Chromium | `pwsh tests/Emplyo.E2ETests/bin/Debug/net10.0/playwright.ps1 install --with-deps chromium` |
| Unit coverage | `dotnet test tests/Emplyo.UnitTests --collect:"XPlat Code Coverage" --results-directory TestResults/unit` |
| Integration coverage | `dotnet test tests/Emplyo.IntegrationTests --collect:"XPlat Code Coverage" --results-directory TestResults/integration` |
| Coverage gate | `./scripts/coverage.sh` |
| Verify formatting | `dotnet format Emplyo.sln --verify-no-changes --no-restore` |
| Locked restore | `dotnet restore Emplyo.sln --locked-mode` (after adding/changing a package, run `dotnet restore --use-lock-file` and commit `packages.lock.json`) |
| Vulnerable dependencies | `dotnet list Emplyo.sln package --vulnerable --include-transitive` |
| Health checks | `curl http://localhost:5076/health/live`, `curl http://localhost:5076/health/ready` |
| Provision admin | `EMPLYO_ADMIN_EMAIL=... EMPLYO_ADMIN_PASSWORD=... dotnet run --project src/Emplyo.Web -- seed-admin` |
| Seed dev data | `EMPLYO_DEV_PASSWORD=... dotnet run --project src/Emplyo.Web -- seed-dev-data` |
| Accrue leave | `dotnet run --project src/Emplyo.Web -- accrue-leave --year 2026` |
| Roll over leave | `dotnet run --project src/Emplyo.Web -- rollover-leave --year 2026` |
| Import employees | `dotnet run --project src/Emplyo.Web -- import-employees --file employees.csv` |
| Employee data export | `dotnet run --project src/Emplyo.Web -- export-employee --employee-id 3 --out employee-3.csv` |
| Apply data retention | `dotnet run --project src/Emplyo.Web -- apply-retention` |

`scripts/dev.sh` is a thin wrapper: it starts the SQL Server container if it is
stopped, waits until the engine is ready to accept logins, and then executes
`dotnet run --project src/Emplyo.Web -- "$@"`. Any arguments are forwarded, so
`./scripts/dev.sh migrate` runs a maintenance command. In Development, the
application itself runs the same `scripts/dev.sh --ensure-db` helper at startup
when its configured local SQL Server port is closed, so a plain
`dotnet run --project src/Emplyo.Web` also starts an existing `mssql` container.
Override the container name or port with `EMPLYO_SQL_CONTAINER` /
`EMPLYO_SQL_PORT`, or set `EMPLYO_SKIP_DB_CHECK=1` when your SQL Server is not
managed by Docker or is remote. The VS Code launch configuration runs the helper
automatically before starting the debugger.

## Maintenance commands

`dotnet run --project src/Emplyo.Web -- <command>` supports:

- `migrate` — apply migrations, ensure roles and baseline settings.
- `seed-admin` — provision the first administrator (idempotent, guarded).
- `seed-dev-data` — insert fictional development data (idempotent).
- `accrue-leave --year <YYYY>` — create missing per-employee leave balances for
  the year; respects `DefaultAnnualEntitlement`, `ProrateFirstYear`, and skips
  zero-entitlement types.
- `rollover-leave --year <YYYY>` — carry unused days from the source year into
  the next year, capped by each leave type's `MaxCarryOverDays`; idempotent.
- `import-employees --file <path>` — import employees from CSV with a
  `EmployeeNumber,FirstName,LastName,WorkEmail,Department,Position,EmploymentType,HireDate,Status`
  header; skips existing employees and reports failed rows (exit code `2` when
  any row fails).
- `export-employee --employee-id <id> --out <path>` — write a CSV data-subject
  export of one employee's stored records.
- `apply-retention` — delete audit logs, notifications, and delivered outbox
  messages older than the configured `DataRetention` windows.
- `help` — show command help.

Commands exit with a non-zero status when required credentials, options, or
seed passwords are missing, so deployment or automation jobs fail visibly
instead of silently. Leave accrual/rollover, imports, exports, and retention are
never run automatically at startup — schedule them externally when desired.

## Testing approach

- **Unit tests** (`Emplyo.UnitTests`) cover domain logic (`WorkingDayCalculator`,
  `EmploymentStatusPolicy`), Application services using a real relational
  harness (per-test SQLite in-memory connections via `TestDb.Create`) with
  lightweight fakes for cross-cutting interfaces, and security-sensitive helpers
  such as CSV escaping, file storage, and malware-scanning response parsing.
  Announcement visibility/scheduling and announcement email queueing, leave
  balance/accrual/rollover/partial-day rules, holiday rules, leave preview and
  cross-year working-day calculation, attendance time-zone handling and
  concurrency conflicts, document validation/cleanup, notification ownership and
  realtime fan-out, user-administration consistency, reporting aggregates,
  paging boundaries, transaction retry/concurrency helper, data export/retention,
  employee CSV import, exception mapping/middleware, and UI formatting helpers
  all have focused tests.
- **Integration tests** (`Emplyo.IntegrationTests`) boot the real application with
  `WebApplicationFactory<Program>` against a dedicated **`Emplyo_Test`** SQL Server
  database (derived from `DefaultConnection` via `SqlConnectionStringBuilder`,
  overridable with `EMPLYO_TEST_CONNECTION`). They exercise real HTTP, real
  Identity, real EF Core, and real SQL Server constraints. They are isolated and
  repeatable and never touch the application database. They also verify resource-based
  authorization, announcement audience enforcement, confidential-document
  download rules, CSRF rejection, account lockout, safe error redirects, security
  headers, photo and document authorization, password-reset host-header handling
  and enumeration resistance, authentication rate limiting, session invalidation
  after role changes, production-safe demo seeding, CSV export safety, role-scoped
  global search, leave preview validation, TOTP enrollment/login/recovery-code/
  disable flows, health endpoints, and role-scoped page rendering/management pages.
- **Browser smoke tests** (`Emplyo.E2ETests`) launch the real application on
  Kestrel and drive Chromium through Playwright. The fixture migrates and seeds a
  dedicated **`Emplyo_E2E`** database derived from the configured test connection,
  then covers login, personal navigation, access-denied behavior, CSV download,
  settings access, leave submission/preview/cancellation with the custom
  confirmation dialog, empty-state and WebP illustrations, keyboard navigation
  and role scoping of global search, mobile navigation focus handling, the login
  password toggle/Caps Lock hint, and automated axe-core **WCAG 2.1 AA** scans of
  key pages (login, dashboards, leave creation, employee directory). Install the
  Chromium browser once with the command in the table above.
- **Coverage** uses `coverlet.collector` and emits Cobertura reports;
  `scripts/coverage.sh` merges the unit and integration reports and enforces the
  ratchet (defaults: **65% lines**, **73% branches**; override with
  `EMPLYO_MIN_LINE_COVERAGE` / `EMPLYO_MIN_BRANCH_COVERAGE`). Generated EF
  migration files/snapshots under `/Migrations/` and `*.Designer.cs` are excluded
  from the gate because they are generated schema history, not application logic.
  Coverage is a diagnostic, not a guarantee of correctness.
- **Dependency security** is checked with the .NET SDK's built-in vulnerable-package
  audit; the CI job fails if a vulnerable NuGet package is reported. NuGet restore
  is locked with committed `packages.lock.json` files per project.
- **CI** (`.github/workflows/ci.yml`) runs on GitHub-hosted runners with
  SHA-pinned actions: locked restore, `dotnet format --verify-no-changes`,
  Release build (zero warnings), vulnerable-package audit, unit and integration
  tests with coverage + TRX loggers, the coverage gate, Playwright
  install + browser/axe tests against a SQL Server service container, artifact
  upload (`*.trx`, Cobertura XML), CodeQL analysis, and Trivy filesystem/image
  scans. `.github/dependabot.yml` tracks NuGet and GitHub Actions updates. The
  pipeline is reproducible from the repository without local secrets.

## Verification log

Verification performed during development (Ubuntu, .NET 10.0.112, SQL Server 2025
container on `localhost:1433`). Exact test counts and coverage percentages change
as tests are added, so they are intentionally not hardcoded here; the test output
and CI job are the source of truth.

| Check | Result |
| --- | --- |
| `dotnet build` | Succeeded — 0 warnings, 0 errors |
| `dotnet build -c Release` | Succeeded — 0 warnings, 0 errors |
| `dotnet format Emplyo.sln --verify-no-changes --no-restore` | Passed |
| `dotnet restore Emplyo.sln --locked-mode` | Passed |
| `dotnet test tests/Emplyo.UnitTests` | Succeeded (SQLite in-memory harness) |
| `dotnet test tests/Emplyo.IntegrationTests` | Succeeded (SQL Server `Emplyo_Test`) |
| `dotnet test tests/Emplyo.E2ETests` | Succeeded (including axe WCAG 2.1 AA scans) |
| Coverage gate (unit + integration, union) | Passed (65% line / 73% branch thresholds; migrations excluded) |
| `dotnet list Emplyo.sln package --vulnerable --include-transitive` | No vulnerable packages reported |
| Migrations (`InitialCreate` + `RoadmapFeatures`) applied to SQL Server | Succeeded (integration/browser fixtures) |
| `seed-dev-data` | Departments, positions, employees, leave types, holidays, attendance, announcements, demo users |
| App startup + `GET /health`, `/health/live`, `/health/ready` | `200` |
| Anonymous access to `/Employees` | Redirect to `/Account/Login` |
| Administrator login + all admin pages | `200` |
| HR manager restrictions (`/Users`, `/Settings`, `/Audit`) | Denied |
| Employee restrictions (`/Employees`, `/Reports`) | Denied |
| Employee personal pages (`/`, `/Attendance/My`, `/Leave/My`, `/Documents/My`, `/Announcements`) | `200` |
| Employee→manager leave cross-access | Denied (AccessDenied) |
| Leave submit → HR approve → balance deduction | 3 days approved; `Used` increased by 3 |
| Employee creation + duplicate rejection | Created once; duplicate rejected |
| Attendance clock in / clock out | JSON success; duplicate/invalid rejected |
| CSV export (employee directory, headcount) | `200 text/csv`, formula-injection-safe |

## Notes for contributors

- Keep the Domain layer free of EF Core / ASP.NET Core references.
- Add new business rules in Application services and cover them with unit tests.
- Do not add automatic migrations or destructive database operations to startup.
- Do not add inline `style="..."` attributes or inline `<script>` blocks: the
  strict CSP allows only same-origin scripts/stylesheets (`style-src 'self'`);
  use utility classes in `emplyo.css`.
- Run `dotnet format Emplyo.sln --no-restore`, `dotnet build`, and all three test
  suites before considering a change complete. When a NuGet package changes,
  refresh lock files with `dotnet restore --use-lock-file`.
- Static illustrations are committed as PNG fallbacks alongside `.webp` variants;
  when replacing one, regenerate its `.webp` copy (for example with `ffmpeg -y -i
  <file>.png -c:v libwebp -quality 82 -compression_level 6 <file>.webp`), keep
  intrinsic `width`/`height` attributes, and never modify `assets/`.
