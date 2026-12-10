using Microsoft.EntityFrameworkCore.Migrations;

#nullable disable

namespace TransLogWebApp.Data.Migrations
{
    /// <inheritdoc />
    public partial class part10d_hash : Migration
    {
        /// <inheritdoc />
        protected override void Up(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.AddColumn<string>(
                name: "FileHash",
                table: "Media",
                type: "nvarchar(64)",
                maxLength: 64,
                nullable: true);

            migrationBuilder.AddColumn<string>(
                name: "SourceHash",
                table: "Media",
                type: "nvarchar(64)",
                maxLength: 64,
                nullable: true);

            migrationBuilder.CreateIndex(
                name: "IX_Media_CompanyId_FileHash",
                table: "Media",
                columns: new[] { "CompanyId", "FileHash" });

            migrationBuilder.CreateIndex(
                name: "IX_Media_CompanyId_SourceHash",
                table: "Media",
                columns: new[] { "CompanyId", "SourceHash" });
        }

        /// <inheritdoc />
        protected override void Down(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.DropIndex(
                name: "IX_Media_CompanyId_FileHash",
                table: "Media");

            migrationBuilder.DropIndex(
                name: "IX_Media_CompanyId_SourceHash",
                table: "Media");

            migrationBuilder.DropColumn(
                name: "FileHash",
                table: "Media");

            migrationBuilder.DropColumn(
                name: "SourceHash",
                table: "Media");
        }
    }
}
