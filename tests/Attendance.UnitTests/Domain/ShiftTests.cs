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
        Assert.Null(shift.ClockOutUtc);
        Assert.Null(shift.ClockOutSource);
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

    // ---------- Administrator correction ----------

    private static readonly Guid AdminId = Guid.NewGuid();
    private static readonly DateTime Now = ClockIn.AddDays(2);

    private static Shift ClosedShift()
    {
        var shift = OpenShift();
        shift.ClockOut(Guid.NewGuid(), Reading(ClockIn.AddHours(8)));
        return shift;
    }

    private static Shift IncompleteShift()
    {
        var shift = OpenShift();
        shift.MarkIncomplete();
        return shift;
    }

    [Fact]
    public void Correcting_an_incomplete_shift_closes_it_with_both_times_marked_as_corrected_where_changed()
    {
        var shift = IncompleteShift();

        shift.Correct(AdminId, Now, "Forgot to clock out", ClockIn, ClockIn.AddHours(9));

        Assert.Equal(ShiftStatus.Closed, shift.Status);
        Assert.Equal(ClockIn, shift.ClockInUtc);
        Assert.Equal("TestSource", shift.ClockInSource); // unchanged: keeps its external source
        Assert.Equal(ClockIn.AddHours(9), shift.ClockOutUtc);
        Assert.Equal(Shift.CorrectionSource, shift.ClockOutSource);
    }

    [Fact]
    public void Correcting_a_closed_shift_marks_only_the_changed_time()
    {
        var shift = ClosedShift();

        shift.Correct(AdminId, Now, "Started earlier", ClockIn.AddHours(-1), ClockIn.AddHours(8));

        Assert.Equal((ClockIn.AddHours(-1), Shift.CorrectionSource), (shift.ClockInUtc, shift.ClockInSource));
        Assert.Equal((ClockIn.AddHours(8), "TestSource"), (shift.ClockOutUtc!.Value, shift.ClockOutSource));
    }

    public enum InvalidCorrection { OpenShift, NoAdmin, NoReason, LongReason, OutBeforeIn, Future, NotUtc, NoChange }

    [Theory]
    [InlineData(InvalidCorrection.OpenShift)]
    [InlineData(InvalidCorrection.NoAdmin)]
    [InlineData(InvalidCorrection.NoReason)]
    [InlineData(InvalidCorrection.LongReason)]
    [InlineData(InvalidCorrection.OutBeforeIn)]
    [InlineData(InvalidCorrection.Future)]
    [InlineData(InvalidCorrection.NotUtc)]
    [InlineData(InvalidCorrection.NoChange)]
    public void An_invalid_correction_is_rejected_and_changes_nothing(InvalidCorrection invalid)
    {
        var shift = invalid == InvalidCorrection.OpenShift ? OpenShift() : ClosedShift();
        var before = (shift.Status, shift.ClockInUtc, shift.ClockInSource, shift.ClockOutUtc, shift.ClockOutSource);
        var (admin, reason, clockIn, clockOut) = (AdminId, "Reason", ClockIn.AddHours(-1), ClockIn.AddHours(8));
        switch (invalid)
        {
            case InvalidCorrection.NoAdmin: admin = Guid.Empty; break;
            case InvalidCorrection.NoReason: reason = " "; break;
            case InvalidCorrection.LongReason: reason = new string('x', ShiftCorrection.ReasonMaxLength + 1); break;
            case InvalidCorrection.OutBeforeIn: clockOut = clockIn.AddMinutes(-1); break;
            case InvalidCorrection.Future: clockOut = Now.AddMinutes(1); break;
            case InvalidCorrection.NotUtc: clockIn = DateTime.SpecifyKind(clockIn, DateTimeKind.Unspecified); break;
            case InvalidCorrection.NoChange: (clockIn, clockOut) = (ClockIn, ClockIn.AddHours(8)); break;
        }

        Assert.Throws<DomainException>(() => shift.Correct(admin, Now, reason, clockIn, clockOut));

        Assert.Equal(before, (shift.Status, shift.ClockInUtc, shift.ClockInSource, shift.ClockOutUtc, shift.ClockOutSource));
    }
}
