using Microsoft.EntityFrameworkCore.Migrations;

#nullable disable

namespace Job.Api.Data.Migrations
{
    /// <inheritdoc />
    public partial class AddRequiredExperienceYears : Migration
    {
        /// <inheritdoc />
        protected override void Up(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.AddColumn<int>(
                name: "RequiredExperienceYears",
                table: "Jobs",
                type: "int",
                nullable: false,
                defaultValue: 0);
        }

        /// <inheritdoc />
        protected override void Down(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.DropColumn(
                name: "RequiredExperienceYears",
                table: "Jobs");
        }
    }
}
