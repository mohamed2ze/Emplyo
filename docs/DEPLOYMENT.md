# Deployment

## Overview

Emplyo is a standard ASP.NET Core application. It can run:

- **Directly on a Linux host** (recommended for your Ubuntu environment), or
- **In a container** using the provided `Dockerfile` / `docker-compose.yml`.

In both cases it connects to an existing Microsoft SQL Server instance. Emplyo
does **not** provision or own SQL Server.

## Configuration for production

Provide configuration through environment variables (do not commit secrets):

```bash
export ASPNETCORE_ENVIRONMENT=Production
export ConnectionStrings__DefaultConnection="Server=<host>,1433;Database=Emplyo;User Id=<user>;Password=<pw>;Encrypt=True;TrustServerCertificate=False;MultipleActiveResultSets=True"
export AllowedHosts="emplyo.yourcompany.com"
export App__PublicBaseUrl="https://emplyo.yourcompany.com"
export Storage__Provider="Local"
export Storage__DocumentsRoot="/var/lib/emplyo/documents"
export DataProtection__KeysDirectory="/var/lib/emplyo/dp-keys"
export Email__Enabled="true"
export Email__Host="smtp.yourcompany.com"
export Email__Port="587"
export Email__UseSsl="true"
export Email__UserName="<user>"
export Email__Password="<pw>"
export Email__FromAddress="no-reply@yourcompany.com"
export Email__FromName="Emplyo"

# Optional hardening / integrations
export Security__RequireMfaForPrivileged="true"
export MalwareScanning__Enabled="true"
export MalwareScanning__Host="clamav"
export MalwareScanning__Port="3310"
export OpenTelemetry__OtlpEndpoint="http://otel-collector:4317"
export DataRetention__AuditLogRetentionDays="730"
export DataRetention__NotificationRetentionDays="180"
```

`Storage:Provider` selects the document storage implementation. Only `Local`
(filesystem, configured via `Storage:DocumentsRoot`) ships in the box; any other
value fails fast at startup instructing adopters to register a custom
`IFileStorageService`. `DataProtection:KeysDirectory` defaults to
`<content-root>/App_Data/DataProtection-Keys`; point it at durable storage so
cookies/antiforgery tokens survive redeploys.

`App__PublicBaseUrl` is required when email is enabled: password-reset links are
built from it rather than from the request `Host` header. It must be an absolute
HTTPS URL (optionally with a path prefix) and must match `AllowedHosts`.

Email is delivered through MailKit behind a durable database outbox
(`EmailOutboxMessages`): password-reset and announcement emails are queued in
the same transaction as the business change and delivered by a background
processor with retry/backoff (`EmailOutbox:MaxAttempts`, `BatchSize`,
`PollIntervalSeconds`, `BaseRetryDelaySeconds`, `ProcessingTimeoutMinutes`).
When `Email:Enabled=false` the processor is a successful no-op. Announcement
emails are queued once per published/due announcement
(`Announcements:Email:PollIntervalSeconds`, `BatchSize`).

Malware scanning is opt-in via `MalwareScanning:Enabled=true`; it connects to a
ClamAV `clamd` TCP endpoint (`Host`/`Port`/`TimeoutSeconds`) over INSTREAM and
rejects uploads that fail or cannot be scanned. Leave it disabled only if upload
scanning is handled elsewhere.

`Security:RequireMfaForPrivileged=true` forces Administrators and HR Managers
without enrolled TOTP MFA to `/Account/TwoFactorSetup` before using the rest of
the app. The default is `false`; enroll privileged accounts first, then enable.

Structured logging uses Serilog (console plus rolling files under
`App_Data/logs/emplyo-.log`, 14 files retained). OpenTelemetry tracing/metrics
use OTLP exporters only when `OpenTelemetry:OtlpEndpoint` is set; otherwise the
exporters are no-ops.

`TrustServerCertificate=False` requires a SQL Server certificate trusted by the
host. Use `TrustServerCertificate=True` only for local/self-signed development
instances; it disables certificate validation on the database connection.

Set the application's organization settings (name, time zone, work-day start)
from the **Settings** page after the administrator has signed in.

### Reverse proxy and client IPs

The application honors `X-Forwarded-For` / `X-Forwarded-Proto` only from trusted
proxies. Loopback proxies are trusted by default. If the proxy connects from
another address (for example a Docker bridge gateway), add it explicitly:

```bash
export Security__KnownProxies__0="172.18.0.1"
```

Without this, forwarded headers are ignored (safe default), but HTTPS redirects
and per-IP authentication rate limiting may not behave as intended behind the
proxy. Configure the proxy to overwrite forwarding headers rather than append
untrusted client values.

Authentication rate limiting defaults to 30 requests per minute per client IP for
login, forgot-password, and reset-password. Tune it with
`Security__AuthRateLimitPerMinute`. Account lockout is independent and remains
enabled.

