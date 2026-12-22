using System.Net;
using System.Threading.RateLimiting;
using Emplyo.Application;
using Emplyo.Application.Announcements;
using Emplyo.Application.Auditing;
using Emplyo.Application.Common.Interfaces;
using Emplyo.Infrastructure;
using Emplyo.Infrastructure.Identity;
using Emplyo.Infrastructure.Persistence;
using Emplyo.Web.Authorization;
using Emplyo.Web.Filters;
using Emplyo.Web.HealthChecks;
using Emplyo.Web.Hubs;
using Emplyo.Web.Security;
using Emplyo.Web.Services;
using Microsoft.AspNetCore.Antiforgery;
using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.DataProtection;
using Microsoft.AspNetCore.Http.Features;
using Microsoft.AspNetCore.HttpOverrides;
using Microsoft.AspNetCore.Identity;
using Microsoft.AspNetCore.Mvc;
using Microsoft.AspNetCore.RateLimiting;
using OpenTelemetry;
using OpenTelemetry.Metrics;
using OpenTelemetry.Resources;
using OpenTelemetry.Trace;
using Serilog;

var builder = WebApplication.CreateBuilder(args);

// Serilog bootstrap: console + optional rolling file, replaced by the host logger
// below so startup logs are captured too.
Log.Logger = new LoggerConfiguration()
    .ReadFrom.Configuration(builder.Configuration.GetSection("Serilog"))
    .Enrich.FromLogContext()
    .WriteTo.Console()
    .CreateBootstrapLogger();

builder.Host.UseSerilog((context, services, configuration) => configuration
    .ReadFrom.Configuration(context.Configuration.GetSection("Serilog"))
    .Enrich.FromLogContext()
    .WriteTo.Console()
    .WriteTo.File(
        Path.Combine(context.HostingEnvironment.ContentRootPath, "App_Data", "logs", "emplyo-.log"),
        rollingInterval: RollingInterval.Day,
        retainedFileCountLimit: 14,
        shared: true)
    .ReadFrom.Services(services));

// Resolve document storage against the content root so it is independent of the
// process working directory and always outside the public web root.
var configuredStorageRoot = builder.Configuration["Storage:DocumentsRoot"];
builder.Configuration["Storage:DocumentsRoot"] = string.IsNullOrWhiteSpace(configuredStorageRoot)
    ? Path.Combine(builder.Environment.ContentRootPath, "App_Data", "documents")
    : (Path.IsPathRooted(configuredStorageRoot)
        ? configuredStorageRoot
        : Path.Combine(builder.Environment.ContentRootPath, configuredStorageRoot));

builder.Services.AddInfrastructureServices(builder.Configuration);
builder.Services.AddApplicationServices();
builder.Services.AddSignalR();
builder.Services.AddScoped<IRealtimeNotifier, SignalRRealtimeNotifier>();

builder.Services.AddRateLimiter(options =>
{
    options.RejectionStatusCode = StatusCodes.Status429TooManyRequests;
    options.AddPolicy("auth", httpContext =>
    {
        var permitLimit = httpContext.RequestServices.GetRequiredService<IConfiguration>()
            .GetValue("Security:AuthRateLimitPerMinute", 30);

        return RateLimitPartition.GetFixedWindowLimiter(
            httpContext.Connection.RemoteIpAddress?.ToString() ?? "unknown",
            _ => new FixedWindowRateLimiterOptions
            {
                PermitLimit = Math.Max(1, permitLimit),
                Window = TimeSpan.FromMinutes(1),
                QueueLimit = 0,
                AutoReplenishment = true
            });
    });
});

builder.Services.AddOptions<SecurityStampValidatorOptions>()
    .Configure<IConfiguration>((options, configuration) =>
    {
        var minutes = configuration.GetValue("Security:SecurityStampValidationMinutes", 5);
        options.ValidationInterval = TimeSpan.FromMinutes(Math.Max(0, minutes));
    });

builder.Services.Configure<ForwardedHeadersOptions>(options =>
{
    options.ForwardedHeaders = ForwardedHeaders.XForwardedFor | ForwardedHeaders.XForwardedProto;
    foreach (var proxy in builder.Configuration.GetSection("Security:KnownProxies").Get<string[]>() ?? Array.Empty<string>())
    {
        if (IPAddress.TryParse(proxy, out var address))
            options.KnownProxies.Add(address);
    }
});

builder.Services.Configure<FormOptions>(options =>
{
    options.MultipartBodyLengthLimit = 12 * 1024 * 1024;
    options.ValueLengthLimit = 1024 * 1024;
    options.ValueCountLimit = 1024;
});

builder.WebHost.ConfigureKestrel(options =>
    options.Limits.MaxRequestBodySize = 16 * 1024 * 1024);

builder.Services.AddHsts(options =>
{
    options.MaxAge = TimeSpan.FromDays(365);
    options.IncludeSubDomains = true;
});

