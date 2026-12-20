using Emplyo.Domain.Exceptions;
using Microsoft.AspNetCore.Mvc;
using Microsoft.AspNetCore.Mvc.Filters;
using Microsoft.AspNetCore.Mvc.ViewFeatures;
using Microsoft.EntityFrameworkCore;

namespace Emplyo.Web.Filters;

/// <summary>
/// Translates domain exceptions into user-friendly HTTP responses instead of raw errors,
/// while leaving unexpected exceptions to the global exception handler.
/// </summary>
public class DomainExceptionFilter : IExceptionFilter
{
    private readonly ILogger<DomainExceptionFilter> _logger;

    public DomainExceptionFilter(ILogger<DomainExceptionFilter> logger) => _logger = logger;

    public void OnException(ExceptionContext context)
    {
        var exception = context.Exception;

        // Optimistic-concurrency losers (RowVersion) are reported the same way as
        // explicit domain conflicts: the user's view of the data was stale.
        if (exception is DbUpdateConcurrencyException)
        {
            _logger.LogWarning(exception, "Optimistic concurrency conflict handled.");
            context.ExceptionHandled = true;
            WriteConflict(context, "This record was changed by someone else while you were working. Reload the page and try again.");
            return;
        }

        if (exception is not DomainException domain)
        {
            return;
        }

        _logger.LogWarning(domain, "Domain rule violation handled: {Message}", domain.Message);
        context.ExceptionHandled = true;

        switch (domain)
        {
            case NotFoundException:
                context.HttpContext.Response.StatusCode = StatusCodes.Status404NotFound;
                context.Result = new ViewResult
                {
                    ViewName = "~/Views/Home/Status.cshtml",
                    ViewData = new ViewDataDictionary(new Microsoft.AspNetCore.Mvc.ModelBinding.EmptyModelMetadataProvider(), new Microsoft.AspNetCore.Mvc.ModelBinding.ModelStateDictionary())
                    {
                        ["Code"] = 404,
                        ["Title"] = "Not found",
                        ["Message"] = domain.Message
                    }
                };
                break;

            case ConflictException:
                WriteConflict(context, domain.Message);
                break;

            case ForbiddenException:
                context.HttpContext.Response.StatusCode = StatusCodes.Status403Forbidden;
                context.Result = new RedirectResult("/Account/AccessDenied");
                break;

            default:
                var isAjax = IsAjax(context);
                if (isAjax)
                {
                    context.HttpContext.Response.StatusCode = StatusCodes.Status400BadRequest;
                    context.Result = new JsonResult(new { success = false, message = domain.Message });
                }
                else
                {
                    var tempDataFactory = context.HttpContext.RequestServices.GetRequiredService<ITempDataDictionaryFactory>();
                    var tempData = tempDataFactory.GetTempData(context.HttpContext);
                    tempData["Error"] = domain.Message;

                    context.Result = new RedirectResult(
                        GetSafeReferer(context.HttpContext, context.HttpContext.Request.Headers.Referer.ToString()));
                }
                break;
        }
    }

    /// <summary>
    /// Conflict responses are 409 for AJAX/JSON callers and a friendly redirect with a
    /// toast for form posts, mirroring the default domain branch.
    /// </summary>
    private static void WriteConflict(ExceptionContext context, string message)
    {
        if (IsAjax(context))
        {
            context.HttpContext.Response.StatusCode = StatusCodes.Status409Conflict;
            context.Result = new JsonResult(new { success = false, status = 409, message });
            return;
        }

        var tempDataFactory = context.HttpContext.RequestServices.GetRequiredService<ITempDataDictionaryFactory>();
        var tempData = tempDataFactory.GetTempData(context.HttpContext);
        tempData["Error"] = message;

        context.HttpContext.Response.StatusCode = StatusCodes.Status409Conflict;
        context.Result = new RedirectResult(
            GetSafeReferer(context.HttpContext, context.HttpContext.Request.Headers.Referer.ToString()));
    }

    private static bool IsAjax(ExceptionContext context)
        => context.HttpContext.Request.Headers["X-Requested-With"] == "XMLHttpRequest"
           || context.HttpContext.Request.Headers.Accept.ToString().Contains("application/json", StringComparison.OrdinalIgnoreCase);

    private static string GetSafeReferer(HttpContext context, string? referer)
    {
        if (string.IsNullOrWhiteSpace(referer)) return "/";

        // Root-relative referers (used by some clients/tests) must be checked
        // before Uri.TryCreate, which on Unix parses "/path" as an absolute
        // file:// URI and would otherwise reject it.
        if (referer.StartsWith('/'))
            return IsSafeLocalPath(referer) ? referer : "/";

        if (Uri.TryCreate(referer, UriKind.Absolute, out var absolute))
        {
            var sameHost = string.Equals(absolute.Authority, context.Request.Host.Value, StringComparison.OrdinalIgnoreCase);
            var webScheme = absolute.Scheme == Uri.UriSchemeHttp || absolute.Scheme == Uri.UriSchemeHttps;
            if (!sameHost || !webScheme) return "/";

            var path = absolute.PathAndQuery;
            return IsSafeLocalPath(path) ? path + absolute.Fragment : "/";
        }

        return IsSafeLocalPath(referer) ? referer : "/";
    }

    private static bool IsSafeLocalPath(string value)
        => value.StartsWith('/')
            && !value.StartsWith("//")
            && !value.StartsWith("/\\")
            && !value.Contains('\\');
}
