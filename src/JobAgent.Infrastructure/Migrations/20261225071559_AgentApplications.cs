using Microsoft.EntityFrameworkCore.Migrations;

#nullable disable

namespace JobAgent.Infrastructure.Migrations
{
    /// <inheritdoc />
    public partial class AgentApplications : Migration
    {
        /// <inheritdoc />
        protected override void Up(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.AddColumn<bool>(
                name: "ByAgent",
                table: "Applications",
                type: "bit",
                nullable: false,
                defaultValue: false);
        }

        /// <inheritdoc />
        protected override void Down(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.DropColumn(
                name: "ByAgent",
                table: "Applications");
        }
    }
}
