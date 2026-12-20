using System.Globalization;
using Emplyo.Application.Common.Interfaces;
using Emplyo.Domain.Entities;
using Emplyo.Domain.Enums;
using Emplyo.Domain.Exceptions;
using Microsoft.EntityFrameworkCore;

namespace Emplyo.Application.Employees;

/// <summary>
/// HR-driven bulk import of employees from CSV. Rows whose employee number or work
/// email already exists are skipped; the file never overwrites existing records.
/// </summary>
public class EmployeeImportService : IEmployeeImportService
{
    private readonly IApplicationDbContext _db;
    private readonly IAuditService _audit;
    private readonly IDateTimeProvider _clock;

    public EmployeeImportService(IApplicationDbContext db, IAuditService audit, IDateTimeProvider clock)
    {
        _db = db;
        _audit = audit;
        _clock = clock;
    }

    public async Task<EmployeeCsvImportResultDto> ImportAsync(string csvText, CancellationToken ct = default)
    {
        if (string.IsNullOrWhiteSpace(csvText))
            throw new BusinessRuleException("The uploaded file is empty.");

        var lines = SplitLines(csvText);
        if (lines.Count == 0)
            throw new BusinessRuleException("The uploaded file is empty.");

        var header = ParseLine(lines[0]);
        NormalizeHeader(header);
        var columns = MapColumns(header);

        var result = new EmployeeCsvImportResultDto();
        var rows = new List<EmployeeCsvImportRow>();

        var departments = await _db.Departments.AsNoTracking().ToListAsync(ct);
        var positions = await _db.Positions.AsNoTracking().ToListAsync(ct);

        for (var i = 1; i < lines.Count; i++)
        {
            if (string.IsNullOrWhiteSpace(lines[i])) continue;

            var values = ParseLine(lines[i]);
            var row = new EmployeeCsvImportRow { Line = i + 1 };

            try
            {
                row.EmployeeNumber = GetColumn(values, columns, "employeenumber");
                row.FirstName = GetColumn(values, columns, "firstname");
                row.LastName = GetColumn(values, columns, "lastname");
                row.WorkEmail = GetColumn(values, columns, "workemail");
                row.Department = GetColumn(values, columns, "department");
                row.Position = GetColumn(values, columns, "position");
                row.EmploymentType = GetColumn(values, columns, "employmenttype");
                row.Status = GetColumn(values, columns, "status");

                var hireDateText = GetColumn(values, columns, "hiredate");
                row.HireDate = ParseDate(hireDateText, row.Line);

                if (string.IsNullOrWhiteSpace(row.EmployeeNumber))
                    throw new BusinessRuleException("EmployeeNumber is required.");
                if (string.IsNullOrWhiteSpace(row.FirstName))
                    throw new BusinessRuleException("FirstName is required.");
                if (string.IsNullOrWhiteSpace(row.LastName))
                    throw new BusinessRuleException("LastName is required.");
                if (string.IsNullOrWhiteSpace(row.WorkEmail))
                    throw new BusinessRuleException("WorkEmail is required.");
                if (row.WorkEmail.Length > 256)
                    throw new BusinessRuleException("WorkEmail must be 256 characters or fewer.");
                if (!new System.ComponentModel.DataAnnotations.EmailAddressAttribute().IsValid(row.WorkEmail))
                    throw new BusinessRuleException($"WorkEmail '{row.WorkEmail}' is not a valid email address.");
                if (row.EmployeeNumber.Length > 50)
                    throw new BusinessRuleException("EmployeeNumber must be 50 characters or fewer.");
                if (row.FirstName.Length > 100 || row.LastName.Length > 100)
                    throw new BusinessRuleException("FirstName and LastName must each be 100 characters or fewer.");

                var numberExists = await _db.Employees.AnyAsync(e => e.EmployeeNumber == row.EmployeeNumber, ct);
                if (numberExists)
                {
                    row.Error = "Skipped: an employee with this number already exists.";
                    result.SkippedExisting++;
                    rows.Add(row);
                    continue;
                }

                var emailExists = await _db.Employees.AnyAsync(e => e.WorkEmail == row.WorkEmail, ct);
                if (emailExists)
                {
                    row.Error = "Skipped: an employee with this work email already exists.";
                    result.SkippedExisting++;
                    rows.Add(row);
                    continue;
                }

                var departmentId = ResolveDepartment(departments, row.Department);
                var positionId = ResolvePosition(positions, row.Position);

                var employee = new Employee
                {
                    EmployeeNumber = row.EmployeeNumber.Trim(),
                    FirstName = row.FirstName.Trim(),
                    LastName = row.LastName.Trim(),
                    WorkEmail = row.WorkEmail.Trim(),
                    DepartmentId = departmentId,
                    PositionId = positionId,
                    EmploymentType = ParseEmploymentType(row.EmploymentType),
                    EmploymentStatus = ParseStatus(row.Status),
                    HireDate = row.HireDate,
                    CreatedAtUtc = _clock.UtcNow,
                    UpdatedAtUtc = _clock.UtcNow
                };

                _db.Employees.Add(employee);
                await _db.SaveChangesAsync(ct);
                await _audit.RecordAsync(new Emplyo.Application.Common.Models.AuditEntry
                {
                    Action = "Employee.Imported",
                    TargetType = nameof(Employee),
                    TargetId = employee.Id.ToString(),
                    Metadata = $"EmployeeNumber={employee.EmployeeNumber};Source=CsvImport"
                }, ct);

                result.Created++;
            }
            catch (BusinessRuleException ex)
            {
                row.Error = ex.Message;
                result.Failed++;
            }
            catch (Exception)
            {
                row.Error = "The row could not be imported.";
                result.Failed++;
            }

            rows.Add(row);
        }

        result.Rows = rows;
        return result;
    }

