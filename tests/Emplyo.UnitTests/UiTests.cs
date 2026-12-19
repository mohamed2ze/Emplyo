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
}
