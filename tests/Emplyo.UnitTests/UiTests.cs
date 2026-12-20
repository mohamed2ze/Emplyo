using Emplyo.Web.Services;

namespace Emplyo.UnitTests;

public class UiTests
{
    [Theory]
    [InlineData("ClockIn", "Clock in")]
    [InlineData("clock_in", "Clock in")]
    [InlineData("LeaveRequest", "Leave request")]
    [InlineData("EmployeeId", "Employee ID")]
    [InlineData("pdf_url", "PDF URL")]
    [InlineData("  ", "")]
    [InlineData(null, "")]
    public void HumanizeIdentifier_formats_programmatic_names(string? input, string expected)
    {
        Assert.Equal(expected, Ui.HumanizeIdentifier(input));
    }

    [Theory]
    [InlineData("Attendance.ClockIn", "Attendance · Clock in")]
    [InlineData("Leave.Approved", "Leave · Approved")]
    [InlineData("Settings.Update:Organization.Name", "Settings · Update · Organization · Name")]
    [InlineData("", "—")]
    [InlineData(null, "—")]
    public void HumanizeAction_formats_dotted_audit_actions(string? input, string expected)
    {
        Assert.Equal(expected, Ui.HumanizeAction(input));
    }

    [Theory]
    [InlineData("Organization.Name", "Organization name")]
    [InlineData("Security:AuthRateLimitPerMinute", "Security auth rate limit per minute")]
    [InlineData("", "—")]
    public void HumanizeKey_formats_configuration_keys(string? input, string expected)
    {
        Assert.Equal(expected, Ui.HumanizeKey(input));
    }

    [Fact]
    public void HumanizeMetadata_formats_json_objects_and_arrays()
    {
        Assert.Equal(
            "Employee ID: 42 · Is paid: Yes · Note: Annual leave",
            Ui.HumanizeMetadata("""{"EmployeeId":42,"IsPaid":true,"Note":"Annual leave"}"""));

        Assert.Equal(
            "Annual, Sick",
            Ui.HumanizeMetadata("""["Annual","Sick"]"""));
    }

    [Fact]
    public void HumanizeMetadata_formats_key_value_pairs()
    {
        Assert.Equal(
            "Employee number: EMP-0001 · Status: Active",
            Ui.HumanizeMetadata("EmployeeNumber=EMP-0001; Status=Active"));
    }

    [Fact]
    public void HumanizeMetadata_returns_plain_values_and_handles_invalid_json()
    {
        Assert.Equal("plain text", Ui.HumanizeMetadata("plain text"));
        Assert.Equal("{not json}", Ui.HumanizeMetadata("{not json}"));
        Assert.Equal("—", Ui.HumanizeMetadata(null));
        Assert.Equal("—", Ui.HumanizeMetadata("   "));
    }

    [Fact]
    public void HumanizeIdentifier_capitalizes_only_the_first_token()
    {
        Assert.Equal("Go to settings", Ui.HumanizeIdentifier("go to settings"));
        Assert.Equal("URL", Ui.HumanizeIdentifier("url"));
    }

    [Theory]
    [InlineData(-5, "is-0")]
    [InlineData(0, "is-0")]
    [InlineData(5, "is-0")]
    [InlineData(6, "is-10")]
    [InlineData(15, "is-20")]
    [InlineData(25, "is-30")]
    [InlineData(34, "is-40")]
    [InlineData(45, "is-50")]
    [InlineData(55, "is-60")]
    [InlineData(65, "is-70")]
    [InlineData(75, "is-80")]
    [InlineData(85, "is-90")]
    [InlineData(95, "is-100")]
    [InlineData(150, "is-100")]
    public void ProgressClass_maps_percentages_to_discrete_css_classes(int percent, string expected)
    {
        Assert.Equal(expected, Ui.ProgressClass(percent));
    }

    [Theory]
    [InlineData(0, "0 B")]
    [InlineData(512, "512 B")]
    [InlineData(1024, "1 KB")]
    [InlineData(1536, "1.5 KB")]
    [InlineData(1048576, "1 MB")]
    [InlineData(1073741824, "1 GB")]
    [InlineData(2199023255552, "2048 GB")]
    public void FileSize_formats_human_readable_sizes(long bytes, string expected)
    {
        Assert.Equal(expected, Ui.FileSize(bytes));
    }

    [Theory]
    [InlineData(null, "?")]
    [InlineData("", "?")]
    [InlineData("Prince", "P")]
    [InlineData("Ada Lovelace", "AL")]
    [InlineData("  Ada   Byron  ", "AB")]
    public void Initials_uses_at_most_two_name_parts(string? name, string expected)
    {
        Assert.Equal(expected, Ui.Initials(name));
    }

    [Fact]
    public void Badge_helpers_cover_every_status_value()
    {
        foreach (var status in Enum.GetValues<Emplyo.Domain.Enums.AttendanceStatus>())
            Assert.Contains("badge-status", Ui.AttendanceStatusBadge(status));
        foreach (var status in Enum.GetValues<Emplyo.Domain.Enums.TaskItemStatus>())
            Assert.Contains("badge-status", Ui.TaskStatusBadge(status));
        foreach (var status in Enum.GetValues<Emplyo.Domain.Enums.OffboardingStatus>())
            Assert.Contains("badge-status", Ui.OffboardingStatusBadge(status));
        foreach (var status in Enum.GetValues<Emplyo.Domain.Enums.LeaveRequestStatus>())
            Assert.Contains("badge-status", Ui.LeaveStatusBadge(status));
        foreach (var status in Enum.GetValues<Emplyo.Domain.Enums.EmploymentStatus>())
            Assert.Contains("badge-status", Ui.EmploymentStatusBadge(status));
        foreach (var outcome in Enum.GetValues<Emplyo.Domain.Enums.AuditOutcome>())
            Assert.Contains("badge-status", Ui.OutcomeBadge(outcome));
        Assert.Contains("is-active", Ui.ActiveBadge(true));
        Assert.Contains("is-inactive", Ui.ActiveBadge(false));
        Assert.Contains("is-published", Ui.PublishedBadge(true));
        Assert.Contains("is-draft", Ui.PublishedBadge(false));
    }
}
