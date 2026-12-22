using Emplyo.Web.Services;

namespace Emplyo.UnitTests;

public class DevelopmentSqlServerBootstrapperTests
{
    [Theory]
    [InlineData("Server=localhost,1433;Database=Emplyo;User Id=sa;Password=pw", true, 1433)]
    [InlineData("Server=127.0.0.1,14330;Database=Emplyo", true, 14330)]
    [InlineData("Server=(local);Database=Emplyo", true, 1433)]
    [InlineData("Server=tcp:localhost,1434;Database=Emplyo", true, 1434)]
    [InlineData("Server=db.example.com,1433;Database=Emplyo", false, 0)]
    [InlineData("Server=localhost;Database=Emplyo", true, 1433)]
    public void TryGetLocalPort_resolves_local_endpoints(
        string connectionString, bool expected, int expectedPort)
    {
        var result = DevelopmentSqlServerBootstrapper.TryGetLocalPort(connectionString, out var port);
        Assert.Equal(expected, result);
        if (expected) Assert.Equal(expectedPort, port);
    }

    [Theory]
    [InlineData(null)]
    [InlineData("")]
    [InlineData("not a connection string")]
    [InlineData("Server=localhost,abc;Database=Emplyo")]
    [InlineData("Server=localhost\\SQLEXPRESS;Database=Emplyo")]
    public void TryGetLocalPort_ignores_missing_invalid_or_non_tcp_connections(string? connectionString)
    {
        Assert.False(DevelopmentSqlServerBootstrapper.TryGetLocalPort(connectionString, out _));
    }

    [Fact]
    public void FindEnsureDbScript_walks_up_to_the_repository_root()
    {
        var root = Path.Combine(Path.GetTempPath(), $"emplyo-bootstrap-{Guid.NewGuid():N}");
        var scripts = Path.Combine(root, "scripts");
        var nested = Path.Combine(root, "src", "Emplyo.Web");
        Directory.CreateDirectory(scripts);
        Directory.CreateDirectory(nested);
        var script = Path.Combine(scripts, "dev.sh");
        File.WriteAllText(script, "#!/usr/bin/env bash\n");
        try
        {
            Assert.Equal(Path.GetFullPath(script),
                DevelopmentSqlServerBootstrapper.FindEnsureDbScript(nested));
            Assert.Null(DevelopmentSqlServerBootstrapper.FindEnsureDbScript(""));
        }
        finally
        {
            Directory.Delete(root, recursive: true);
        }
    }
}
