using Emplyo.Application.Announcements;
using Emplyo.Application.Auditing;
using Emplyo.Application.Common.Interfaces;
using Emplyo.Application.Employees;
using Emplyo.Application.LeaveManagement;
using Emplyo.Infrastructure.Persistence;
using Microsoft.EntityFrameworkCore;

namespace Emplyo.Web.Services;

/// <summary>
/// Non-web maintenance commands executed via the .NET CLI, e.g.
/// <c>dotnet run --project src/Emplyo.Web -- migrate</c>.
/// These are the only supported ways to create/migrate the database, provision the
/// first administrator, seed development data, run leave housekeeping (accrual and
/// rollover), import employees from CSV, or apply data retention. Ordinary startup
/// never does these.
/// </summary>
public static class CliCommands
{
    public static async Task<int?> TryRunAsync(WebApplication app, string[] args)
    {
        if (args.Length == 0) return null;

        var command = args[0].TrimStart('-').ToLowerInvariant();
        return command switch
        {
            "migrate" => await MigrateAsync(app),
            "seed-admin" or "create-admin" => await SeedAdminAsync(app, args),
            "seed-dev-data" => await SeedDevDataAsync(app, args),
            "accrue-leave" => await AccrueLeaveAsync(app, args),
            "rollover-leave" => await RolloverLeaveAsync(app, args),
            "import-employees" => await ImportEmployeesAsync(app, args),
            "export-employee" => await ExportEmployeeAsync(app, args),
            "apply-retention" => await ApplyRetentionAsync(app),
            "help" => PrintHelp(),
            _ => null
        };
    }

    private static async Task<int> MigrateAsync(WebApplication app)
    {
        using var scope = app.Services.CreateScope();
        var db = scope.ServiceProvider.GetRequiredService<AppDbContext>();
        var initializer = scope.ServiceProvider.GetRequiredService<DatabaseInitializer>();

        Console.WriteLine("Applying EF Core migrations to the configured database...");
        await db.Database.MigrateAsync();
        await initializer.EnsureRolesAsync();
        await initializer.EnsureDefaultSettingsAsync();
        Console.WriteLine("Migrations applied and baseline settings ensured.");
        return 0;
    }

    private static async Task<int> AccrueLeaveAsync(WebApplication app, string[] args)
    {
        var year = GetOption(args, "--year");
        if (!int.TryParse(year, out var parsed) || parsed < 2000 || parsed > 2100)
        {
            var clockYear = DateTime.UtcNow.Year;
            Console.Error.WriteLine($"Provide a calendar year between 2000 and 2100 via --year (for example --year {clockYear}).");
            return 1;
        }

        using var scope = app.Services.CreateScope();
        if (await EnsureMigratedAsync(scope)) return 1;
        var leave = scope.ServiceProvider.GetRequiredService<ILeaveAdministrationService>();
        var result = await leave.AccrueAsync(parsed);
        foreach (var message in result.Messages) Console.WriteLine(message);
        Console.WriteLine($"Accrual complete: {result.CreatedBalances} new balance row(s) across {result.ProcessedEmployees} employee(s).");
        return 0;
    }

    private static async Task<int> RolloverLeaveAsync(WebApplication app, string[] args)
    {
        var year = GetOption(args, "--year");
        if (!int.TryParse(year, out var parsed) || parsed < 2000 || parsed > 2099)
        {
            Console.Error.WriteLine($"Provide the source calendar year via --year (for example --year {DateTime.UtcNow.Year - 1}). Unused days carry into the following year.");
            return 1;
        }

        using var scope = app.Services.CreateScope();
        if (await EnsureMigratedAsync(scope)) return 1;
        var leave = scope.ServiceProvider.GetRequiredService<ILeaveAdministrationService>();
        var result = await leave.RolloverAsync(parsed);
        foreach (var message in result.Messages) Console.WriteLine(message);
        Console.WriteLine($"Rollover complete: {result.CarriedDays:0.##} day(s) carried; {result.ProcessedBalances} balance(s) updated; {result.ExpiredBalances} expired.");
        return 0;
    }

