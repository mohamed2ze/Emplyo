using Emplyo.Application.Common.Interfaces;
using Emplyo.Application.Employees;
using Emplyo.Application.LeaveManagement;
using Emplyo.Web.Authorization;
using Emplyo.Web.Services;
using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Mvc;

namespace Emplyo.Web.Controllers;

public class SearchResultItem
{
    public string Group { get; set; } = string.Empty;
    public string Title { get; set; } = string.Empty;
    public string? Subtitle { get; set; }
    public string Url { get; set; } = string.Empty;
    public string Icon { get; set; } = "bi-link-45deg";
}

[Authorize]
public class SearchController : Controller
{
    private const int MaxQueryLength = 100;
    private const int MaxResults = 20;

    private readonly IEmployeeService _employees;
    private readonly ILeaveService _leave;
    private readonly ICurrentUserService _currentUser;

    public SearchController(IEmployeeService employees, ILeaveService leave, ICurrentUserService currentUser)
    {
        _employees = employees;
        _leave = leave;
        _currentUser = currentUser;
    }

    [HttpGet]
    public async Task<IActionResult> Index(string? q, CancellationToken ct)
    {
        var query = (q ?? string.Empty).Trim();
        if (query.Length > MaxQueryLength) query = query[..MaxQueryLength];
        if (query.Length == 0) return Json(new { query, items = Array.Empty<SearchResultItem>() });

        var isAdmin = User.IsInRole(Roles.Administrator);
        var isHr = User.IsInRole(Roles.HrManager);
        var isStaff = isAdmin || isHr;
        var items = new List<SearchResultItem>();

        AddNavigationItems(items, query, isAdmin, isStaff);

        if (isStaff)
        {
            var employeeResults = await _employees.GetPagedAsync(new EmployeeFilter
            {
                Search = query,
                Page = 1,
                PageSize = 5
            }, ct);
            foreach (var employee in employeeResults.Items)
            {
                items.Add(new SearchResultItem
                {
                    Group = "Employees",
                    Title = employee.FullName,
                    Subtitle = string.Join(" · ", new[]
                    {
                        employee.EmployeeNumber,
                        employee.WorkEmail,
                        employee.DepartmentName
                    }.Where(part => !string.IsNullOrWhiteSpace(part))),
                    Url = Url.Action(nameof(EmployeesController.Details), "Employees", new { id = employee.Id }) ?? $"/Employees/Details/{employee.Id}",
                    Icon = "bi-person"
                });
            }

            var leaveResults = await _leave.GetPagedAsync(new LeaveFilter
            {
                Search = query,
                Page = 1,
                PageSize = 5
            }, ct);
            AddLeaveItems(items, leaveResults.Items);
        }
        else if (_currentUser.EmployeeId.HasValue)
        {
            // Employees may only discover their own leave requests.
            var own = await _leave.GetPagedAsync(new LeaveFilter
            {
                EmployeeId = _currentUser.EmployeeId.Value,
                Page = 1,
                PageSize = 50
            }, ct);
            var term = query.TrimStart('#');
            int.TryParse(term, out var number);
            var matches = own.Items.Where(l =>
                l.Id.ToString().Contains(term, StringComparison.OrdinalIgnoreCase)
                || l.LeaveTypeName.Contains(query, StringComparison.OrdinalIgnoreCase)
                || l.Status.ToString().Contains(query, StringComparison.OrdinalIgnoreCase)
                || (number > 0 && l.Id == number))
                .Take(5);
            AddLeaveItems(items, matches);
        }

        return Json(new { query, items = items.Take(MaxResults).ToArray() });
    }

    private void AddLeaveItems(List<SearchResultItem> items, IEnumerable<LeaveRequestListItemDto> requests)
    {
        foreach (var request in requests)
        {
            items.Add(new SearchResultItem
            {
                Group = "Leave requests",
                Title = $"{request.LeaveTypeName} · {request.EmployeeName}",
                Subtitle = $"#{request.Id} · {request.StartDate:dd MMM} – {request.EndDate:dd MMM yyyy} · {Ui.Humanize(request.Status)}",
                Url = Url.Action(nameof(LeaveController.Details), "Leave", new { id = request.Id }) ?? $"/Leave/Details/{request.Id}",
                Icon = "bi-calendar2-check"
            });
        }
    }

    private void AddNavigationItems(List<SearchResultItem> items, string query, bool isAdmin, bool isStaff)
    {
        var nav = new List<(string Title, string? Subtitle, string Icon, string? Action, string Controller)>
        {
            ("Dashboard", "Overview", "bi-grid-1x2", "Index", "Home"),
            (isStaff ? "Attendance" : "My attendance", "Clock-in records", "bi-clock-history", isStaff ? "Index" : "My", "Attendance"),
            (isStaff ? "Leave management" : "My leave", "Requests and balances", "bi-calendar2-check", isStaff ? "Index" : "My", "Leave"),
            ("Holidays", "Company calendar", "bi-calendar-heart", "Index", "Holidays"),
            ("Announcements", "Company news", "bi-megaphone", "Index", "Announcements"),
            ("Documents", "Employee files", "bi-folder2-open", isStaff ? "Index" : "My", "Documents"),
            ("My profile", "Contact and account details", "bi-person-badge", "Index", "Profile")
        };

        if (isStaff)
        {
            nav.Add(("Employees", "Employee directory", "bi-people", "Index", "Employees"));
            nav.Add(("Departments", "Organization structure", "bi-diagram-3", "Index", "Departments"));
            nav.Add(("Positions", "Job titles", "bi-briefcase", "Index", "Positions"));
            nav.Add(("Onboarding", "New starter checklists", "bi-person-plus", "Index", "Onboarding"));
            nav.Add(("Offboarding", "Departure checklists", "bi-person-dash", "Index", "Offboarding"));
            nav.Add(("Reports", "Headcount, leave and attendance", "bi-bar-chart-line", "Index", "Reports"));
        }

        if (isAdmin)
        {
            nav.Add(("User management", "Accounts and roles", "bi-person-gear", "Index", "Users"));
            nav.Add(("Leave types", "Leave categories", "bi-tags", "Index", "LeaveTypes"));
            nav.Add(("Audit logs", "Administrative events", "bi-shield-check", "Index", "Audit"));
            nav.Add(("Settings", "Organization configuration", "bi-sliders", "Index", "Settings"));
        }

        foreach (var entry in nav)
        {
            if (entry.Title.IndexOf(query, StringComparison.OrdinalIgnoreCase) < 0
                && (entry.Subtitle is null || entry.Subtitle.IndexOf(query, StringComparison.OrdinalIgnoreCase) < 0)
                && entry.Controller.IndexOf(query, StringComparison.OrdinalIgnoreCase) < 0)
            {
                continue;
            }

            var url = Url.Action(entry.Action!, entry.Controller)
                ?? $"/{entry.Controller}/{entry.Action}";
            items.Add(new SearchResultItem
            {
                Group = "Pages",
                Title = entry.Title,
                Subtitle = entry.Subtitle,
                Url = url,
                Icon = entry.Icon
            });
        }
    }
}
