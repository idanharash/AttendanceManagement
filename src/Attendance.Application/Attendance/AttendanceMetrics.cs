using System.Diagnostics;
using System.Diagnostics.Metrics;
using Attendance.Application.Common;

namespace Attendance.Application.Attendance;

/// <summary>
/// Meter "Attendance.Clock": counter <c>attendance.operations</c> with two low-cardinality tags, the operation
/// (<c>clock_in</c>, <c>clock_out</c>) and the outcome (<c>created</c>, <c>replayed</c>, or the error code such as
/// <c>confirmation_required</c> or <c>time_unavailable</c>). Tenant and user are deliberately not tags: they would
/// create one time series per user.
/// </summary>
public sealed class AttendanceMetrics
{
    public const string MeterName = "Attendance.Clock";
    public const string ClockIn = "clock_in", ClockOut = "clock_out";
    public const string Created = "created", Replayed = "replayed";

    private readonly Counter<long> _operations;

    public AttendanceMetrics(IMeterFactory meterFactory)
    {
        var meter = meterFactory.Create(MeterName);
        _operations = meter.CreateCounter<long>("attendance.operations", description: "Clock-in and clock-out requests by outcome.");
    }

    public void Record(string operation, Result result, bool replayed)
    {
        var outcome = result.IsSuccess ? (replayed ? Replayed : Created) : result.Error!.Code;
        _operations.Add(1, new TagList { { "operation", operation }, { "outcome", outcome } });
    }
}
