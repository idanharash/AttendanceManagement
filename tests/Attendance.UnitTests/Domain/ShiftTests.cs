using Attendance.Domain;
using Attendance.Domain.Shifts;

namespace Attendance.UnitTests.Domain;

public sealed class ShiftTests
{
    private static readonly Guid TenantId = Guid.NewGuid();
    private static readonly Guid EmployeeId = Guid.NewGuid();
    private static readonly DateTime ClockIn = new(2026, 3, 29, 22, 0, 0, DateTimeKind.Utc);

    private static TimeReading Reading(DateTime utc) => new(utc, "TestSource");
    private static Shift OpenShift() => Shift.Open(TenantId, EmployeeId, Guid.NewGuid(), Reading(ClockIn));

    [Fact]
    public void Open_creates_an_open_shift_with_clock_in_fields_and_no_clock_out()
    {
        var requestId = Guid.NewGuid();

        var shift = Shift.Open(TenantId, EmployeeId, requestId, Reading(ClockIn));

        Assert.Equal(ShiftStatus.Open, shift.Status);
        Assert.Equal(TenantId, shift.TenantId);
        Assert.Equal(EmployeeId, shift.EmployeeId);
        Assert.Equal(ClockIn, shift.ClockInUtc);
        Assert.Equal("TestSource", shift.ClockInSource);
        Assert.Equal(requestId, shift.ClockInRequestId);
        Assert.Null(shift.ClockOutUtc);
        Assert.Null(shift.ClockOutSource);
        Assert.Null(shift.ClockOutRequestId);
    }

    [Theory]
    [InlineData(true, false, false)]
    [InlineData(false, true, false)]
    [InlineData(false, false, true)]
    public void Open_requires_tenant_employee_and_request_ids(bool emptyTenant, bool emptyEmployee, bool emptyRequest)
    {
        Assert.Throws<DomainException>(() => Shift.Open(
            emptyTenant ? Guid.Empty : TenantId,
            emptyEmployee ? Guid.Empty : EmployeeId,
            emptyRequest ? Guid.Empty : Guid.NewGuid(),
            Reading(ClockIn)));
    }

    [Theory]
    [InlineData(0)]      // clock-out at the same instant
    [InlineData(600)]    // ten-hour overnight shift
    public void ClockOut_closes_an_open_shift(int minutesLater)
    {
        var shift = OpenShift();
        var requestId = Guid.NewGuid();

        shift.ClockOut(requestId, Reading(ClockIn.AddMinutes(minutesLater)));

        Assert.Equal(ShiftStatus.Closed, shift.Status);
        Assert.Equal(ClockIn.AddMinutes(minutesLater), shift.ClockOutUtc);
        Assert.Equal("TestSource", shift.ClockOutSource);
        Assert.Equal(requestId, shift.ClockOutRequestId);
    }

    [Fact]
    public void ClockOut_earlier_than_clock_in_is_rejected()
    {
        var shift = OpenShift();

        Assert.Throws<DomainException>(() => shift.ClockOut(Guid.NewGuid(), Reading(ClockIn.AddSeconds(-1))));
        Assert.Equal(ShiftStatus.Open, shift.Status);
    }

    [Fact]
    public void MarkIncomplete_keeps_clock_out_empty()
    {
        var shift = OpenShift();

        shift.MarkIncomplete();

        Assert.Equal(ShiftStatus.Incomplete, shift.Status);
        Assert.Null(shift.ClockOutUtc);
        Assert.Null(shift.ClockOutRequestId);
    }

    public static TheoryData<string> NonOpenShifts => [nameof(ShiftStatus.Closed), nameof(ShiftStatus.Incomplete)];

    [Theory]
    [MemberData(nameof(NonOpenShifts))]
    public void Only_an_open_shift_can_be_clocked_out_or_marked_incomplete(string status)
    {
        var shift = OpenShift();
        if (status == nameof(ShiftStatus.Closed)) shift.ClockOut(Guid.NewGuid(), Reading(ClockIn.AddHours(1)));
        else shift.MarkIncomplete();

        Assert.Throws<DomainException>(() => shift.ClockOut(Guid.NewGuid(), Reading(ClockIn.AddHours(2))));
        Assert.Throws<DomainException>(shift.MarkIncomplete);
    }
}
