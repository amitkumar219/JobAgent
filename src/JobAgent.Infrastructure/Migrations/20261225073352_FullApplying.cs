using System;
using Microsoft.EntityFrameworkCore.Migrations;

#nullable disable

#pragma warning disable CA1814 // Prefer jagged arrays over multidimensional

namespace JobAgent.Infrastructure.Migrations
{
    /// <inheritdoc />
    public partial class FullApplying : Migration
    {
        /// <inheritdoc />
        protected override void Up(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.AlterColumn<string>(
                name: "Token",
                table: "Sources",
                type: "nvarchar(140)",
                maxLength: 140,
                nullable: false,
                oldClrType: typeof(string),
                oldType: "nvarchar(80)",
                oldMaxLength: 80);

            migrationBuilder.AddColumn<double>(
                name: "LearnedQuality",
                table: "SearchPreferences",
                type: "float",
                nullable: true);

            migrationBuilder.AddColumn<DateTimeOffset>(
                name: "SubmitPressedAt",
                table: "Jobs",
                type: "datetimeoffset",
                nullable: true);

            migrationBuilder.AddColumn<bool>(
                name: "Desktop",
                table: "AlertSettings",
                type: "bit",
                nullable: false,
                defaultValue: false);

            migrationBuilder.AddColumn<bool>(
                name: "Registered",
                table: "Accounts",
                type: "bit",
                nullable: false,
                // Logins saved before this version belong to accounts that already exist.
                defaultValue: true);

            migrationBuilder.UpdateData(
                table: "AlertSettings",
                keyColumn: "Id",
                keyValue: 1,
                column: "Desktop",
                value: true);

            migrationBuilder.UpdateData(
                table: "SearchPreferences",
                keyColumn: "Id",
                keyValue: 1,
                column: "LearnedQuality",
                value: null);

            migrationBuilder.InsertData(
                table: "Sources",
                columns: new[] { "Id", "Enabled", "Feed", "LastError", "Name", "Token" },
                values: new object[,]
                {
                    { 9, true, 2, null, "NVIDIA", "nvidia.wd5/NVIDIAExternalCareerSite" },
                    { 10, true, 2, null, "Salesforce", "salesforce.wd12/External_Career_Site" },
                    { 11, true, 2, null, "Adobe", "adobe.wd5/external_experienced" },
                    { 12, true, 2, null, "Mastercard", "mastercard.wd1/CorporateCareers" },
                    { 13, true, 4, null, "Bosch", "BoschGroup" }
                });
        }

        /// <inheritdoc />
        protected override void Down(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.DeleteData(
                table: "Sources",
                keyColumn: "Id",
                keyValue: 9);

            migrationBuilder.DeleteData(
                table: "Sources",
                keyColumn: "Id",
                keyValue: 10);

            migrationBuilder.DeleteData(
                table: "Sources",
                keyColumn: "Id",
                keyValue: 11);

            migrationBuilder.DeleteData(
                table: "Sources",
                keyColumn: "Id",
                keyValue: 12);

            migrationBuilder.DeleteData(
                table: "Sources",
                keyColumn: "Id",
                keyValue: 13);

            migrationBuilder.DropColumn(
                name: "LearnedQuality",
                table: "SearchPreferences");

            migrationBuilder.DropColumn(
                name: "SubmitPressedAt",
                table: "Jobs");

            migrationBuilder.DropColumn(
                name: "Desktop",
                table: "AlertSettings");

            migrationBuilder.DropColumn(
                name: "Registered",
                table: "Accounts");

            migrationBuilder.AlterColumn<string>(
                name: "Token",
                table: "Sources",
                type: "nvarchar(80)",
                maxLength: 80,
                nullable: false,
                oldClrType: typeof(string),
                oldType: "nvarchar(140)",
                oldMaxLength: 140);
        }
    }
}
