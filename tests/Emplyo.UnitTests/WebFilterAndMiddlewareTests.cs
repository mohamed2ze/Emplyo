using System.Security.Claims;
using System.Text.Json;
using Emplyo.Application.Common;
using Emplyo.Application.Common.Interfaces;
using Emplyo.Domain.Entities;
using Emplyo.Domain.Exceptions;
using Emplyo.Infrastructure.Identity;
using Emplyo.Web.Authorization;
using Emplyo.Web.Filters;
using Emplyo.Web.Security;
using Microsoft.AspNetCore.Http;
using Microsoft.AspNetCore.Identity;
using Microsoft.AspNetCore.Mvc;
using Microsoft.AspNetCore.Mvc.Abstractions;
using Microsoft.AspNetCore.Mvc.Filters;
using Microsoft.AspNetCore.Mvc.ViewFeatures;
using Microsoft.AspNetCore.Routing;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging.Abstractions;
using Microsoft.Extensions.Options;
using Xunit;

namespace Emplyo.UnitTests;

public class DatabaseErrorsTests
{
    private sealed class SqlLikeException : Exception
    {
        public SqlLikeException(string message, int number) : base(message) => Number = number;
        public int Number { get; }
    }

    private sealed class WrongTypeNumberException : Exception
    {
        public string Number { get; } = "2601";
    }

    private sealed class SqliteLikeException : Exception
    {
        public SqliteLikeException(string message, int code) : base(message) => SqliteErrorCode = code;
        public int SqliteErrorCode { get; }
    }

    [Theory]
    [InlineData(2601)]
    [InlineData(2627)]
    public void Detects_sql_server_unique_violations_by_number(int number)
    {
        var exception = new DbUpdateException("failure", new SqlLikeException("duplicate", number));
        Assert.True(DatabaseErrors.IsUniqueViolation(exception));
    }

    [Fact]
    public void Detects_nested_sql_server_unique_violations()
    {
        var exception = new DbUpdateException("failure",
            new InvalidOperationException("outer", new SqlLikeException("inner", 2627)));
        Assert.True(DatabaseErrors.IsUniqueViolation(exception));
    }

    [Fact]
    public void Detects_sqlite_constraint_code_and_ignores_other_codes()
    {
        Assert.True(DatabaseErrors.IsUniqueViolation(
            new DbUpdateException("failure", new SqliteLikeException("constraint", 19))));
        Assert.False(DatabaseErrors.IsUniqueViolation(
            new DbUpdateException("failure", new SqliteLikeException("busy", 5))));
    }

    [Theory]
    [InlineData("UNIQUE constraint failed: Employees.WorkEmail")]
    [InlineData("Cannot insert duplicate key row in object")]
    public void Detects_unique_violations_from_provider_messages(string message)
    {
        Assert.True(DatabaseErrors.IsUniqueViolation(
            new DbUpdateException("failure", new InvalidOperationException(message))));
    }

    [Fact]
    public void Returns_false_for_other_exceptions_and_unrelated_properties()
    {
        Assert.False(DatabaseErrors.IsUniqueViolation(new DbUpdateException("failure")));
        Assert.False(DatabaseErrors.IsUniqueViolation(
            new DbUpdateException("failure", new WrongTypeNumberException())));
        Assert.False(DatabaseErrors.IsUniqueViolation(
            new DbUpdateException("failure", new SqlLikeException("foreign key", 547))));
    }
}

public class DomainExceptionFilterTests
{
    private sealed class InMemoryTempDataProvider : ITempDataProvider
    {
        private IDictionary<string, object> _data = new Dictionary<string, object>();
        public IDictionary<string, object> LoadTempData(HttpContext context) => _data;
        public void SaveTempData(HttpContext context, IDictionary<string, object> values) => _data = values;
    }

    private sealed class FakeTempDataFactory : ITempDataDictionaryFactory
    {
        public TempDataDictionary? Last { get; private set; }

        public ITempDataDictionary GetTempData(HttpContext context)
        {
            Last = new TempDataDictionary(context, new InMemoryTempDataProvider());
            return Last;
        }
    }

