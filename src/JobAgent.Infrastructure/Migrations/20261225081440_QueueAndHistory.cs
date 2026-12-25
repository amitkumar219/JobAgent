using System;
using Microsoft.EntityFrameworkCore.Migrations;

#nullable disable

namespace JobAgent.Infrastructure.Migrations
{
    /// <inheritdoc />
    public partial class QueueAndHistory : Migration
    {
        /// <inheritdoc />
        protected override void Up(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.AddColumn<bool>(
                name: "AutoApprove",
                table: "Settings",
                type: "bit",
                nullable: false,
                defaultValue: false);

            migrationBuilder.AddColumn<bool>(
                name: "AutoQueue",
                table: "Settings",
                type: "bit",
                nullable: false,
                defaultValue: false);

            migrationBuilder.AddColumn<bool>(
                name: "AutoTailor",
                table: "Settings",
                type: "bit",
                nullable: false,
                defaultValue: false);

            migrationBuilder.AddColumn<bool>(
                name: "RunQueue",
                table: "Settings",
                type: "bit",
                nullable: false,
                defaultValue: false);

            migrationBuilder.AddColumn<bool>(
                name: "TrustSavedAnswers",
                table: "Settings",
                type: "bit",
                nullable: false,
                defaultValue: false);

            migrationBuilder.AddColumn<string>(
                name: "Address",
                table: "Profiles",
                type: "nvarchar(200)",
                maxLength: 200,
                nullable: false,
                defaultValue: "");

            migrationBuilder.AddColumn<string>(
                name: "EducationJson",
                table: "Profiles",
                type: "nvarchar(max)",
                maxLength: -1,
                nullable: false,
                defaultValue: "[]");

            migrationBuilder.AddColumn<string>(
                name: "LinkedIn",
                table: "Profiles",
                type: "nvarchar(200)",
                maxLength: 200,
                nullable: false,
                defaultValue: "");

            migrationBuilder.AddColumn<string>(
                name: "PostalCode",
                table: "Profiles",
                type: "nvarchar(200)",
                maxLength: 200,
                nullable: false,
                defaultValue: "");

            migrationBuilder.AddColumn<string>(
                name: "State",
                table: "Profiles",
                type: "nvarchar(200)",
                maxLength: 200,
                nullable: false,
                defaultValue: "");

            migrationBuilder.AddColumn<string>(
                name: "Website",
                table: "Profiles",
                type: "nvarchar(200)",
                maxLength: 200,
                nullable: false,
                defaultValue: "");

            migrationBuilder.AddColumn<string>(
                name: "WorkJson",
                table: "Profiles",
                type: "nvarchar(max)",
                maxLength: -1,
                nullable: false,
                defaultValue: "[]");

            migrationBuilder.AddColumn<int>(
                name: "Queue",
                table: "Jobs",
                type: "int",
                nullable: false,
                defaultValue: 0);

            migrationBuilder.AddColumn<string>(
                name: "QueueNote",
                table: "Jobs",
                type: "nvarchar(500)",
                maxLength: 500,
                nullable: false,
                defaultValue: "");

            migrationBuilder.AddColumn<DateTimeOffset>(
                name: "QueuedAt",
                table: "Jobs",
                type: "datetimeoffset",
                nullable: true);

            migrationBuilder.UpdateData(
                table: "Profiles",
                keyColumn: "Id",
                keyValue: 1,
                columns: new[] { "Address", "EducationJson", "LinkedIn", "PostalCode", "State", "Website", "WorkJson" },
                values: new object[] { "", "[]", "", "", "", "", "[]" });

            migrationBuilder.UpdateData(
                table: "Settings",
                keyColumn: "Id",
                keyValue: 1,
                columns: new[] { "AutoApprove", "AutoQueue", "AutoTailor", "RunQueue", "TrustSavedAnswers" },
                values: new object[] { false, false, false, false, false });

            migrationBuilder.CreateIndex(
                name: "IX_Jobs_Queue",
                table: "Jobs",
                column: "Queue");
        }

        /// <inheritdoc />
        protected override void Down(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.DropIndex(
                name: "IX_Jobs_Queue",
                table: "Jobs");

            migrationBuilder.DropColumn(
                name: "AutoApprove",
                table: "Settings");

            migrationBuilder.DropColumn(
                name: "AutoQueue",
                table: "Settings");

            migrationBuilder.DropColumn(
                name: "AutoTailor",
                table: "Settings");

            migrationBuilder.DropColumn(
                name: "RunQueue",
                table: "Settings");

            migrationBuilder.DropColumn(
                name: "TrustSavedAnswers",
                table: "Settings");

            migrationBuilder.DropColumn(
                name: "Address",
                table: "Profiles");

            migrationBuilder.DropColumn(
                name: "EducationJson",
                table: "Profiles");

            migrationBuilder.DropColumn(
                name: "LinkedIn",
                table: "Profiles");

            migrationBuilder.DropColumn(
                name: "PostalCode",
                table: "Profiles");

            migrationBuilder.DropColumn(
                name: "State",
                table: "Profiles");

            migrationBuilder.DropColumn(
                name: "Website",
                table: "Profiles");

            migrationBuilder.DropColumn(
                name: "WorkJson",
                table: "Profiles");

            migrationBuilder.DropColumn(
                name: "Queue",
                table: "Jobs");

            migrationBuilder.DropColumn(
                name: "QueueNote",
                table: "Jobs");

            migrationBuilder.DropColumn(
                name: "QueuedAt",
                table: "Jobs");
        }
    }
}
