using Attendance.Application.Attendance;
using Attendance.Domain.Shifts;

namespace Attendance.UnitTests.Attendance;

public sealed class LocalTimeTests
{
    private static readonly TimeZoneInfo Zurich = LocalTime.FindZone("Europe/Zurich");
    private static readonly TimeZoneInfo NewYork = LocalTime.FindZone("America/New_York");

    private static DateTime Utc(int y, int m, int d, int h, int min = 0) => new(y, m, d, h, min, 0, DateTimeKind.Utc);

    [Theory]
    [InlineData(2026, 3, 29, 2026, 3, 28, 23)] // a DST day still starts at local midnight (+01:00)
    [InlineData(2026, 3, 30, 2026, 3, 29, 22)] // the day after starts at +02:00
    [InlineData(2026, 10, 25, 2026, 10, 24, 22)]
    [InlineData(2026, 10, 26, 2026, 10, 25, 23)]
    public void Start_of_a_Zurich_day_in_UTC(int y, int m, int d, int uy, int um, int ud, int uh) =>
        Assert.Equal(Utc(uy, um, ud, uh), LocalTime.StartOfDayUtc(new DateOnly(y, m, d), Zurich));

    [Fact]
    public void A_date_range_covers_whole_local_days_including_the_shorter_DST_day()
    {
        var (from, to) = LocalTime.DateRangeUtc(new DateOnly(2026, 3, 29), new DateOnly(2026, 3, 29), Zurich);

        Assert.Equal(TimeSpan.FromHours(23), to - from);
    }

    [Fact]
    public void A_day_whose_midnight_does_not_exist_starts_at_the_first_valid_local_time()
    {
        // Chile (America/Santiago) moves its clock from 00:00 to 01:00 on 2026-09-06.
        var santiago = LocalTime.FindZone("America/Santiago");

        var start = LocalTime.StartOfDayUtc(new DateOnly(2026, 9, 6), santiago);

        Assert.Equal(new DateTimeOffset(2026, 9, 6, 1, 0, 0, TimeSpan.FromHours(-3)), LocalTime.ToLocal(start, santiago));
    }

    [Fact]
    public void Local_time_carries_the_offset_valid_at_that_instant()
    {
        Assert.Equal(TimeSpan.FromHours(-4), LocalTime.ToLocal(Utc(2026, 11, 1, 5, 30), NewYork).Offset); // 01:30 EDT
        Assert.Equal(TimeSpan.FromHours(-5), LocalTime.ToLocal(Utc(2026, 11, 1, 6, 30), NewYork).Offset); // 01:30 EST
    }

    [Fact]
    public void Only_a_closed_shift_has_a_duration()
    {
        var shift = Shift.Open(Guid.NewGuid(), Guid.NewGuid(), Guid.NewGuid(), new TimeReading(Utc(2026, 10, 24, 20), "p"));
        Assert.Null(ShiftView.From(shift, Zurich).Duration);

        shift.ClockOut(Guid.NewGuid(), new TimeReading(Utc(2026, 10, 25, 5), "p"));
        Assert.Equal(TimeSpan.FromHours(9), ShiftView.From(shift, Zurich).Duration);
    }

    // A local wall time entered by an administrator: converted only when it exists exactly once.
    [Theory]
    [InlineData("Europe/Zurich", "2026-03-29T01:59", "2026-03-29T00:59")]
    [InlineData("Europe/Zurich", "2026-03-29T03:00", "2026-03-29T01:00")]
    [InlineData("Europe/Zurich", "2026-10-25T01:59", "2026-10-24T23:59")]
    [InlineData("Europe/Zurich", "2026-10-25T03:00", "2026-10-25T02:00")]
    [InlineData("America/New_York", "2026-03-08T03:00", "2026-03-08T07:00")]
    [InlineData("America/New_York", "2026-11-01T02:00", "2026-11-01T07:00")]
    [InlineData("Europe/Zurich", "2026-03-29T02:30", null)] // skipped (02:00 -> 03:00)
    [InlineData("Europe/Zurich", "2026-10-25T02:30", null)] // repeated (03:00 -> 02:00)
    [InlineData("America/New_York", "2026-03-08T02:30", null)]
    [InlineData("America/New_York", "2026-11-01T01:30", null)]
    public void A_local_wall_time_is_converted_only_when_it_is_unambiguous(string zone, string local, string? utc) =>
        Assert.Equal(
            utc is null ? null : DateTime.SpecifyKind(DateTime.Parse(utc, System.Globalization.CultureInfo.InvariantCulture), DateTimeKind.Utc),
            LocalTime.ToUtcIfUnambiguous(DateTime.Parse(local, System.Globalization.CultureInfo.InvariantCulture), LocalTime.FindZone(zone)));
}
