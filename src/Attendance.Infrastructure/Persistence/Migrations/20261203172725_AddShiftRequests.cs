using System;
using Microsoft.EntityFrameworkCore.Migrations;

#nullable disable

namespace Attendance.Infrastructure.Persistence.Migrations
{
    /// <inheritdoc />
    public partial class AddShiftRequests : Migration
    {
        /// <summary>
        /// Moves the request IDs from the two Shifts columns into ShiftRequests, the single source of request IDs.
        /// Runs in one transaction. It stops, changing nothing, if a request ID is stored for both operations of one
        /// employee (the old schema could not prevent that) or if the copy does not account for every stored ID.
        /// No attendance value is changed or deleted.
        /// </summary>
        protected override void Up(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.AddUniqueConstraint(
                name: "AK_Shifts_TenantId_EmployeeId_Id",
                table: "Shifts",
                columns: new[] { "TenantId", "EmployeeId", "Id" });

            migrationBuilder.CreateTable(
                name: "ShiftRequests",
                columns: table => new
                {
                    TenantId = table.Column<Guid>(type: "uniqueidentifier", nullable: false),
                    EmployeeId = table.Column<Guid>(type: "uniqueidentifier", nullable: false),
                    RequestId = table.Column<Guid>(type: "uniqueidentifier", nullable: false),
                    Operation = table.Column<string>(type: "nvarchar(16)", maxLength: 16, nullable: false, collation: "Latin1_General_100_BIN2"),
                    ShiftId = table.Column<Guid>(type: "uniqueidentifier", nullable: false)
                },
                constraints: table =>
                {
                    table.PrimaryKey("PK_ShiftRequests", x => new { x.TenantId, x.EmployeeId, x.RequestId });
                    table.CheckConstraint("CK_ShiftRequests_Operation", "[Operation] IN (N'ClockIn', N'ClockOut')");
                    table.ForeignKey(
                        name: "FK_ShiftRequests_Shifts_TenantId_EmployeeId_ShiftId",
                        columns: x => new { x.TenantId, x.EmployeeId, x.ShiftId },
                        principalTable: "Shifts",
                        principalColumns: new[] { "TenantId", "EmployeeId", "Id" },
                        onDelete: ReferentialAction.NoAction);
                });

            migrationBuilder.CreateIndex(
                name: "IX_ShiftRequests_TenantId_EmployeeId_ShiftId",
                table: "ShiftRequests",
                columns: new[] { "TenantId", "EmployeeId", "ShiftId" });

            migrationBuilder.CreateIndex(
                name: "UX_ShiftRequests_ShiftOperation",
                table: "ShiftRequests",
                columns: new[] { "ShiftId", "Operation" },
                unique: true);

            // 1. Conflicts: a request ID stored as a clock-in ID and as a clock-out ID of the same employee (on one
            //    shift or on two). Not resolved automatically: an operator decides, so no request ID is dropped silently.
            migrationBuilder.Sql(Exec("""
                DECLARE @conflicts int = (
                    SELECT COUNT(*) FROM Shifts i
                    JOIN Shifts o ON o.TenantId = i.TenantId AND o.EmployeeId = i.EmployeeId AND o.ClockOutRequestId = i.ClockInRequestId);
                IF @conflicts > 0
                BEGIN
                    DECLARE @message nvarchar(400) = CONCAT(N'AddShiftRequests stopped: ', @conflicts,
                        N' request ID(s) are stored as both a clock-in and a clock-out ID of the same employee. Nothing was changed. Resolve them before migrating.');
                    THROW 50001, @message, 1;
                END
                """));

            // 2. Copy every stored request ID with its operation and shift.
            migrationBuilder.Sql(Exec("""
                INSERT INTO ShiftRequests (TenantId, EmployeeId, RequestId, Operation, ShiftId)
                SELECT TenantId, EmployeeId, ClockInRequestId, N'ClockIn', Id FROM Shifts
                UNION ALL
                SELECT TenantId, EmployeeId, ClockOutRequestId, N'ClockOut', Id FROM Shifts WHERE ClockOutRequestId IS NOT NULL;
                """));

            // 3. Before anything is dropped: every stored request ID must have arrived.
            migrationBuilder.Sql(Exec("""
                DECLARE @expected int = (SELECT COUNT(*) + COUNT(ClockOutRequestId) FROM Shifts);
                DECLARE @copied int = (SELECT COUNT(*) FROM ShiftRequests);
                IF @copied <> @expected
                BEGIN
                    DECLARE @message nvarchar(400) = CONCAT(N'AddShiftRequests stopped: copied ', @copied, N' request IDs, expected ', @expected, N'. Nothing was changed.');
                    THROW 50002, @message, 1;
                END
                """));

            migrationBuilder.DropIndex(
                name: "UX_Shifts_ClockInRequestId",
                table: "Shifts");

            migrationBuilder.DropIndex(
                name: "UX_Shifts_ClockOutRequestId",
                table: "Shifts");

            migrationBuilder.DropCheckConstraint(
                name: "CK_Shifts_StatusMatchesClockOut",
                table: "Shifts");

            migrationBuilder.DropColumn(
                name: "ClockInRequestId",
                table: "Shifts");

            migrationBuilder.DropColumn(
                name: "ClockOutRequestId",
                table: "Shifts");

            migrationBuilder.AddCheckConstraint(
                name: "CK_Shifts_StatusMatchesClockOut",
                table: "Shifts",
                sql: "([Status] = N'Closed' AND [ClockOutUtc] IS NOT NULL AND [ClockOutSource] IS NOT NULL) OR ([Status] IN (N'Open', N'Incomplete') AND [ClockOutUtc] IS NULL AND [ClockOutSource] IS NULL)");
        }

