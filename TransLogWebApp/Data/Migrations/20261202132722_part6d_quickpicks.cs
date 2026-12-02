using System;
using Microsoft.EntityFrameworkCore.Migrations;

#nullable disable

namespace TransLogWebApp.Data.Migrations
{
    /// <inheritdoc />
    public partial class part6d_quickpicks : Migration
    {
        /// <inheritdoc />
        protected override void Up(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.AddColumn<int>(
                name: "QuickPickId",
                table: "Media",
                type: "int",
                nullable: true);

            migrationBuilder.AddColumn<string>(
                name: "QuickPickText",
                table: "Media",
                type: "nvarchar(40)",
                maxLength: 40,
                nullable: true);

            migrationBuilder.CreateTable(
                name: "QuickPicks",
                columns: table => new
                {
                    Id = table.Column<int>(type: "int", nullable: false)
                        .Annotation("SqlServer:Identity", "1, 1"),
                    CompanyId = table.Column<int>(type: "int", nullable: false),
                    Kind = table.Column<int>(type: "int", nullable: false),
                    Text = table.Column<string>(type: "nvarchar(40)", maxLength: 40, nullable: false),
                    IsActive = table.Column<bool>(type: "bit", nullable: false),
                    CreatedAt = table.Column<DateTime>(type: "datetime2", nullable: false),
                    CreatedById = table.Column<int>(type: "int", nullable: true)
                },
                constraints: table =>
                {
                    table.PrimaryKey("PK_QuickPicks", x => x.Id);
                    table.ForeignKey(
                        name: "FK_QuickPicks_Companies_CompanyId",
                        column: x => x.CompanyId,
                        principalTable: "Companies",
                        principalColumn: "Id",
                        onDelete: ReferentialAction.Restrict);
                });

            migrationBuilder.CreateTable(
                name: "QuickPickUsages",
                columns: table => new
                {
                    QuickPickId = table.Column<int>(type: "int", nullable: false),
                    DriverId = table.Column<int>(type: "int", nullable: false),
                    Count = table.Column<int>(type: "int", nullable: false),
                    LastUsedAt = table.Column<DateTime>(type: "datetime2", nullable: false)
                },
                constraints: table =>
                {
                    table.PrimaryKey("PK_QuickPickUsages", x => new { x.QuickPickId, x.DriverId });
                    table.ForeignKey(
                        name: "FK_QuickPickUsages_QuickPicks_QuickPickId",
                        column: x => x.QuickPickId,
                        principalTable: "QuickPicks",
                        principalColumn: "Id",
                        onDelete: ReferentialAction.Cascade);
                });

            migrationBuilder.CreateIndex(
                name: "IX_Media_QuickPickId",
                table: "Media",
                column: "QuickPickId");

            migrationBuilder.CreateIndex(
                name: "IX_QuickPicks_CompanyId_Kind_Text",
                table: "QuickPicks",
                columns: new[] { "CompanyId", "Kind", "Text" },
                unique: true);

            migrationBuilder.CreateIndex(
                name: "IX_QuickPickUsages_DriverId",
                table: "QuickPickUsages",
                column: "DriverId");

            migrationBuilder.AddForeignKey(
                name: "FK_Media_QuickPicks_QuickPickId",
                table: "Media",
                column: "QuickPickId",
                principalTable: "QuickPicks",
                principalColumn: "Id",
                onDelete: ReferentialAction.Restrict);
        }

        /// <inheritdoc />
        protected override void Down(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.DropForeignKey(
                name: "FK_Media_QuickPicks_QuickPickId",
                table: "Media");

            migrationBuilder.DropTable(
                name: "QuickPickUsages");

            migrationBuilder.DropTable(
                name: "QuickPicks");

            migrationBuilder.DropIndex(
                name: "IX_Media_QuickPickId",
                table: "Media");

            migrationBuilder.DropColumn(
                name: "QuickPickId",
                table: "Media");

            migrationBuilder.DropColumn(
                name: "QuickPickText",
                table: "Media");
        }
    }
}