builder.Services.AddAntiforgery(options =>
{
    options.Cookie.Name = "Emplyo.Antiforgery";
    options.Cookie.HttpOnly = true;
    options.Cookie.SameSite = SameSiteMode.Lax;
    options.Cookie.SecurePolicy = builder.Environment.IsDevelopment()
        ? CookieSecurePolicy.SameAsRequest
        : CookieSecurePolicy.Always;
});

builder.Services.AddIdentity<ApplicationUser, IdentityRole>(options =>
    {
        options.Password.RequiredLength = 12;
        options.Password.RequireDigit = true;
        options.Password.RequireUppercase = true;
        options.Password.RequireLowercase = true;
        options.Password.RequireNonAlphanumeric = true;
        options.Password.RequiredUniqueChars = 4;
        options.User.RequireUniqueEmail = true;
        options.Lockout.MaxFailedAccessAttempts = 5;
        options.Lockout.DefaultLockoutTimeSpan = TimeSpan.FromMinutes(15);
        options.Lockout.AllowedForNewUsers = true;
        options.SignIn.RequireConfirmedAccount = false;
        // Two-factor authentication (TOTP authenticator apps) is available to every
        // user; privileged roles are required to use it via the policy below.
        options.Tokens.AuthenticatorTokenProvider = TokenOptions.DefaultAuthenticatorProvider;
    })
    .AddEntityFrameworkStores<AppDbContext>()
    .AddClaimsPrincipalFactory<ApplicationUserClaimsPrincipalFactory>()
    .AddDefaultTokenProviders();

builder.Services.ConfigureApplicationCookie(options =>
{
    options.LoginPath = "/Account/Login";
    options.LogoutPath = "/Account/Logout";
    options.AccessDeniedPath = "/Account/AccessDenied";
    options.Cookie.Name = "Emplyo.Auth";
    options.Cookie.HttpOnly = true;
    options.Cookie.SameSite = SameSiteMode.Lax;
    options.Cookie.SecurePolicy = builder.Environment.IsDevelopment()
        ? CookieSecurePolicy.SameAsRequest
        : CookieSecurePolicy.Always;
    options.ExpireTimeSpan = TimeSpan.FromHours(8);
    options.SlidingExpiration = true;
});

builder.Services.AddAuthorization(options =>
{
    options.AddPolicy(Policies.Administrator, p => p.RequireRole(Roles.Administrator));
    options.AddPolicy(Policies.HrManager, p => p.RequireRole(Roles.HrManager));
    options.AddPolicy(Policies.HrOrAdmin, p => p.RequireRole(Roles.HrManager, Roles.Administrator));
    options.AddPolicy(Policies.Authenticated, p => p.RequireAuthenticatedUser());
    // Privileged pages require an MFA-authenticated session. The claim is only
    // issued by Identity after a successful two-factor sign-in.
    options.AddPolicy(Policies.RequireMfa, p =>
    {
        p.RequireRole(Roles.Administrator, Roles.HrManager);
        p.RequireClaim(Policies.MfaClaimType, "mfa");
    });
});

builder.Services.AddControllersWithViews(options =>
{
    options.Filters.Add<DomainExceptionFilter>();
    options.Filters.Add(new AutoValidateAntiforgeryTokenAttribute());
});

builder.Services.AddHttpContextAccessor();
builder.Services.AddScoped<ICurrentUserService, CurrentUserService>();
builder.Services.AddScoped<EmployeePhotoService>();
builder.Services.AddSingleton<TimeZoneProvider>();

// Split health checks: /health/live is process-only, /health/ready also proves the
// database is reachable. Load balancers should use /health/live so a database blip
// does not cause a restart storm.
builder.Services.AddHealthChecks()
    .AddCheck<DatabaseHealthCheck>("database", tags: new[] { "ready" });

// OpenTelemetry: traces and metrics ship to the configured OTLP endpoint. With no
// endpoint configured (the default) the exporters are effectively no-ops.
var otelEndpoint = builder.Configuration["OpenTelemetry:OtlpEndpoint"];
builder.Services.AddOpenTelemetry()
    .ConfigureResource(resource => resource.AddService(
        serviceName: builder.Configuration["OpenTelemetry:ServiceName"] ?? "Emplyo",
        serviceVersion: typeof(Program).Assembly.GetName().Version?.ToString()))
    .WithTracing(tracing =>
    {
        tracing
            .AddAspNetCoreInstrumentation(options =>
            {
                options.Filter = httpContext =>
                    !httpContext.Request.Path.StartsWithSegments("/health")
                    && !httpContext.Request.Path.StartsWithSegments("/static");
                options.RecordException = true;
            })
            .AddHttpClientInstrumentation()
            .AddSqlClientInstrumentation();
        if (!string.IsNullOrWhiteSpace(otelEndpoint))
            tracing.AddOtlpExporter();
    })
    .WithMetrics(metrics =>
    {
        metrics
            .AddAspNetCoreInstrumentation()
            .AddRuntimeInstrumentation()
            .AddHttpClientInstrumentation();
        if (!string.IsNullOrWhiteSpace(otelEndpoint))
            metrics.AddOtlpExporter();
    });

