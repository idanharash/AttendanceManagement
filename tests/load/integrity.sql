-- Database integrity after a load-test run. Every line is "name|value"; the runner compares the values.
-- $(Group) is 's' (steady) or 'c' (contention); only the employees that run created are counted.
SET NOCOUNT ON;

WITH LoadEmployees AS (
    SELECT Id, TenantId FROM dbo.AspNetUsers WHERE Email LIKE 'load-$(Group)-$(RunId)-%'
), LoadShifts AS (
    SELECT s.* FROM dbo.Shifts s JOIN LoadEmployees e ON e.Id = s.EmployeeId
)
SELECT 'employees', COUNT(*) FROM LoadEmployees
UNION ALL SELECT 'clock_ins', COUNT(*) FROM LoadShifts
UNION ALL SELECT 'clock_outs', COUNT(*) FROM LoadShifts WHERE ClockOutUtc IS NOT NULL
UNION ALL SELECT 'employees_with_more_than_one_open_shift', COUNT(*) FROM (
    SELECT EmployeeId FROM LoadShifts WHERE Status = 'Open' GROUP BY EmployeeId HAVING COUNT(*) > 1) x
UNION ALL SELECT 'duplicate_clock_in_request_ids', COUNT(*) FROM (
    SELECT ClockInRequestId FROM LoadShifts GROUP BY TenantId, EmployeeId, ClockInRequestId HAVING COUNT(*) > 1) x
UNION ALL SELECT 'duplicate_clock_out_request_ids', COUNT(*) FROM (
    SELECT ClockOutRequestId FROM LoadShifts WHERE ClockOutRequestId IS NOT NULL
    GROUP BY TenantId, EmployeeId, ClockOutRequestId HAVING COUNT(*) > 1) x
UNION ALL SELECT 'clock_out_before_clock_in', COUNT(*) FROM LoadShifts WHERE ClockOutUtc < ClockInUtc
UNION ALL SELECT 'overlapping_shifts', COUNT(*) FROM LoadShifts a JOIN LoadShifts b
    ON a.EmployeeId = b.EmployeeId AND a.Id < b.Id
   AND a.ClockInUtc < COALESCE(b.ClockOutUtc, '9999-12-31') AND b.ClockInUtc < COALESCE(a.ClockOutUtc, '9999-12-31')
   AND a.Status <> 'Incomplete' AND b.Status <> 'Incomplete'
UNION ALL SELECT 'shifts_in_another_tenant_than_their_employee', COUNT(*) FROM LoadShifts s JOIN LoadEmployees e ON e.Id = s.EmployeeId
    WHERE s.TenantId <> e.TenantId
UNION ALL SELECT 'shifts_not_from_the_stub_provider', COUNT(*) FROM LoadShifts
    WHERE ClockInSource <> 'ipgeolocation.io' OR (ClockOutSource IS NOT NULL AND ClockOutSource <> 'ipgeolocation.io');
