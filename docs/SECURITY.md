# Security

This document describes the technical controls implemented in Emplyo. It is not a
claim of legal compliance; organizational and legal review is still required.

## Authentication

- **ASP.NET Core Identity** with cookie authentication.
- Password policy: minimum 12 characters with upper, lower, digit and symbol.
- **Lockout** after 5 failed attempts for 15 minutes.
- Unique email per account.
- Login, logout, forgot-password, reset-password, change-password, and an
  access-denied page are implemented.
- **Multi-factor authentication**: every user can enroll a TOTP authenticator
  app (`/Account/TwoFactorSetup`) with a generated secret/otpauth URI, confirm
  enrollment with a code, and receive 10 one-time recovery codes. Sign-in then
  requires the authenticator or a recovery code. Privileged-role enforcement is
  opt-in via `Security:RequireMfaForPrivileged` (default `false`): when enabled,
  Administrators and HR Managers who have not enrolled are redirected to setup.
- Password reset responses are **neutral** (do not reveal whether an email
  exists); reset tokens are never logged. Invalid, expired, and unknown-account
  reset submissions return the same generic message.
- Failed sign-in responses are identical for unknown, invalid-password, and
  locked-out accounts, so the lockout state cannot be used for account
  enumeration.
- **Authentication rate limiting**: login, forgot-password, and reset-password
  POSTs are limited per client IP (`Security:AuthRateLimitPerMinute`, default
  30 per minute). Account lockout (5 failures / 15 minutes) remains the
  per-account control.
- Password reset links are built from the configured `App:PublicBaseUrl`
  (required in non-development environments when email is enabled) instead of the
  request `Host` header, preventing reset-link host-header poisoning. Links
  require HTTPS outside Development. When email is enabled, reset emails are
  queued in the durable outbox and delivered asynchronously with retries; when
  disabled they are suppressed.
- Account activation/deactivation is controlled by administrators; deactivated
  accounts are locked out, and role/activation/employee-link changes invalidate
  existing sessions through the Identity security stamp. Stamps are revalidated
  every 5 minutes by default (`Security:SecurityStampValidationMinutes`).
- The **first administrator** is provisioned explicitly via CLI using environment
  variables; there is no public administrator registration and no default password
  in source. The application refuses to remove or deactivate the last active
  administrator account.
- Development demo data (`seed-dev-data`) is refused outside the Development
  environment unless `EMPLYO_ALLOW_DEV_SEED=true` is explicitly set.
- **Demo account buttons are opt-in.** When `Demo:Enabled=true` and a non-empty
  `Demo:Password` are configured for a fictional portfolio deployment, the login
  page lists four demo accounts and accepts one-click sign-in. The password stays
  server-side, the POST is antiforgery-protected and rate-limited, and the feature
  is hidden by default. Never enable it on a deployment containing real data.

## Session and transport

- Auth cookie: `HttpOnly`, `SameSite=Lax`, `Secure` outside Development, 8-hour
  sliding expiration. The antiforgery cookie uses the same transport protections.
- HTTPS redirection and HSTS (1 year, include subdomains) enabled outside
  Development.
- `AllowedHosts` defaults to `localhost;127.0.0.1`; production deployments must
  list their real host name(s). Forwarded headers are honored only from
  loopback/configured `Security:KnownProxies`.
- **CSRF**: `AutoValidateAntiforgeryTokenAttribute` is applied globally to unsafe
  HTTP methods; all forms emit and validate antiforgery tokens.
- **Security headers**: strict `Content-Security-Policy` (`default-src 'self'`,
  `script-src 'self'`, `style-src 'self'` — no inline scripts or style
  attributes, `connect-src 'self'`, `object-src 'none'`, `frame-ancestors
  'none'`, `base-uri 'self'`, `form-action 'self'`), `X-Content-Type-Options:
  nosniff`, `X-Frame-Options: DENY`, `Referrer-Policy`, `Permissions-Policy`,
  `Cross-Origin-Opener-Policy`, `Cross-Origin-Resource-Policy`, and
  `X-Permitted-Cross-Domain-Policies: none`.
- Sensitive responses (`/Account/*`, document downloads, and authenticated
  pages) are sent with `Cache-Control: no-cache, no-store` and `Pragma: no-cache`; authentication and password
  reset pages use `Referrer-Policy: no-referrer` to avoid leaking reset tokens.
- Request-body limits: Kestrel 16 MB, multipart forms 12 MB, and individual form
  values 1 MB.

## Authorization

Authorization is enforced server-side. Navigation visibility is never the only
control.

- **Policies**: `RequireAdministrator`, `RequireHrManager`, `RequireHrOrAdmin`,
  `RequireAuthenticated`, `RequireMfa` (Administrator/HR Manager plus an
  MFA-authenticated session claim).
- **Resource-based checks** for:
  - Employee details and profile photos — staff, the employee themselves, or
    their direct manager only.
  - Leave details — staff or the owning employee only.
  - Leave approve/reject — HR/Admin only, and **self-approval is forbidden**.
  - Attendance corrections — HR/Admin only.
  - Document download — staff or owner; confidential documents are staff-only.