    private static (ExceptionContext Context, FakeTempDataFactory TempData, DefaultHttpContext Http) BuildContext(
        Exception exception, string? referer = null, string? accept = null, bool ajax = false)
    {
        var services = new ServiceCollection();
        var factory = new FakeTempDataFactory();
        services.AddSingleton<ITempDataDictionaryFactory>(factory);
        var provider = services.BuildServiceProvider();

        var http = new DefaultHttpContext { RequestServices = provider };
        http.Request.Host = new HostString("localhost");
        http.Request.Scheme = "https";
        if (referer is not null) http.Request.Headers.Referer = referer;
        if (accept is not null) http.Request.Headers.Accept = accept;
        if (ajax) http.Request.Headers["X-Requested-With"] = "XMLHttpRequest";

        var actionContext = new ActionContext(http, new RouteData(), new ActionDescriptor());
        var context = new ExceptionContext(actionContext, new List<IFilterMetadata>()) { Exception = exception };
        return (context, factory, http);
    }

    private static DomainExceptionFilter CreateFilter() => new(NullLogger<DomainExceptionFilter>.Instance);

    [Fact]
    public void NotFound_maps_to_404_status_view()
    {
        var (context, _, _) = BuildContext(new NotFoundException("Missing thing"));

        CreateFilter().OnException(context);

        Assert.True(context.ExceptionHandled);
        var view = Assert.IsType<ViewResult>(context.Result);
        Assert.Equal("~/Views/Home/Status.cshtml", view.ViewName);
        Assert.Equal(404, context.HttpContext.Response.StatusCode);
        Assert.Equal(404, view.ViewData["Code"]);
    }

    [Fact]
    public void Forbidden_maps_to_access_denied_redirect()
    {
        var (context, _, _) = BuildContext(new ForbiddenException("Nope"));

        CreateFilter().OnException(context);

        Assert.True(context.ExceptionHandled);
        Assert.Equal(403, context.HttpContext.Response.StatusCode);
        var redirect = Assert.IsType<RedirectResult>(context.Result);
        Assert.Equal("/Account/AccessDenied", redirect.Url);
    }

    [Fact]
    public void Conflict_for_ajax_returns_409_json()
    {
        var (context, _, _) = BuildContext(new ConflictException("Stale record"), ajax: true);

        CreateFilter().OnException(context);

        Assert.True(context.ExceptionHandled);
        Assert.Equal(409, context.HttpContext.Response.StatusCode);
        var json = Assert.IsType<JsonResult>(context.Result);
        using var document = JsonDocument.Parse(JsonSerializer.Serialize(json.Value));
        Assert.Equal(409, document.RootElement.GetProperty("status").GetInt32());
        Assert.False(document.RootElement.GetProperty("success").GetBoolean());
        Assert.Equal("Stale record", document.RootElement.GetProperty("message").GetString());
    }

    [Fact]
    public void Conflict_for_json_accept_header_returns_409_json()
    {
        var (context, _, _) = BuildContext(new ConflictException("Changed"),
            accept: "application/json, text/plain");

        CreateFilter().OnException(context);

        Assert.Equal(409, context.HttpContext.Response.StatusCode);
        Assert.IsType<JsonResult>(context.Result);
    }

    [Fact]
    public void Concurrency_conflict_for_form_post_redirects_to_safe_referer_with_tempdata()
    {
        var (context, factory, _) = BuildContext(
            new DbUpdateConcurrencyException("concurrency"),
            referer: "https://localhost/Employees/Edit/5?tab=main#top");

        CreateFilter().OnException(context);

        Assert.True(context.ExceptionHandled);
        Assert.Equal(409, context.HttpContext.Response.StatusCode);
        var redirect = Assert.IsType<RedirectResult>(context.Result);
        Assert.Equal("/Employees/Edit/5?tab=main#top", redirect.Url);
        Assert.NotNull(factory.Last);
        Assert.Contains("Reload the page", factory.Last!["Error"]?.ToString());
    }

    [Fact]
    public void Concurrency_conflict_for_ajax_returns_409_json()
    {
        var (context, _, _) = BuildContext(new DbUpdateConcurrencyException("concurrency"), ajax: true);

        CreateFilter().OnException(context);

        Assert.Equal(409, context.HttpContext.Response.StatusCode);
        Assert.IsType<JsonResult>(context.Result);
    }

