namespace Emplyo.Web.Services;

/// <summary>
/// A fictional development account that can be shown on the login page when
/// <c>Demo:Enabled</c> is explicitly turned on for a public portfolio/demo deployment.
/// The credentials are never rendered; the button posts only the account key.
/// </summary>
public sealed record DemoAccount(string Key, string Label, string Email, string Icon)
{
    public string AccessibleName => $"Log in as {Label} ({Email})";
}

public static class DemoAccountCatalog
{
    public static IReadOnlyList<DemoAccount> All { get; } =
    [
        new("admin", "Administrator", "admin@emplyo.local", "bi-shield-lock"),
        new("hr", "HR Manager", "hr@emplyo.local", "bi-people"),
        new("manager", "Employee (manager)", "manager@emplyo.local", "bi-person-badge"),
        new("employee", "Employee", "employee@emplyo.local", "bi-person")
    ];

    public static DemoAccount? Find(string? key) =>
        All.FirstOrDefault(account => string.Equals(account.Key, key, StringComparison.Ordinal));
}