// Data Protection: keys are persisted under App_Data (or the configured directory)
// so cookies and antiforgery tokens survive redeploys. The Docker image mounts this
// path as a volume.
var dataProtectionKeysPath = builder.Configuration["DataProtection:KeysDirectory"];
if (string.IsNullOrWhiteSpace(dataProtectionKeysPath))
    dataProtectionKeysPath = Path.Combine(builder.Environment.ContentRootPath, "App_Data", "DataProtection-Keys");
if (!Path.IsPathRooted(dataProtectionKeysPath))
    dataProtectionKeysPath = Path.Combine(builder.Environment.ContentRootPath, dataProtectionKeysPath);
builder.Services.AddDataProtection()
    .PersistKeysToFileSystem(new DirectoryInfo(dataProtectionKeysPath))
    .SetApplicationName("Emplyo");

// Announcement notification emails: a background processor queues newly published
// announcements into the durable email outbox. Disabled automatically when email
// is off.
var announcementEmailOptions = new AnnouncementEmailProcessorOptions();
builder.Configuration.GetSection("Announcements:Email").Bind(announcementEmailOptions);
builder.Services.AddSingleton(announcementEmailOptions);
builder.Services.AddHostedService<AnnouncementEmailProcessor>();

var app = builder.Build();

// In Development, make `dotnet run` start an existing local SQL Server container
// when needed, matching the scripts/dev.sh convenience wrapper.
await DevelopmentSqlServerBootstrapper.EnsureStartedAsync(app);

// Non-web maintenance commands (migrations, administrator provisioning, dev seed).
var cliExitCode = await CliCommands.TryRunAsync(app, args);
if (cliExitCode.HasValue)
{
    Environment.ExitCode = cliExitCode.Value;
    return;
}

if (!app.Environment.IsDevelopment()
    && app.Configuration.GetValue<bool>("Email:Enabled")
    && string.IsNullOrWhiteSpace(app.Configuration["App:PublicBaseUrl"]))
{
    app.Logger.LogWarning(
        "Email is enabled but App:PublicBaseUrl is not configured. " +
        "Password reset links will not be sent until an absolute HTTPS base URL is configured.");
}

var allowedHosts = app.Configuration["AllowedHosts"];
if (!app.Environment.IsDevelopment()
    && (string.IsNullOrWhiteSpace(allowedHosts)
        || allowedHosts.Split(';', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries)
            .Any(host => host == "*")))
{
    app.Logger.LogWarning(
        "AllowedHosts permits requests for any host. Restrict it to the real production host name(s).");
}

if (app.Configuration.GetValue<bool>("Demo:Enabled") &&
    string.IsNullOrWhiteSpace(app.Configuration["Demo:Password"]))
{
    app.Logger.LogWarning(
        "Demo:Enabled is true but Demo:Password is not configured. Demo account buttons will be hidden.");
}

// Controlled initialization: idempotent role seeding is safe on every start.
using (var scope = app.Services.CreateScope())
{
    var initializer = scope.ServiceProvider.GetRequiredService<DatabaseInitializer>();
    try
    {
        await initializer.EnsureRolesAsync();
    }
    catch (Exception ex)
    {
        app.Logger.LogError(ex, "Database was unreachable during startup role initialization.");
    }
}

if (!app.Environment.IsDevelopment())
{
    app.UseExceptionHandler("/Home/Error");
}
else
{
    app.UseDeveloperExceptionPage();
}

app.UseForwardedHeaders();

if (!app.Environment.IsDevelopment())
{
    app.UseHsts();
    app.UseHttpsRedirection();
}

app.UseStatusCodePagesWithReExecute("/Home/StatusCode", "?code={0}");
app.UseStaticFiles();
app.UseSecurityHeaders();
app.UseRouting();
app.UseRateLimiter();
app.UseAuthentication();
app.UseAuthorization();
app.UseMfaEnforcement();

app.MapControllerRoute(
    name: "default",
    pattern: "{controller=Home}/{action=Index}/{id?}");
app.MapHub<NotificationHub>("/hubs/notifications");

// Liveness is process-only (no dependency checks): suitable for container restart
// policies. Readiness additionally proves SQL Server connectivity.
app.MapHealthChecks("/health/live", new Microsoft.AspNetCore.Diagnostics.HealthChecks.HealthCheckOptions
{
    Predicate = _ => false
});
app.MapHealthChecks("/health/ready", new Microsoft.AspNetCore.Diagnostics.HealthChecks.HealthCheckOptions
{
    Predicate = check => check.Tags.Contains("ready")
});
// Backwards-compatible alias: full readiness (database included).
app.MapHealthChecks("/health");

await app.RunAsync();

public partial class Program { }
