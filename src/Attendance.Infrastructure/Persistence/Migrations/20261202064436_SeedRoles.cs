using System;
using Microsoft.EntityFrameworkCore.Migrations;

#nullable disable

#pragma warning disable CA1814 // Prefer jagged arrays over multidimensional

namespace Attendance.Infrastructure.Persistence.Migrations
{
    /// <inheritdoc />
    public partial class SeedRoles : Migration
    {
        /// <inheritdoc />
        protected override void Up(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.InsertData(
                table: "AspNetRoles",
                columns: new[] { "Id", "ConcurrencyStamp", "Name", "NormalizedName" },
                values: new object[,]
                {
                    { new Guid("6a1d4f0e-2b7c-4c3e-8f51-000000000001"), "6a1d4f0e-2b7c-4c3e-8f51-000000000001", "Employee", "EMPLOYEE" },
                    { new Guid("6a1d4f0e-2b7c-4c3e-8f51-000000000002"), "6a1d4f0e-2b7c-4c3e-8f51-000000000002", "CompanyAdmin", "COMPANYADMIN" }
                });
        }

        /// <inheritdoc />
        protected override void Down(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.DeleteData(
                table: "AspNetRoles",
                keyColumn: "Id",
                keyValue: new Guid("6a1d4f0e-2b7c-4c3e-8f51-000000000001"));

            migrationBuilder.DeleteData(
                table: "AspNetRoles",
                keyColumn: "Id",
                keyValue: new Guid("6a1d4f0e-2b7c-4c3e-8f51-000000000002"));
        }
    }
}
