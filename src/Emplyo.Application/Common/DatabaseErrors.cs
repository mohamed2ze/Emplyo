using System.Reflection;
using Microsoft.EntityFrameworkCore;

namespace Emplyo.Application.Common;

/// <summary>
/// Provider-agnostic inspection of database exceptions without taking a
/// dependency on provider-specific packages in the Application layer.
/// </summary>
public static class DatabaseErrors
{
    public static bool IsUniqueViolation(DbUpdateException exception)
    {
        for (Exception? current = exception; current is not null; current = current.InnerException)
        {
            var type = current.GetType();
            var number = TryGetInt(type, current, "Number");
            if (number is 2601 or 2627) return true; // SQL Server unique index/constraint

            var sqliteCode = TryGetInt(type, current, "SqliteErrorCode");
            if (sqliteCode == 19) return true; // SQLITE_CONSTRAINT

            if (current.Message.Contains("UNIQUE constraint failed", StringComparison.OrdinalIgnoreCase)
                || current.Message.Contains("duplicate key", StringComparison.OrdinalIgnoreCase))
                return true;
        }

        return false;
    }

    private static int? TryGetInt(Type type, object instance, string propertyName)
    {
        var property = type.GetProperty(propertyName, BindingFlags.Public | BindingFlags.Instance);
        if (property?.PropertyType != typeof(int)) return null;
        return property.GetValue(instance) is int value ? value : null;
    }
}