        /// <summary>
        /// Restores the two Shifts columns from ShiftRequests. Possible only while every shift has its clock-in request
        /// and every closed shift its clock-out request, which the old schema required. A closed shift without a
        /// clock-out request (for example, closed by a later administrator correction) cannot be represented in the
        /// old schema: the rollback then stops and changes nothing; restore a backup instead.
        /// </summary>
        protected override void Down(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.Sql(Exec("""
                DECLARE @unrepresentable int = (
                    SELECT COUNT(*) FROM Shifts s
                    WHERE NOT EXISTS (SELECT 1 FROM ShiftRequests r WHERE r.ShiftId = s.Id AND r.Operation = N'ClockIn')
                       OR (s.Status = N'Closed' AND NOT EXISTS (SELECT 1 FROM ShiftRequests r WHERE r.ShiftId = s.Id AND r.Operation = N'ClockOut')));
                IF @unrepresentable > 0
                BEGIN
                    DECLARE @message nvarchar(400) = CONCAT(N'Rollback of AddShiftRequests stopped: ', @unrepresentable,
                        N' shift(s) lack the clock-in request, or are closed without a clock-out request, which the old schema cannot store. Nothing was changed.');
                    THROW 50003, @message, 1;
                END
                """));

            migrationBuilder.DropCheckConstraint(
                name: "CK_Shifts_StatusMatchesClockOut",
                table: "Shifts");

            migrationBuilder.AddColumn<Guid>(
                name: "ClockInRequestId",
                table: "Shifts",
                type: "uniqueidentifier",
                nullable: true);

            migrationBuilder.AddColumn<Guid>(
                name: "ClockOutRequestId",
                table: "Shifts",
                type: "uniqueidentifier",
                nullable: true);

            migrationBuilder.Sql(Exec("""
                UPDATE s SET
                    ClockInRequestId = (SELECT r.RequestId FROM ShiftRequests r WHERE r.ShiftId = s.Id AND r.Operation = N'ClockIn'),
                    ClockOutRequestId = (SELECT r.RequestId FROM ShiftRequests r WHERE r.ShiftId = s.Id AND r.Operation = N'ClockOut')
                FROM Shifts s;
                """));

            migrationBuilder.AlterColumn<Guid>(
                name: "ClockInRequestId",
                table: "Shifts",
                type: "uniqueidentifier",
                nullable: false,
                oldClrType: typeof(Guid),
                oldType: "uniqueidentifier",
                oldNullable: true);

            migrationBuilder.CreateIndex(
                name: "UX_Shifts_ClockInRequestId",
                table: "Shifts",
                columns: new[] { "TenantId", "EmployeeId", "ClockInRequestId" },
                unique: true);

            migrationBuilder.CreateIndex(
                name: "UX_Shifts_ClockOutRequestId",
                table: "Shifts",
                columns: new[] { "TenantId", "EmployeeId", "ClockOutRequestId" },
                unique: true,
                filter: "[ClockOutRequestId] IS NOT NULL");

            migrationBuilder.AddCheckConstraint(
                name: "CK_Shifts_StatusMatchesClockOut",
                table: "Shifts",
                sql: "([Status] = N'Closed' AND [ClockOutUtc] IS NOT NULL AND [ClockOutSource] IS NOT NULL AND [ClockOutRequestId] IS NOT NULL) OR ([Status] IN (N'Open', N'Incomplete') AND [ClockOutUtc] IS NULL AND [ClockOutSource] IS NULL AND [ClockOutRequestId] IS NULL)");

            migrationBuilder.DropTable(
                name: "ShiftRequests");

            migrationBuilder.DropUniqueConstraint(
                name: "AK_Shifts_TenantId_EmployeeId_Id",
                table: "Shifts");
        }

        // Custom SQL runs through EXEC: in the idempotent script (one batch for all migrations) each step then has its
        // own variable scope, and its references to the old columns are compiled only when the step actually runs.
        private static string Exec(string sql) => $"EXEC(N'{sql.Replace("'", "''", StringComparison.Ordinal)}');";
    }
}
