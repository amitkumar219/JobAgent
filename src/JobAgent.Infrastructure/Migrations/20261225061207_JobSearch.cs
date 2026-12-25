using System;
using Microsoft.EntityFrameworkCore.Migrations;

#nullable disable

#pragma warning disable CA1814 // Prefer jagged arrays over multidimensional

namespace JobAgent.Infrastructure.Migrations
{
    /// <inheritdoc />
    public partial class JobSearch : Migration
    {
        /// <inheritdoc />
        protected override void Up(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.CreateTable(
                name: "AlertSettings",
                columns: table => new
                {
                    Id = table.Column<int>(type: "int", nullable: false),
                    Enabled = table.Column<bool>(type: "bit", nullable: false),
                    Hour = table.Column<int>(type: "int", nullable: false),
                    SmtpHost = table.Column<string>(type: "nvarchar(200)", maxLength: 200, nullable: false),
                    SmtpPort = table.Column<int>(type: "int", nullable: false),
                    SmtpUser = table.Column<string>(type: "nvarchar(200)", maxLength: 200, nullable: false),
                    SendTo = table.Column<string>(type: "nvarchar(200)", maxLength: 200, nullable: false),
                    LastSentOn = table.Column<DateOnly>(type: "date", nullable: true)
                },
                constraints: table =>
                {
                    table.PrimaryKey("PK_AlertSettings", x => x.Id);
                });

            migrationBuilder.CreateTable(
                name: "SearchPreferences",
                columns: table => new
                {
                    Id = table.Column<int>(type: "int", nullable: false),
                    Titles = table.Column<string>(type: "nvarchar(1000)", maxLength: 1000, nullable: false),
                    Skills = table.Column<string>(type: "nvarchar(1000)", maxLength: 1000, nullable: false),
                    Locations = table.Column<string>(type: "nvarchar(1000)", maxLength: 1000, nullable: false),
                    ExcludeWords = table.Column<string>(type: "nvarchar(1000)", maxLength: 1000, nullable: false),
                    YearsExperience = table.Column<int>(type: "int", nullable: true),
                    MinScore = table.Column<int>(type: "int", nullable: false),
                    LastCheckedAt = table.Column<DateTimeOffset>(type: "datetimeoffset", nullable: true)
                },
                constraints: table =>
                {
                    table.PrimaryKey("PK_SearchPreferences", x => x.Id);
                });

            migrationBuilder.CreateTable(
                name: "Sources",
                columns: table => new
                {
                    Id = table.Column<int>(type: "int", nullable: false)
                        .Annotation("SqlServer:Identity", "1, 1"),
                    Name = table.Column<string>(type: "nvarchar(200)", maxLength: 200, nullable: false),
                    Feed = table.Column<int>(type: "int", nullable: false),
                    Token = table.Column<string>(type: "nvarchar(80)", maxLength: 80, nullable: false),
                    Enabled = table.Column<bool>(type: "bit", nullable: false),
                    LastError = table.Column<string>(type: "nvarchar(300)", maxLength: 300, nullable: true)
                },
                constraints: table =>
                {
                    table.PrimaryKey("PK_Sources", x => x.Id);
                });

            migrationBuilder.CreateTable(
                name: "Jobs",
                columns: table => new
                {
                    Id = table.Column<int>(type: "int", nullable: false)
                        .Annotation("SqlServer:Identity", "1, 1"),
                    SourceId = table.Column<int>(type: "int", nullable: false),
                    ExternalId = table.Column<string>(type: "nvarchar(100)", maxLength: 100, nullable: false),
                    Title = table.Column<string>(type: "nvarchar(300)", maxLength: 300, nullable: false),
                    Location = table.Column<string>(type: "nvarchar(300)", maxLength: 300, nullable: false),
                    Url = table.Column<string>(type: "nvarchar(1000)", maxLength: 1000, nullable: false),
                    Description = table.Column<string>(type: "nvarchar(max)", nullable: false),
                    PostedAt = table.Column<DateTimeOffset>(type: "datetimeoffset", nullable: true),
                    FirstSeenAt = table.Column<DateTimeOffset>(type: "datetimeoffset", nullable: false),
                    ClosedAt = table.Column<DateTimeOffset>(type: "datetimeoffset", nullable: true),
                    Score = table.Column<int>(type: "int", nullable: true),
                    Reasons = table.Column<string>(type: "nvarchar(1000)", maxLength: 1000, nullable: false),
                    Status = table.Column<int>(type: "int", nullable: false),
                    AlertedAt = table.Column<DateTimeOffset>(type: "datetimeoffset", nullable: true)
                },
                constraints: table =>
                {
                    table.PrimaryKey("PK_Jobs", x => x.Id);
                    table.ForeignKey(
                        name: "FK_Jobs_Sources_SourceId",
                        column: x => x.SourceId,
                        principalTable: "Sources",
                        principalColumn: "Id",
                        onDelete: ReferentialAction.Cascade);
                });

            migrationBuilder.InsertData(
                table: "AlertSettings",
                columns: new[] { "Id", "Enabled", "Hour", "LastSentOn", "SendTo", "SmtpHost", "SmtpPort", "SmtpUser" },
                values: new object[] { 1, false, 9, null, "", "smtp.gmail.com", 587, "" });

            migrationBuilder.InsertData(
                table: "SearchPreferences",
                columns: new[] { "Id", "ExcludeWords", "LastCheckedAt", "Locations", "MinScore", "Skills", "Titles", "YearsExperience" },
                values: new object[] { 1, "", null, "India", 60, "", "", null });

            migrationBuilder.InsertData(
                table: "Sources",
                columns: new[] { "Id", "Enabled", "Feed", "LastError", "Name", "Token" },
                values: new object[,]
                {
                    { 1, true, 1, null, "Paytm", "paytm" },
                    { 2, true, 1, null, "Meesho", "meesho" },
                    { 3, true, 1, null, "CRED", "cred" },
                    { 4, true, 0, null, "Groww", "groww" },
                    { 5, true, 0, null, "MongoDB", "mongodb" },
                    { 6, true, 0, null, "Databricks", "databricks" },
                    { 7, true, 0, null, "Stripe", "stripe" },
                    { 8, true, 0, null, "Rubrik", "rubrik" }
                });

            migrationBuilder.CreateIndex(
                name: "IX_Jobs_SourceId_ExternalId",
                table: "Jobs",
                columns: new[] { "SourceId", "ExternalId" },
                unique: true);

            migrationBuilder.CreateIndex(
                name: "IX_Jobs_Status_Score",
                table: "Jobs",
                columns: new[] { "Status", "Score" });

            migrationBuilder.CreateIndex(
                name: "IX_Sources_Feed_Token",
                table: "Sources",
                columns: new[] { "Feed", "Token" },
                unique: true);
        }

        /// <inheritdoc />
        protected override void Down(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.DropTable(
                name: "AlertSettings");

            migrationBuilder.DropTable(
                name: "Jobs");

            migrationBuilder.DropTable(
                name: "SearchPreferences");

            migrationBuilder.DropTable(
                name: "Sources");
        }
    }
}