- **IDOR protection**: client-supplied IDs are always re-authorized; role, status,
  and approval values are never accepted from the client.
- Sensitive fields (compensation) are hidden from non-privileged views and nulled
  before rendering.

## Input validation and errors

- Data annotations on view models/DTOs plus server-side business-rule validation.
- Database constraints (uniqueness, foreign keys, required fields) as a final line
  of defence.
- Domain exceptions map to friendly responses; stack traces and internal details
  are never shown to ordinary users.
- Structured logging; sensitive values such as passwords and tokens are never logged.

## Documents

- Allowed extensions are allow-listed; size limited to 10 MB. The served content
  type is derived from the validated extension, not from client-supplied MIME
  data.
- Profile photos are limited to 4 MB and validated by extension **and file
  signature** (JPEG/PNG/WebP); HTML or other content disguised as an image is
  rejected.
- Server-generated GUID filenames; client filenames are never trusted. Path
  traversal is prevented by normalizing and confining paths to the storage root.
- Files are stored **outside** the public web root (`App_Data/documents` by
  default) behind the swappable `IFileStorageService` (`Storage:Provider=Local`
  is the built-in provider; unsupported provider names fail fast at startup).
- Seeded demo profile photos are embedded assembly resources served only through
  the authorized `/Employees/Photo/{id}` action; they are not public static files.
  Replacing a profile photo deletes the previously uploaded file.
- Every download is authorized; no predictable public URLs. Confidential
  documents are staff-only.
- Failed persistence/upload operations clean up the already-stored file. Document
  deletion removes the stored file after database commit.
- **Malware scanning**: optional ClamAV `clamd` INSTREAM scanning
  (`MalwareScanning:Enabled=true`, `Host`, `Port`, `TimeoutSeconds`). When
  enabled, files failing the scan or the scanner availability check are rejected
  and not stored. Disabled by default; enable it with a reachable `clamd`
  service for active scanning. No content disarm/reconstruction is performed.

## Audit logging

- Important operations (employee changes, status changes, leave decisions,
  attendance corrections, document changes, user/role changes, settings changes)
  are recorded with actor, action, target, outcome, timestamp, and limited
  metadata.
- Passwords, tokens, and secrets are never recorded.
- Audit logs are restricted to Administrators and are not editable/deletable
  through the application.

## Secrets and configuration

- Connection strings and credentials live in **User Secrets** (development) or
  environment variables (deployment), never in source control.
- The `.gitignore` excludes secrets, `App_Data`, uploads, and build output.

## Privacy

- Only information needed for defined business purposes is collected.
- Least privilege is applied via roles and resource checks.
- Password reset tokens appear only in one-time reset links and are protected by
  `Referrer-Policy: no-referrer` and `Cache-Control: no-cache, no-store`; other sensitive
  data is not placed in URLs.
- No third-party data transmission occurs; email is optional and configurable
  and only sent to the configured SMTP server.
- No GPS/biometric monitoring is implemented.
- **Retention and data-subject export**: `apply-retention` deletes expired audit
  logs, notifications, and delivered outbox messages per configured windows;
  `export-employee --employee-id <id> --out <file>` produces an operator-driven
  CSV export of one employee's stored data for access requests. Both run only
  via the explicit maintenance CLI.
- **GDPR note**: Emplyo provides technical controls (access control, audit,
  confidentiality, retention tooling, export tooling) that can support GDPR
  obligations, but lawful bases, data-subject rights processes, and records of
  processing require organizational and legal review. This software does not by
  itself constitute legal compliance.

## Known limitations and residual risks

These are documented rather than claimed as solved:

- MFA is opt-in for users and enforcement for privileged roles defaults to off
  (`Security:RequireMfaForPrivileged=false`); enable it once all privileged
  accounts can enroll.
- Malware scanning is optional and disabled by default; when enabled it depends
  on a reachable ClamAV `clamd` service and uses its signature database. No
  content disarm/reconstruction is performed.
- Role revocation is immediate for new requests after the security stamp changes,
  but an already-issued cookie is revalidated at most every 5 minutes
  (configurable).
- Authentication rate limiting is partitioned by the directly observed client IP.
  Behind a reverse proxy, configure forwarded headers/trusted proxies or apply
  limits at the proxy; otherwise clients may share a partition.
- The CSP restricts scripts and styles to same-origin (`'self'`); any new feature
  must use same-origin assets or stylesheet classes rather than inline code/styles.
- CodeQL and Trivy scans are configured in CI but results depend on a
  GitHub-hosted run; see [security/SECURITY_AUDIT.md](security/SECURITY_AUDIT.md).
- TLS termination, SMTP TLS, database transport encryption, database least
  privilege, backups, and secret rotation remain deployment responsibilities.
  See [DEPLOYMENT.md](DEPLOYMENT.md).
