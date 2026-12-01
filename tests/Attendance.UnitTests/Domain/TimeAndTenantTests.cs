using Attendance.Domain;
using Attendance.Domain.Shifts;
using Attendance.Domain.Tenants;

namespace Attendance.UnitTests.Domain;

public sealed class TimeAndTenantTests
{
    [Theory]
    [InlineData(DateTimeKind.Local)]
    [InlineData(DateTimeKind.Unspecified)]
    public void TimeReading_rejects_non_utc_instants(DateTimeKind kind)
    {
        var instant = new DateTime(2026, 12, 1, 8, 0, 0, kind);

        Assert.Throws<DomainException>(() => new TimeReading(instant, "TestSource"));
    }

    [Theory]
    [InlineData("")]
    [InlineData("   ")]
    [InlineData("a-source-name-longer-than-32-chars")]
    public void TimeReading_requires_a_short_source(string source)
    {
        var instant = new DateTime(2026, 12, 1, 8, 0, 0, DateTimeKind.Utc);

        Assert.Throws<DomainException>(() => new TimeReading(instant, source));
    }

    [Theory]
    [InlineData("Europe/Zurich")]
    [InlineData("America/New_York")]
    public void Tenant_accepts_iana_time_zones(string timeZoneId)
    {
        var tenant = new Tenant(Guid.NewGuid(), "Demo", timeZoneId);

        Assert.Equal(timeZoneId, tenant.TimeZoneId);
    }

    [Theory]
    [InlineData("")]
    [InlineData("Mars/Olympus_Mons")]
    [InlineData("W. Europe Standard Time")] // a Windows ID, not IANA
    public void Tenant_rejects_unknown_or_non_iana_time_zones(string timeZoneId)
    {
        Assert.Throws<DomainException>(() => new Tenant(Guid.NewGuid(), "Demo", timeZoneId));
    }
}
