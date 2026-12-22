using System.Diagnostics;
using System.Globalization;
using System.Net;
using System.Net.Sockets;
using Microsoft.Data.SqlClient;

namespace Emplyo.Web.Services;

/// <summary>
/// Development convenience: when the configured local SQL Server port is closed,
/// run <c>scripts/dev.sh --ensure-db</c> so <c>dotnet run</c> starts an existing
/// SQL Server Docker container just like the dev wrapper does. This never creates
/// containers or changes database schema and is a no-op outside Development.
/// </summary>
public static class DevelopmentSqlServerBootstrapper
{
    private static readonly TimeSpan PortCheckTimeout = TimeSpan.FromMilliseconds(500);
    private static readonly TimeSpan EnsureDbTimeout = TimeSpan.FromSeconds(75);

    public static async Task EnsureStartedAsync(WebApplication app, CancellationToken ct = default)
    {
        if (!app.Environment.IsDevelopment() || OperatingSystem.IsWindows())
            return;

        if (string.Equals(Environment.GetEnvironmentVariable("EMPLYO_SKIP_DB_CHECK"), "1", StringComparison.Ordinal))
            return;

        if (!TryGetLocalPort(app.Configuration.GetConnectionString("DefaultConnection"), out var port))
            return;

        if (await CanConnectAsync(port, ct))
            return;

        var scriptPath = FindEnsureDbScript(app.Environment.ContentRootPath);
        if (scriptPath is null)
        {
            app.Logger.LogDebug(
                "SQL Server is unreachable on localhost:{Port} and scripts/dev.sh was not found.", port);
            return;
        }

        var repoRoot = Path.GetDirectoryName(Path.GetDirectoryName(scriptPath)) ?? app.Environment.ContentRootPath;
        var startInfo = new ProcessStartInfo
        {
            FileName = scriptPath,
            WorkingDirectory = repoRoot,
            RedirectStandardOutput = true,
            RedirectStandardError = true,
            UseShellExecute = false,
            CreateNoWindow = true
        };
        startInfo.ArgumentList.Add("--ensure-db");
        if (Environment.GetEnvironmentVariable("EMPLYO_SQL_PORT") is null)
            startInfo.Environment["EMPLYO_SQL_PORT"] = port.ToString(CultureInfo.InvariantCulture);

        try
        {
            using var process = new Process { StartInfo = startInfo };
            if (!process.Start())
                return;

            var outputTask = process.StandardOutput.ReadToEndAsync(ct);
            var errorTask = process.StandardError.ReadToEndAsync(ct);
            using var timeout = CancellationTokenSource.CreateLinkedTokenSource(ct);
            timeout.CancelAfter(EnsureDbTimeout);
            try
            {
                await process.WaitForExitAsync(timeout.Token);
            }
            catch (OperationCanceledException)
            {
                try { process.Kill(entireProcessTree: true); } catch { }
                app.Logger.LogWarning(
                    "Timed out while trying to start the local SQL Server container via scripts/dev.sh.");
                return;
            }

            var output = (await outputTask).Trim();
            var error = (await errorTask).Trim();
            if (process.ExitCode == 0)
            {
                app.Logger.LogInformation(
                    "Local SQL Server ensured{Detail}",
                    string.IsNullOrEmpty(output) ? "." : ": " + output);
            }
            else
            {
                app.Logger.LogWarning(
                    "Could not start the local SQL Server container (scripts/dev.sh exited with {ExitCode}). {Details}",
                    process.ExitCode,
                    string.IsNullOrWhiteSpace(error) ? output : error);
            }
        }
        catch (Exception ex) when (ex is not OperationCanceledException)
        {
            app.Logger.LogWarning(ex, "Failed to run scripts/dev.sh --ensure-db.");
        }
    }

    public static bool TryGetLocalPort(string? connectionString, out int port)
    {
        port = 0;
        if (string.IsNullOrWhiteSpace(connectionString))
            return false;

        string dataSource;
        try
        {
            dataSource = new SqlConnectionStringBuilder(connectionString).DataSource;
        }
        catch (ArgumentException)
        {
            return false;
        }

        var parts = dataSource.Trim().Split(',', 2, StringSplitOptions.TrimEntries);
        var host = parts[0];
        if (host.StartsWith("tcp:", StringComparison.OrdinalIgnoreCase))
            host = host[4..];
        if (!IsLocalHost(host))
            return false;

        port = 1433;
        if (parts.Length == 2
            && (!int.TryParse(parts[1], NumberStyles.None, CultureInfo.InvariantCulture, out port)
                || port is <= 0 or > 65535))
        {
            return false;
        }

        return true;
    }

    public static string? FindEnsureDbScript(string startDirectory)
    {
        if (string.IsNullOrWhiteSpace(startDirectory))
            return null;

        var directory = new DirectoryInfo(Path.GetFullPath(startDirectory));
        while (directory is not null)
        {
            var candidate = Path.Combine(directory.FullName, "scripts", "dev.sh");
            if (File.Exists(candidate))
                return candidate;
            directory = directory.Parent;
        }

        return null;
    }

    private static bool IsLocalHost(string host) =>
        host.Equals("localhost", StringComparison.OrdinalIgnoreCase)
        || host.Equals("127.0.0.1", StringComparison.Ordinal)
        || host.Equals("::1", StringComparison.Ordinal)
        || host.Equals("[::1]", StringComparison.Ordinal)
        || host.Equals(".", StringComparison.Ordinal)
        || host.Equals("(local)", StringComparison.OrdinalIgnoreCase);

    private static async Task<bool> CanConnectAsync(int port, CancellationToken ct)
    {
        using var timeout = CancellationTokenSource.CreateLinkedTokenSource(ct);
        timeout.CancelAfter(PortCheckTimeout);
        try
        {
            using var client = new TcpClient();
            await client.ConnectAsync(IPAddress.Loopback, port, timeout.Token);
            return true;
        }
        catch (Exception ex) when (ex is SocketException or OperationCanceledException)
        {
            return false;
        }
    }
}
