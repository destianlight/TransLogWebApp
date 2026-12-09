using System;
using Microsoft.EntityFrameworkCore.Migrations;

#nullable disable

namespace TransLogWebApp.Data.Migrations
{
    /// <inheritdoc />
    public partial class part9a_checks : Migration
    {
        /// <inheritdoc />
        protected override void Up(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.AddColumn<DateTime>(
                name: "ChecksAt",
                table: "Events",
                type: "datetime2",
                nullable: true);

            migrationBuilder.AddColumn<int>(
                name: "ChecksMissing",
                table: "Events",
                type: "int",
                nullable: false,
                defaultValue: 0);

            migrationBuilder.AddColumn<int>(
                name: "Kind",
                table: "CompanyChecks",
                type: "int",
                nullable: false,
                defaultValue: 0);

            migrationBuilder.AddColumn<int>(
                name: "NeedDocumentTypeId",
                table: "CompanyChecks",
                type: "int",
                nullable: true);

            migrationBuilder.AddColumn<int>(
                name: "NeedMediaKind",
                table: "CompanyChecks",
                type: "int",
                nullable: true);

            migrationBuilder.AddColumn<string>(
                name: "NeedReadingType",
                table: "CompanyChecks",
                type: "nvarchar(30)",
                maxLength: 30,
                nullable: true);

            migrationBuilder.CreateTable(
                name: "EventChecks",
                columns: table => new
                {
                    Id = table.Column<long>(type: "bigint", nullable: false)
                        .Annotation("SqlServer:Identity", "1, 1"),
                    EventId = table.Column<long>(type: "bigint", nullable: false),
                    CompanyCheckId = table.Column<int>(type: "int", nullable: false),
                    Status = table.Column<int>(type: "int", nullable: false),
                    MetByMediaId = table.Column<long>(type: "bigint", nullable: true),
                    Detail = table.Column<string>(type: "nvarchar(100)", maxLength: 100, nullable: true),
                    Office = table.Column<int>(type: "int", nullable: false),
                    OfficeNote = table.Column<string>(type: "nvarchar(300)", maxLength: 300, nullable: true),
                    OfficeByUserId = table.Column<int>(type: "int", nullable: true),
                    OfficeAt = table.Column<DateTime>(type: "datetime2", nullable: true),
                    CheckedAt = table.Column<DateTime>(type: "datetime2", nullable: false)
                },
                constraints: table =>
                {
                    table.PrimaryKey("PK_EventChecks", x => x.Id);
                    table.ForeignKey(
                        name: "FK_EventChecks_CompanyChecks_CompanyCheckId",
                        column: x => x.CompanyCheckId,
                        principalTable: "CompanyChecks",
                        principalColumn: "Id",
                        onDelete: ReferentialAction.Restrict);
                    table.ForeignKey(
                        name: "FK_EventChecks_Events_EventId",
                        column: x => x.EventId,
                        principalTable: "Events",
                        principalColumn: "Id",
                        onDelete: ReferentialAction.Cascade);
                });

            migrationBuilder.CreateIndex(
                name: "IX_Events_CompanyId_ChecksMissing",
                table: "Events",
                columns: new[] { "CompanyId", "ChecksMissing" });

            migrationBuilder.CreateIndex(
                name: "IX_CompanyChecks_NeedDocumentTypeId",
                table: "CompanyChecks",
                column: "NeedDocumentTypeId");

            migrationBuilder.AddCheckConstraint(
                name: "CK_CompanyChecks_EventKinds",
                table: "CompanyChecks",
                sql: "[Kind] = 0 OR [EventTypeId] IS NOT NULL");

            migrationBuilder.CreateIndex(
                name: "IX_EventChecks_CompanyCheckId",
                table: "EventChecks",
                column: "CompanyCheckId");

            migrationBuilder.CreateIndex(
                name: "IX_EventChecks_EventId_CompanyCheckId",
                table: "EventChecks",
                columns: new[] { "EventId", "CompanyCheckId" },
                unique: true);

            migrationBuilder.AddForeignKey(
                name: "FK_CompanyChecks_DocumentTypes_NeedDocumentTypeId",
                table: "CompanyChecks",
                column: "NeedDocumentTypeId",
                principalTable: "DocumentTypes",
                principalColumn: "Id",
                onDelete: ReferentialAction.Restrict);
        }

        /// <inheritdoc />
        protected override void Down(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.DropForeignKey(
                name: "FK_CompanyChecks_DocumentTypes_NeedDocumentTypeId",
                table: "CompanyChecks");

            migrationBuilder.DropTable(
                name: "EventChecks");

            migrationBuilder.DropIndex(
                name: "IX_Events_CompanyId_ChecksMissing",
                table: "Events");

            migrationBuilder.DropIndex(
                name: "IX_CompanyChecks_NeedDocumentTypeId",
                table: "CompanyChecks");

            migrationBuilder.DropCheckConstraint(
                name: "CK_CompanyChecks_EventKinds",
                table: "CompanyChecks");

            migrationBuilder.DropColumn(
                name: "ChecksAt",
                table: "Events");

            migrationBuilder.DropColumn(
                name: "ChecksMissing",
                table: "Events");

            migrationBuilder.DropColumn(
                name: "Kind",
                table: "CompanyChecks");

            migrationBuilder.DropColumn(
                name: "NeedDocumentTypeId",
                table: "CompanyChecks");

            migrationBuilder.DropColumn(
                name: "NeedMediaKind",
                table: "CompanyChecks");

            migrationBuilder.DropColumn(
                name: "NeedReadingType",
                table: "CompanyChecks");
        }
    }
}