    [Fact]
    public void Business_rule_violation_for_ajax_returns_400_json()
    {
        var (context, _, _) = BuildContext(
            new BusinessRuleException("Dates overlap"),
            accept: "application/json");

        CreateFilter().OnException(context);

        Assert.True(context.ExceptionHandled);
        Assert.Equal(400, context.HttpContext.Response.StatusCode);
        var json = Assert.IsType<JsonResult>(context.Result);
        using var document = JsonDocument.Parse(JsonSerializer.Serialize(json.Value));
        Assert.Equal("Dates overlap", document.RootElement.GetProperty("message").GetString());
    }

    [Theory]
    [InlineData(null, "/")]
    [InlineData("https://evil.example/path", "/")]
    [InlineData("ftp://localhost/path", "/")]
    [InlineData("//evil.example/path", "/")]
    [InlineData("/\\evil.example/path", "/")]
    [InlineData("/Employees\\Edit", "/")]
    [InlineData("/Leave/My?filter=pending", "/Leave/My?filter=pending")]
    public void Business_rule_violation_redirects_safely_for_form_posts(string? referer, string expected)
    {
        var (context, factory, _) = BuildContext(new BusinessRuleException("Invalid"), referer: referer);

        CreateFilter().OnException(context);

        var redirect = Assert.IsType<RedirectResult>(context.Result);
        Assert.Equal(expected, redirect.Url);
        Assert.Equal("Invalid", factory.Last!["Error"]);
    }

    [Fact]
    public void Unknown_exception_is_left_for_the_global_handler()
    {
        var (context, _, _) = BuildContext(new InvalidOperationException("Unexpected"));

        CreateFilter().OnException(context);

        Assert.False(context.ExceptionHandled);
        Assert.Null(context.Result);
    }
}

public class MfaEnforcementMiddlewareTests
{
    private sealed class FakeStore : IUserStore<ApplicationUser>, IUserTwoFactorStore<ApplicationUser>
    {
        public ApplicationUser? User { get; set; }

        public Task<ApplicationUser?> FindByIdAsync(string userId, CancellationToken cancellationToken)
            => Task.FromResult(User is not null && User.Id == userId ? User : null);
        public Task<string> GetUserIdAsync(ApplicationUser user, CancellationToken cancellationToken)
            => Task.FromResult(user.Id);
        public Task<bool> GetTwoFactorEnabledAsync(ApplicationUser user, CancellationToken cancellationToken)
            => Task.FromResult(user.TwoFactorEnabled);
        public Task SetTwoFactorEnabledAsync(ApplicationUser user, bool enabled, CancellationToken cancellationToken)
        {
            user.TwoFactorEnabled = enabled;
            return Task.CompletedTask;
        }

        public Task<IdentityResult> CreateAsync(ApplicationUser user, CancellationToken cancellationToken) => throw new NotImplementedException();
        public Task<IdentityResult> DeleteAsync(ApplicationUser user, CancellationToken cancellationToken) => throw new NotImplementedException();
        public Task<ApplicationUser?> FindByNameAsync(string normalizedUserName, CancellationToken cancellationToken) => throw new NotImplementedException();
        public Task<string?> GetNormalizedUserNameAsync(ApplicationUser user, CancellationToken cancellationToken) => throw new NotImplementedException();
        public Task<string?> GetUserNameAsync(ApplicationUser user, CancellationToken cancellationToken) => throw new NotImplementedException();
        public Task SetNormalizedUserNameAsync(ApplicationUser user, string? normalizedName, CancellationToken cancellationToken) => throw new NotImplementedException();
        public Task SetUserNameAsync(ApplicationUser user, string? userName, CancellationToken cancellationToken) => throw new NotImplementedException();
        public Task<IdentityResult> UpdateAsync(ApplicationUser user, CancellationToken cancellationToken) => throw new NotImplementedException();
        public void Dispose() { }
    }

    private static UserManager<ApplicationUser> CreateUserManager(FakeStore store)
        => new(store, Options.Create(new IdentityOptions()), new PasswordHasher<ApplicationUser>(),
            Array.Empty<IUserValidator<ApplicationUser>>(), Array.Empty<IPasswordValidator<ApplicationUser>>(),
            new UpperInvariantLookupNormalizer(), new IdentityErrorDescriber(),
            new ServiceCollection().BuildServiceProvider(), NullLogger<UserManager<ApplicationUser>>.Instance);

    private static IConfiguration Config(bool require) => new ConfigurationBuilder()
        .AddInMemoryCollection(new Dictionary<string, string?>
        {
            ["Security:RequireMfaForPrivileged"] = require.ToString()
        })
        .Build();

