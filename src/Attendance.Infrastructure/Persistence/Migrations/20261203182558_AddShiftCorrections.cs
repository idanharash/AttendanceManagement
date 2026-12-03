using System;
using Microsoft.EntityFrameworkCore.Migrations;

#nullable disable

namespace Attendance.Infrastructure.Persistence.Migrations
{
    /// <inheritdoc />
    public partial class AddShiftCorrections : Migration
    {
        /// <inheritdoc />
        protected override void Up(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.CreateTable(
                name: "ShiftCorrections",
                columns: table => new
                {
                    Id = table.Column<Guid>(type: "uniqueidentifier", nullable: false),
                    TenantId = table.Column<Guid>(type: "uniqueidentifier", nullable: false),
                    EmployeeId = table.Column<Guid>(type: "uniqueidentifier", nullable: false),
                    ShiftId = table.Column<Guid>(type: "uniqueidentifier", nullable: false),
                    CorrectedByUserId = table.Column<Guid>(type: "uniqueidentifier", nullable: false),
                    CorrectedAtUtc = table.Column<DateTime>(type: "datetime2(7)", precision: 7, nullable: false),
                    Reason = table.Column<string>(type: "nvarchar(500)", maxLength: 500, nullable: false),
                    PreviousStatus = table.Column<string>(type: "nvarchar(16)", maxLength: 16, nullable: false, collation: "Latin1_General_100_BIN2"),
                    PreviousClockInUtc = table.Column<DateTime>(type: "datetime2(7)", precision: 7, nullable: false),
                    PreviousClockInSource = table.Column<string>(type: "nvarchar(32)", maxLength: 32, nullable: false),
                    PreviousClockOutUtc = table.Column<DateTime>(type: "datetime2(7)", precision: 7, nullable: true),
                    PreviousClockOutSource = table.Column<string>(type: "nvarchar(32)", maxLength: 32, nullable: true),
                    ClockInUtc = table.Column<DateTime>(type: "datetime2(7)", precision: 7, nullable: false),
                    ClockOutUtc = table.Column<DateTime>(type: "datetime2(7)", precision: 7, nullable: false)
                },
                constraints: table =>
                {
                    table.PrimaryKey("PK_ShiftCorrections", x => x.Id);
                    table.CheckConstraint("CK_ShiftCorrections_ClockOutNotBeforeClockIn", "[ClockOutUtc] >= [ClockInUtc]");
                    table.CheckConstraint("CK_ShiftCorrections_PreviousStatus", "[PreviousStatus] IN (N'Closed', N'Incomplete')");
                    table.ForeignKey(
                        name: "FK_ShiftCorrections_AspNetUsers_TenantId_CorrectedByUserId",
                        columns: x => new { x.TenantId, x.CorrectedByUserId },
                        principalTable: "AspNetUsers",
                        principalColumns: new[] { "TenantId", "Id" },
                        onDelete: ReferentialAction.Restrict);
                    table.ForeignKey(
                        name: "FK_ShiftCorrections_Shifts_TenantId_EmployeeId_ShiftId",
                        columns: x => new { x.TenantId, x.EmployeeId, x.ShiftId },
                        principalTable: "Shifts",
                        principalColumns: new[] { "TenantId", "EmployeeId", "Id" });
                });

            migrationBuilder.CreateIndex(
                name: "IX_ShiftCorrections_TenantId_CorrectedByUserId",
                table: "ShiftCorrections",
                columns: new[] { "TenantId", "CorrectedByUserId" });

            migrationBuilder.CreateIndex(
                name: "IX_ShiftCorrections_TenantId_EmployeeId_ShiftId",
                table: "ShiftCorrections",
                columns: new[] { "TenantId", "EmployeeId", "ShiftId" });
        }

        /// <inheritdoc />
        protected override void Down(MigrationBuilder migrationBuilder)
        {
            // Dropping the table would silently delete the audit history (and the original values) of corrected shifts.
            // Stop instead; a backup must be restored to go back once corrections exist. EXEC: one batch in the idempotent script.
            migrationBuilder.Sql(
                "EXEC(N'IF EXISTS (SELECT 1 FROM [ShiftCorrections]) "
                + "THROW 50004, N''ShiftCorrections holds administrator corrections; rolling back would delete their audit history. Restore a backup instead.'', 1;');");

            migrationBuilder.DropTable(
                name: "ShiftCorrections");
        }
    }
}