    private static async Task<int> ImportEmployeesAsync(WebApplication app, string[] args)
    {
        var path = GetOption(args, "--file");
        if (string.IsNullOrWhiteSpace(path) || !File.Exists(path))
        {
            Console.Error.WriteLine("Provide an existing CSV file via --file <path>. Expected header: EmployeeNumber,FirstName,LastName,WorkEmail,Department,Position,EmploymentType,HireDate,Status");
            return 1;
        }

        using var scope = app.Services.CreateScope();
        if (await EnsureMigratedAsync(scope)) return 1;
        var importer = scope.ServiceProvider.GetRequiredService<IEmployeeImportService>();
        var csv = await File.ReadAllTextAsync(path);
        var result = await importer.ImportAsync(csv);

        foreach (var row in result.Rows)
        {
            if (!string.IsNullOrEmpty(row.Error))
                Console.WriteLine($"Line {row.Line} ({row.EmployeeNumber}): {row.Error}");
        }
        Console.WriteLine($"Import complete: {result.Created} created, {result.SkippedExisting} skipped (already exist), {result.Failed} failed.");
        return result.Failed > 0 ? 2 : 0;
    }

    private static async Task<int> ExportEmployeeAsync(WebApplication app, string[] args)
    {
        var id = GetOption(args, "--employee-id");
        var output = GetOption(args, "--out");
        if (!int.TryParse(id, out var employeeId) || string.IsNullOrWhiteSpace(output))
        {
            Console.Error.WriteLine("Provide --employee-id <id> and --out <output-file> for the data-subject export.");
            return 1;
        }

        using var scope = app.Services.CreateScope();
        var exporter = scope.ServiceProvider.GetRequiredService<IDataExportService>();
        var result = await exporter.ExportEmployeeAsync(employeeId);
        await File.WriteAllBytesAsync(output, result.Content);
        Console.WriteLine($"Export written to {output} ({result.FileName}).");
        return 0;
    }

    private static async Task<int> ApplyRetentionAsync(WebApplication app)
    {
        Console.WriteLine("Applying data retention (audit logs, notifications, delivered outbox messages)...");
        using var scope = app.Services.CreateScope();
        if (await EnsureMigratedAsync(scope)) return 1;
        var retention = scope.ServiceProvider.GetRequiredService<IDataRetentionService>();
        var result = await retention.ApplyAsync();
        foreach (var message in result.Messages) Console.WriteLine(message);
        return 0;
    }

    /// <summary>Applies pending migrations before housekeeping runs. Returns nonzero on failure.</summary>
    private static async Task<bool> EnsureMigratedAsync(IServiceScope scope)
    {
        var db = scope.ServiceProvider.GetRequiredService<AppDbContext>();
        if ((await db.Database.GetPendingMigrationsAsync()).Any())
        {
            Console.WriteLine("Applying pending migrations first...");
            await db.Database.MigrateAsync();
        }
        return false;
    }

    private static async Task<int> SeedAdminAsync(WebApplication app, string[] args)
    {
        var email = GetOption(args, "--email") ?? Environment.GetEnvironmentVariable("EMPLYO_ADMIN_EMAIL");
        var password = GetOption(args, "--password") ?? Environment.GetEnvironmentVariable("EMPLYO_ADMIN_PASSWORD");
        var name = GetOption(args, "--name") ?? Environment.GetEnvironmentVariable("EMPLYO_ADMIN_NAME") ?? "Administrator";

        if (string.IsNullOrWhiteSpace(email) || string.IsNullOrWhiteSpace(password))
        {
            Console.Error.WriteLine(
                "Administrator email and password are required. Provide them via environment variables " +
                "EMPLYO_ADMIN_EMAIL and EMPLYO_ADMIN_PASSWORD (recommended) or --email/--password (not recommended: visible in shell history).");
            return 1;
        }

        using var scope = app.Services.CreateScope();
        var db = scope.ServiceProvider.GetRequiredService<AppDbContext>();
        var initializer = scope.ServiceProvider.GetRequiredService<DatabaseInitializer>();

        if ((await db.Database.GetPendingMigrationsAsync()).Any())
        {
            Console.WriteLine("Applying pending migrations before provisioning the administrator...");
            await db.Database.MigrateAsync();
        }

        await initializer.EnsureRolesAsync();
        await initializer.EnsureDefaultSettingsAsync();

        var (_, message) = await initializer.EnsureAdministratorAsync(email, password, name);
        Console.WriteLine(message);
        return message.StartsWith("Failed", StringComparison.OrdinalIgnoreCase) ? 1 : 0;
    }