    private static DefaultHttpContext Context(bool authenticated, params string[] roles)
    {
        var context = new DefaultHttpContext();
        if (authenticated)
        {
            var claims = new List<Claim>
            {
                new(ClaimTypes.NameIdentifier, "user-1"),
                new(ClaimTypes.Name, "test@test.local")
            };
            claims.AddRange(roles.Select(r => new Claim(ClaimTypes.Role, r)));
            context.User = new ClaimsPrincipal(new ClaimsIdentity(claims, "Test"));
        }
        return context;
    }

    [Fact]
    public async Task Disabled_setting_passes_every_request_through()
    {
        var calls = 0;
        var middleware = new MfaEnforcementMiddleware(_ => { calls++; return Task.CompletedTask; }, Config(false));
        await middleware.InvokeAsync(Context(true, Roles.Administrator), CreateUserManager(new FakeStore()));
        Assert.Equal(1, calls);
    }

    [Fact]
    public async Task Anonymous_and_non_privileged_users_pass_through()
    {
        var calls = 0;
        var middleware = new MfaEnforcementMiddleware(_ => { calls++; return Task.CompletedTask; }, Config(true));
        var manager = CreateUserManager(new FakeStore());

        await middleware.InvokeAsync(Context(false), manager);
        await middleware.InvokeAsync(Context(true, Roles.Employee), manager);

        Assert.Equal(2, calls);
    }

    [Theory]
    [InlineData("/Account/TwoFactorSetup")]
    [InlineData("/Account/Logout")]
    [InlineData("/Account/Login")]
    [InlineData("/health")]
    [InlineData("/health/ready")]
    [InlineData("/lib/bootstrap/bootstrap.min.css")]
    [InlineData("/css/emplyo.css")]
    [InlineData("/js/emplyo.js")]
    [InlineData("/img/logo.png")]
    public async Task Exempt_paths_pass_through_for_privileged_users(string path)
    {
        var calls = 0;
        var middleware = new MfaEnforcementMiddleware(_ => { calls++; return Task.CompletedTask; }, Config(true));
        var context = Context(true, Roles.HrManager);
        context.Request.Path = path;

        await middleware.InvokeAsync(context, CreateUserManager(new FakeStore()));

        Assert.Equal(1, calls);
    }

    [Fact]
    public async Task Privileged_user_without_mfa_is_redirected_to_enrollment()
    {
        var calls = 0;
        var middleware = new MfaEnforcementMiddleware(_ => { calls++; return Task.CompletedTask; }, Config(true));
        var context = Context(true, Roles.Administrator);
        context.Request.Path = "/Employees";
        var store = new FakeStore
        {
            User = new ApplicationUser { Id = "user-1", Email = "admin@test.local", TwoFactorEnabled = false }
        };

        await middleware.InvokeAsync(context, CreateUserManager(store));

        Assert.Equal(0, calls);
        Assert.Equal(StatusCodes.Status302Found, context.Response.StatusCode);
        Assert.Equal("/Account/TwoFactorSetup", context.Response.Headers.Location.ToString());
    }

    [Fact]
    public async Task Privileged_user_not_found_is_redirected_to_enrollment()
    {
        var calls = 0;
        var middleware = new MfaEnforcementMiddleware(_ => { calls++; return Task.CompletedTask; }, Config(true));
        var context = Context(true, Roles.Administrator);
        context.Request.Path = "/Employees";

        await middleware.InvokeAsync(context, CreateUserManager(new FakeStore()));

        Assert.Equal(0, calls);
        Assert.Equal("/Account/TwoFactorSetup", context.Response.Headers.Location.ToString());
    }

    [Fact]
    public async Task Privileged_user_with_mfa_enabled_continues()
    {
        var calls = 0;
        var middleware = new MfaEnforcementMiddleware(_ => { calls++; return Task.CompletedTask; }, Config(true));
        var context = Context(true, Roles.Administrator);
        context.Request.Path = "/Employees";
        var store = new FakeStore
        {
            User = new ApplicationUser { Id = "user-1", Email = "admin@test.local", TwoFactorEnabled = true }
        };

        await middleware.InvokeAsync(context, CreateUserManager(store));

        Assert.Equal(1, calls);
    }
}
