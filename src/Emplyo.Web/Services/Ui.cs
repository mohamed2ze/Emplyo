using System.Globalization;
using System.Text.Json;
using System.Text.RegularExpressions;
using Emplyo.Domain.Enums;
using Microsoft.AspNetCore.Mvc.Rendering;

namespace Emplyo.Web.Services;

public static class Ui
{
    private static readonly HashSet<string> Acronyms = new(StringComparer.OrdinalIgnoreCase) { "id", "url", "ip", "api", "csv", "pdf" };

    public static string Humanize(Enum value)
    {
        var text = value.ToString();
        return string.Concat(text.Select((c, i) => i > 0 && char.IsUpper(c) ? " " + c : c.ToString()));
    }

    /// <summary>Converts identifiers such as <c>ClockIn</c> or <c>clock_in</c> to "Clock in".</summary>
    public static string HumanizeIdentifier(string? value)
    {
        if (string.IsNullOrWhiteSpace(value)) return string.Empty;
        var text = value.Trim();
        text = Regex.Replace(text, "(?<=[a-z0-9])([A-Z])", " $1");
        text = Regex.Replace(text, "(?<=[A-Z])([A-Z][a-z])", " $1");
        var tokens = Regex.Split(text, "[^A-Za-z0-9]+")
            .Where(t => !string.IsNullOrEmpty(t))
            .Select(NormalizeToken)
            .ToList();
        if (tokens.Count == 0) return string.Empty;
        tokens[0] = CapitalizeToken(tokens[0]);
        return string.Join(" ", tokens);
    }

    /// <summary>Formats dotted audit actions such as <c>Attendance.ClockIn</c> as "Attendance · Clock in".</summary>
    public static string HumanizeAction(string? action)
    {
        if (string.IsNullOrWhiteSpace(action)) return "—";
        var parts = action.Split(new[] { '.', ':' }, StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries);
        if (parts.Length == 0) return "—";
        return string.Join(" · ", parts.Select(HumanizeIdentifier).Where(p => p.Length > 0));
    }

    /// <summary>Formats settings keys such as <c>Organization.Name</c> as "Organization name".</summary>
    public static string HumanizeKey(string? key)
    {
        if (string.IsNullOrWhiteSpace(key)) return "—";
        return HumanizeIdentifier(key.Replace('.', ' ').Replace(':', ' ').Replace('_', ' '));
    }

    /// <summary>Renders audit metadata (JSON or semicolon-delimited key/value pairs) as readable labels.</summary>
    public static string HumanizeMetadata(string? metadata)
    {
        if (string.IsNullOrWhiteSpace(metadata)) return "—";
        var trimmed = metadata.Trim();

        if (trimmed.StartsWith('{') || trimmed.StartsWith('['))
        {
            try
            {
                using var doc = JsonDocument.Parse(trimmed);
                var json = FormatJson(doc.RootElement);
                if (!string.IsNullOrWhiteSpace(json)) return json;
            }
            catch (JsonException)
            {
                // Fall through to the key/value parser.
            }
        }

        if (trimmed.Contains('=') || trimmed.Contains(';'))
        {
            var parts = trimmed.Split(';', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries);
            var formatted = new List<string>(parts.Length);
            foreach (var part in parts)
            {
                var separator = part.IndexOf('=');
                if (separator > 0)
                {
                    var key = HumanizeKey(part[..separator]);
                    var value = part[(separator + 1)..].Trim();
                    formatted.Add($"{key}: {value}");
                }
                else
                {
                    formatted.Add(part);
                }
            }
            if (formatted.Count > 0) return string.Join(" · ", formatted);
        }

        return trimmed;
    }

    private static string FormatJson(JsonElement element)
    {
        if (element.ValueKind == JsonValueKind.Object)
        {
            var parts = new List<string>();
            foreach (var property in element.EnumerateObject())
            {
                parts.Add($"{HumanizeKey(property.Name)}: {FormatJsonValue(property.Value)}");
            }
            return string.Join(" · ", parts);
        }

        if (element.ValueKind == JsonValueKind.Array)
        {
            return string.Join(", ", element.EnumerateArray().Select(FormatJsonValue));
        }

        return FormatJsonValue(element);
    }

    private static string FormatJsonValue(JsonElement value) => value.ValueKind switch
    {
        JsonValueKind.String => value.GetString() ?? "—",
        JsonValueKind.Number => value.GetRawText(),
        JsonValueKind.True => "Yes",
        JsonValueKind.False => "No",
        JsonValueKind.Null => "—",
        _ => value.GetRawText()
    };

    private static string NormalizeToken(string token)
    {
        if (token.Length > 1 && token.All(char.IsUpper)) return token;
        var lower = token.ToLowerInvariant();
        return Acronyms.Contains(lower) ? lower.ToUpperInvariant() : lower;
    }

    private static string CapitalizeToken(string token)
    {
        if (token.Length == 0 || (token.Length > 1 && token.All(char.IsUpper))) return token;
        return char.ToUpperInvariant(token[0]) + token[1..];
    }

    public static IEnumerable<SelectListItem> Options<TEnum>(Func<TEnum, string>? label = null)
        where TEnum : struct, Enum
        => Enum.GetValues<TEnum>().Select(v => new SelectListItem(label?.Invoke(v) ?? Humanize(v), v.ToString()));