    private static async Task<int> SeedDevDataAsync(WebApplication app, string[] args)
    {
        var allowNonDevelopment = string.Equals(
            Environment.GetEnvironmentVariable("EMPLYO_ALLOW_DEV_SEED"),
            "true",
            StringComparison.OrdinalIgnoreCase);

        if (!app.Environment.IsDevelopment() && !allowNonDevelopment)
        {
            Console.Error.WriteLine(
                "Refusing to seed fictional development data outside Development. " +
                "Set EMPLYO_ALLOW_DEV_SEED=true only for an isolated non-production environment.");
            return 1;
        }

        var password = GetOption(args, "--password")
            ?? Environment.GetEnvironmentVariable("EMPLYO_DEV_PASSWORD");

        if (string.IsNullOrWhiteSpace(password))
        {
            Console.Error.WriteLine(
                "A password for the demo accounts is required. Provide it via the EMPLYO_DEV_PASSWORD " +
                "environment variable (recommended) or --password (not recommended: visible in shell history).");
            return 1;
        }

        using var scope = app.Services.CreateScope();
        var db = scope.ServiceProvider.GetRequiredService<AppDbContext>();
        var initializer = scope.ServiceProvider.GetRequiredService<DatabaseInitializer>();

        if ((await db.Database.GetPendingMigrationsAsync()).Any())
        {
            Console.WriteLine("Applying pending migrations before seeding...");
            await db.Database.MigrateAsync();
        }

        await initializer.EnsureDefaultSettingsAsync();
        await initializer.SeedDevelopmentDataAsync(password);
        Console.WriteLine("Development data seeded. Demo accounts: admin@emplyo.local, hr@emplyo.local, manager@emplyo.local, employee@emplyo.local");
        Console.WriteLine("Demo accounts use the password supplied via EMPLYO_DEV_PASSWORD.");
        return 0;
    }

    private static string? GetOption(string[] args, string name)
    {
        for (var i = 0; i < args.Length - 1; i++)
        {
            if (string.Equals(args[i], name, StringComparison.OrdinalIgnoreCase))
                return args[i + 1];
        }
        return null;
    }

    private static int PrintHelp()
    {
        Console.WriteLine("Emplyo maintenance commands:");
        Console.WriteLine("  migrate             Apply EF Core migrations and ensure roles/settings.");
        Console.WriteLine("  seed-admin          Provision the first administrator (requires EMPLYO_ADMIN_EMAIL / EMPLYO_ADMIN_PASSWORD).");
        Console.WriteLine("  seed-dev-data       Seed fictional development data (requires EMPLYO_DEV_PASSWORD; dev only).");
        Console.WriteLine("  accrue-leave        Ensure current-year leave balances exist (requires --year <YYYY>).");
        Console.WriteLine("  rollover-leave      Carry unused leave into the next year (requires --year <source YYYY>).");
        Console.WriteLine("  import-employees    Import employees from CSV (requires --file <path>).");
        Console.WriteLine("  export-employee    Export one employee's data as CSV (requires --employee-id <id> --out <path>).");
        Console.WriteLine("  apply-retention     Delete expired audit logs, notifications, and delivered outbox messages.");
        Console.WriteLine("  help                Show this help.");
        return 0;
    }
}