    private static List<string> SplitLines(string text)
    {
        var lines = new List<string>();
        var span = text.AsSpan();
        while (!span.IsEmpty)
        {
            var index = span.IndexOfAny('\r', '\n');
            if (index < 0)
            {
                lines.Add(span.Trim('\uFEFF').ToString());
                break;
            }
            lines.Add(span[..index].Trim('\uFEFF').ToString());
            span = span[(index + 1)..];
            if (!span.IsEmpty && span[0] == '\n') span = span[1..];
        }
        return lines.Where(l => !string.IsNullOrWhiteSpace(l)).ToList();
    }

    private static List<string> ParseLine(string line)
    {
        var values = new List<string>();
        var sb = new System.Text.StringBuilder();
        var inQuotes = false;
        for (var i = 0; i < line.Length; i++)
        {
            var c = line[i];
            if (inQuotes)
            {
                if (c == '"')
                {
                    if (i + 1 < line.Length && line[i + 1] == '"') { sb.Append('"'); i++; }
                    else inQuotes = false;
                }
                else sb.Append(c);
            }
            else if (c == '"') inQuotes = true;
            else if (c == ',') { values.Add(sb.ToString()); sb.Clear(); }
            else sb.Append(c);
        }
        values.Add(sb.ToString());
        return values;
    }

    private static void NormalizeHeader(List<string> header)
    {
        for (var i = 0; i < header.Count; i++)
            header[i] = header[i].Trim().Trim('\uFEFF').Trim();
    }

    private static Dictionary<string, int> MapColumns(List<string> header)
    {
        var map = new Dictionary<string, int>(StringComparer.OrdinalIgnoreCase);
        for (var i = 0; i < header.Count; i++)
        {
            if (!map.ContainsKey(header[i]))
                map[header[i].Replace(" ", "", StringComparison.OrdinalIgnoreCase)] = i;
        }
        return map;
    }

    private static string GetColumn(List<string> values, Dictionary<string, int> columns, string name)
    {
        if (columns.TryGetValue(name, out var index) && index < values.Count)
            return values[index].Trim();
        return string.Empty;
    }

    private static DateOnly ParseDate(string text, int line)
    {
        if (string.IsNullOrWhiteSpace(text))
            throw new BusinessRuleException($"Line {line}: HireDate is required.");
        if (!DateOnly.TryParseExact(text, "yyyy-MM-dd", CultureInfo.InvariantCulture, DateTimeStyles.None, out var date)
            && !DateOnly.TryParse(text, CultureInfo.InvariantCulture, out date))
            throw new BusinessRuleException($"Line {line}: HireDate '{text}' is not a valid date (use YYYY-MM-DD).");
        return date;
    }

    private static int? ResolveDepartment(List<Department> departments, string? name)
    {
        if (string.IsNullOrWhiteSpace(name)) return null;
        var department = departments.FirstOrDefault(d => string.Equals(d.Name, name.Trim(), StringComparison.OrdinalIgnoreCase));
        return department?.Id;
    }

    private static int? ResolvePosition(List<Position> positions, string? title)
    {
        if (string.IsNullOrWhiteSpace(title)) return null;
        var position = positions.FirstOrDefault(p => string.Equals(p.Title, title.Trim(), StringComparison.OrdinalIgnoreCase));
        return position?.Id;
    }

    private static EmploymentType ParseEmploymentType(string? text)
        => text is not null && Enum.TryParse<EmploymentType>(text.Replace(" ", "", StringComparison.OrdinalIgnoreCase), ignoreCase: true, out var type)
            ? type
            : EmploymentType.FullTime;

    private static EmploymentStatus ParseStatus(string? text)
    {
        if (string.IsNullOrWhiteSpace(text)) return EmploymentStatus.Pending;
        if (Enum.TryParse<EmploymentStatus>(text.Replace(" ", "", StringComparison.OrdinalIgnoreCase), ignoreCase: true, out var status))
            return status;
        if (string.Equals(text.Trim(), "hired", StringComparison.OrdinalIgnoreCase)) return EmploymentStatus.Pending;
        if (string.Equals(text.Trim(), "left", StringComparison.OrdinalIgnoreCase)) return EmploymentStatus.Terminated;
        return EmploymentStatus.Pending;
    }
}