## Database preparation

```bash
# Apply migrations (idempotent)
dotnet run --project src/Emplyo.Web -- migrate

# Provision the first administrator
EMPLYO_ADMIN_EMAIL="admin@yourcompany.com" EMPLYO_ADMIN_PASSWORD="<strong-pw>" \
  dotnet run --project src/Emplyo.Web -- seed-admin

# Housekeeping (explicit, never automatic at startup)
dotnet run --project src/Emplyo.Web -- accrue-leave --year 2026
dotnet run --project src/Emplyo.Web -- rollover-leave --year 2026
dotnet run --project src/Emplyo.Web -- import-employees --file employees.csv
dotnet run --project src/Emplyo.Web -- export-employee --employee-id 3 --out employee-3.csv
dotnet run --project src/Emplyo.Web -- apply-retention
```

`seed-dev-data` is refused unless `ASPNETCORE_ENVIRONMENT=Development`. Do not
set `EMPLYO_ALLOW_DEV_SEED=true` on a deployment that contains real data.
Leave accrual/rollover, CSV import/export, and retention are explicit operator
tasks; schedule them externally (cron/systemd timer/orchestrator job) when
needed. `apply-retention` respects `DataRetention:AuditLogRetentionDays` and
`DataRetention:NotificationRetentionDays` (minimum effective window 30 days) and
never deletes pending outbox messages.

### Portfolio demo deployment (fictional data only)

A public portfolio instance can run in `Production` mode with the fictional
dataset and one-click demo accounts. This data profile is intentionally not for
real users; never enable it on a deployment that contains real data.

```bash
export EMPLYO_DB_PASSWORD='<sql-password>'
export EMPLYO_DEMO_PASSWORD='<demo-account-password>'
export EMPLYO_DEMO_ENABLED=true
export EMPLYO_ALLOWED_HOSTS='demo.example.com'
export EMPLYO_PUBLIC_BASE_URL='https://demo.example.com'

docker compose build
docker compose run --rm --entrypoint dotnet emplyo-web Emplyo.Web.dll migrate
docker compose run --rm \
  -e EMPLYO_ALLOW_DEV_SEED=true \
  -e EMPLYO_DEV_PASSWORD="$EMPLYO_DEMO_PASSWORD" \
  --entrypoint dotnet emplyo-web Emplyo.Web.dll seed-dev-data
docker compose up -d
```

`Demo:Password` (passed by compose as `Demo__Password` from
`EMPLYO_DEMO_PASSWORD`) must match the password used for `seed-dev-data`.
The login page lists the four demo accounts as one-click buttons; the password
is never sent to the browser. Demo mode is hidden unless both `Demo:Enabled=true`
and a non-empty `Demo:Password` are configured. Set `EMPLYO_DEMO_ENABLED=false`
(or omit it) for any deployment with real data.

`seed-dev-data` still requires the explicit `EMPLYO_ALLOW_DEV_SEED=true` opt-in
outside Development. Pass it only to the one-off seed command, not to the web
service.

Recommended production database permissions (least privilege): a dedicated login
with `db_ddladmin` + `db_datareader` + `db_datawriter` on the `Emplyo` database
(use `db_owner` only if the same account applies migrations). Do not use `sa`.

## Running natively (systemd example)

```ini
# /etc/systemd/system/emplyo.service
[Unit]
Description=Emplyo employee management
After=network.target

[Service]
WorkingDirectory=/opt/emplyo
ExecStart=/usr/bin/dotnet /opt/emplyo/Emplyo.Web.dll
Restart=always
RestartSec=5
EnvironmentFile=/etc/emplyo/emplyo.env
User=emplyo

[Install]
WantedBy=multi-user.target
```

Publish the app first:

```bash
dotnet publish src/Emplyo.Web -c Release -o /opt/emplyo
```

Place a reverse proxy (nginx/Caddy) in front and terminate TLS there.

## Running with Docker

The provided compose file runs only the web container and reaches SQL Server via
`host.docker.internal`:

```bash
EMPLYO_DB_PASSWORD='<pw>' EMPLYO_ALLOWED_HOSTS='emplyo.example.com' \
  EMPLYO_PUBLIC_BASE_URL='https://emplyo.example.com' docker compose up --build
```

The compose defaults allow only `localhost;127.0.0.1`. Set
`EMPLYO_ALLOWED_HOSTS` whenever clients use another host name or IP.

The application listens on `http://localhost:8080` in the container. The compose
file intentionally does **not** define SQL Server, to avoid conflicting with your
existing instance. An isolated SQL Server service is included as a commented
block for environments that truly need one.

The image is hardened by default:

- It runs as the unprivileged `app` user (UID `1654`), not root.
- The compose service drops all Linux capabilities and sets
  `no-new-privileges`.
- A Docker `HEALTHCHECK` polls `GET /health`; `docker compose ps` reports the
  container as `healthy` or `unhealthy`. `/health/live` (process-only) and
  `/health/ready` (database included) are also available for orchestrator probes.