    public static string AnnouncementAudienceLabel(AnnouncementAudience audience) => audience switch
    {
        AnnouncementAudience.Administrators => "Administrators",
        AnnouncementAudience.HrManagers => "HR managers",
        AnnouncementAudience.Employees => "Employees",
        AnnouncementAudience.Department => "A department",
        _ => "Everyone"
    };

    public static string EmploymentStatusBadge(EmploymentStatus status)
        => Badge(status switch
        {
            Domain.Enums.EmploymentStatus.Pending => "pending",
            Domain.Enums.EmploymentStatus.Active => "active",
            Domain.Enums.EmploymentStatus.OnLeave => "onleave",
            Domain.Enums.EmploymentStatus.Suspended => "suspended",
            Domain.Enums.EmploymentStatus.Terminated => "terminated",
            _ => "draft"
        }, Humanize(status));

    public static string EmploymentTypeLabel(EmploymentType type) => type switch
    {
        Domain.Enums.EmploymentType.FullTime => "Full time",
        Domain.Enums.EmploymentType.PartTime => "Part time",
        Domain.Enums.EmploymentType.Contract => "Contract",
        Domain.Enums.EmploymentType.Intern => "Intern",
        _ => Humanize(type)
    };

    public static string LeaveStatusBadge(LeaveRequestStatus status)
        => Badge(status switch
        {
            Domain.Enums.LeaveRequestStatus.Pending => "pending",
            Domain.Enums.LeaveRequestStatus.Approved => "approved",
            Domain.Enums.LeaveRequestStatus.Rejected => "rejected",
            Domain.Enums.LeaveRequestStatus.Cancelled => "cancelled",
            _ => "draft"
        }, Humanize(status));

    public static string AttendanceStatusBadge(AttendanceStatus status)
        => Badge(status switch
        {
            Domain.Enums.AttendanceStatus.Present => "present",
            Domain.Enums.AttendanceStatus.Late => "late",
            Domain.Enums.AttendanceStatus.Absent => "absent",
            Domain.Enums.AttendanceStatus.HalfDay => "halfday",
            Domain.Enums.AttendanceStatus.Remote => "remote",
            Domain.Enums.AttendanceStatus.Holiday => "draft",
            Domain.Enums.AttendanceStatus.OnLeave => "onleave",
            _ => "draft"
        }, Humanize(status));

    public static string TaskStatusBadge(TaskItemStatus status)
        => Badge(status switch
        {
            Domain.Enums.TaskItemStatus.Pending => "pending",
            Domain.Enums.TaskItemStatus.InProgress => "inprogress",
            Domain.Enums.TaskItemStatus.Completed => "completed",
            Domain.Enums.TaskItemStatus.Cancelled => "cancelled",
            _ => "draft"
        }, Humanize(status));

    public static string OffboardingStatusBadge(OffboardingStatus status)
        => Badge(status switch
        {
            Domain.Enums.OffboardingStatus.Initiated => "initiated",
            Domain.Enums.OffboardingStatus.InProgress => "inprogress",
            Domain.Enums.OffboardingStatus.Completed => "completed",
            Domain.Enums.OffboardingStatus.Cancelled => "cancelled",
            _ => "draft"
        }, Humanize(status));

    public static string ActiveBadge(bool active)
        => Badge(active ? "active" : "inactive", active ? "Active" : "Inactive");

    public static string PublishedBadge(bool published)
        => Badge(published ? "published" : "draft", published ? "Published" : "Draft");

    public static string OutcomeBadge(AuditOutcome outcome)
        => Badge(outcome == AuditOutcome.Success ? "approved" : "rejected", Humanize(outcome));

    private static string Badge(string state, string text)
        => $"<span class=\"badge-status is-{state}\">{System.Net.WebUtility.HtmlEncode(text)}</span>";

    public static string Initials(string? fullName)
    {
        if (string.IsNullOrWhiteSpace(fullName)) return "?";
        var parts = fullName.Split(' ', StringSplitOptions.RemoveEmptyEntries).Take(2);
        return string.Concat(parts.Select(p => char.ToUpperInvariant(p[0])));
    }

    /// <summary>
    /// CSS class for a progress bar width. Widths are exposed as discrete classes
    /// (never inline styles) so the Content-Security-Policy can forbid inline styles.
    /// </summary>
    public static string ProgressClass(int percent)
    {
        var clamped = Math.Clamp(percent, 0, 100);
        return clamped switch
        {
            <= 5 => "is-0",
            <= 10 => "is-10",
            <= 20 => "is-20",
            <= 30 => "is-30",
            <= 40 => "is-40",
            <= 50 => "is-50",
            <= 60 => "is-60",
            <= 70 => "is-70",
            <= 80 => "is-80",
            <= 90 => "is-90",
            _ => "is-100"
        };
    }

    public static string FileSize(long bytes)
    {
        string[] units = { "B", "KB", "MB", "GB" };
        double size = bytes;
        var unit = 0;
        while (size >= 1024 && unit < units.Length - 1) { size /= 1024; unit++; }
        return string.Format(CultureInfo.InvariantCulture, "{0:0.#} {1}", size, units[unit]);
    }
}