- Uploaded documents and Data Protection keys are kept in the named volumes
  `emplyo_documents` and `emplyo_dp_keys`. Without them, documents are lost and
  all sessions are invalidated whenever the container is recreated. The image
  sets `DataProtection__KeysDirectory=/home/app/.aspnet/DataProtection-Keys` to
  match the volume path.

### Maintenance commands

Migrations and provisioning run as one-off containers built from the same image:

```bash
# Apply migrations
docker compose run --rm --entrypoint dotnet emplyo-web Emplyo.Web.dll migrate

# Provision the first administrator
docker compose run --rm --entrypoint dotnet \
  -e EMPLYO_ADMIN_EMAIL="admin@yourcompany.com" \
  -e EMPLYO_ADMIN_PASSWORD="<strong-pw>" \
  emplyo-web Emplyo.Web.dll seed-admin

# Housekeeping
docker compose run --rm --entrypoint dotnet emplyo-web Emplyo.Web.dll accrue-leave --year 2026
docker compose run --rm --entrypoint dotnet emplyo-web Emplyo.Web.dll rollover-leave --year 2026
docker compose run --rm --entrypoint dotnet emplyo-web Emplyo.Web.dll apply-retention
```

Build the image directly if preferred:

```bash
docker build -t emplyo-web:latest .
docker run --rm -p 8080:8080 \
  -e ConnectionStrings__DefaultConnection="Server=host.docker.internal,1433;Database=Emplyo;User Id=<user>;Password=<pw>;TrustServerCertificate=True" \
  -e Storage__DocumentsRoot=/var/lib/emplyo/documents \
  -v emplyo_documents:/var/lib/emplyo/documents \
  -v emplyo_dp_keys:/home/app/.aspnet/DataProtection-Keys \
  --add-host host.docker.internal:host-gateway \
  emplyo-web:latest
```

If you bind-mount a host directory instead of using the named volume for
`Storage__DocumentsRoot`, make sure it is writable by UID `1654` (for example
`chown -R 1654:1654 /path/on/host`).

Secrets are passed as environment variables and are therefore visible to anyone
who can run `docker inspect`; restrict Docker access accordingly or supply them
through your orchestrator's secret mechanism.

## Health checks and monitoring

- Liveness: `GET /health/live` (process-only, no dependency checks). Use this
  for container restart policies so a database outage does not cause a restart
  storm.
- Readiness: `GET /health/ready` (includes SQL Server connectivity). Use this
  for load-balancer/orchestrator traffic routing. `GET /health` remains an alias
  for readiness and is what the Docker image's `HEALTHCHECK` polls.
- Structured logs (Serilog console + rolling files in `App_Data/logs`); sensitive
  values are not logged. Optional OpenTelemetry traces/metrics over OTLP when
  `OpenTelemetry:OtlpEndpoint` is configured.
- Background processors (`EmailOutboxProcessor`, `AnnouncementEmailProcessor`)
  run in-process; logs report delivery/summary failures without crashing the app.

## Hardening checklist

- [ ] `ASPNETCORE_ENVIRONMENT=Production` (enables HTTPS redirection + HSTS).
- [ ] TLS terminated at the proxy or the host.
- [ ] `AllowedHosts` restricted to the real host name(s).
- [ ] `App__PublicBaseUrl` set to the public HTTPS URL when email is enabled.
- [ ] Trusted proxies configured if the reverse proxy is not on loopback.
- [ ] Dedicated least-privilege database login (no `sa`).
- [ ] Secrets provided via environment variables or a secret manager.
- [ ] Persistent volume for `Storage__DocumentsRoot`, backed up with the database.
- [ ] Persistent volume for Data Protection keys (`DataProtection__KeysDirectory`,
      `/home/app/.aspnet/DataProtection-Keys` in the image), otherwise redeploys
      log out users.
- [ ] Malware scanning enabled (`MalwareScanning__Enabled=true`) with a reachable
      ClamAV `clamd` service.
- [ ] Privileged accounts enrolled in TOTP MFA, then
      `Security__RequireMfaForPrivileged=true` (after verifying enrollment).
- [ ] SMTP configured and `Email__Enabled=true`; verify outbox delivery.
- [ ] Regular SQL Server backups.
- [ ] Schedule `accrue-leave`, `rollover-leave`, and `apply-retention` (and data
      export for access requests) externally if required.
- [ ] First administrator provisioned; default/demo accounts not used.
- [ ] Organization time zone configured in Settings.
- [ ] OpenTelemetry collector configured if centralized observability is required.

## Upgrades

1. Back up the database and document store.
2. Deploy the new build.
3. Run `dotnet run --project src/Emplyo.Web -- migrate`.
4. Restart the service.

Migrations are forward-only and applied explicitly; they are never run
automatically at startup.
