using System;
using Microsoft.EntityFrameworkCore.Migrations;

#nullable disable

namespace TransLogWebApp.Data.Migrations
{
    /// <inheritdoc />
    public partial class gps1_log : Migration
    {
        /// <inheritdoc />
        protected override void Up(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.AddColumn<long>(
                name: "CaptureGpsFixId",
                table: "Media",
                type: "bigint",
                nullable: true);

            migrationBuilder.AddColumn<long>(
                name: "ExifGpsFixId",
                table: "Media",
                type: "bigint",
                nullable: true);

            migrationBuilder.CreateTable(
                name: "GpsFixes",
                columns: table => new
                {
                    Id = table.Column<long>(type: "bigint", nullable: false)
                        .Annotation("SqlServer:Identity", "1, 1"),
                    CompanyId = table.Column<int>(type: "int", nullable: false),
                    DriverId = table.Column<int>(type: "int", nullable: false),
                    VehicleId = table.Column<int>(type: "int", nullable: true),
                    Source = table.Column<int>(type: "int", nullable: false),
                    RecordedAt = table.Column<DateTime>(type: "datetime2", nullable: false),
                    ReceivedAt = table.Column<DateTime>(type: "datetime2", nullable: false),
                    Lat = table.Column<double>(type: "float", nullable: false),
                    Lng = table.Column<double>(type: "float", nullable: false),
                    Accuracy = table.Column<double>(type: "float", nullable: true),
                    Altitude = table.Column<double>(type: "float", nullable: true),
                    AltitudeAccuracy = table.Column<double>(type: "float", nullable: true),
                    Speed = table.Column<double>(type: "float", nullable: true),
                    Heading = table.Column<double>(type: "float", nullable: true),
                    MediaId = table.Column<long>(type: "bigint", nullable: true),
                    ClientFixId = table.Column<Guid>(type: "uniqueidentifier", nullable: true)
                },
                constraints: table =>
                {
                    table.PrimaryKey("PK_GpsFixes", x => x.Id);
                    table.ForeignKey(
                        name: "FK_GpsFixes_AspNetUsers_DriverId",
                        column: x => x.DriverId,
                        principalTable: "AspNetUsers",
                        principalColumn: "Id",
                        onDelete: ReferentialAction.Restrict);
                    table.ForeignKey(
                        name: "FK_GpsFixes_Vehicles_VehicleId",
                        column: x => x.VehicleId,
                        principalTable: "Vehicles",
                        principalColumn: "Id",
                        onDelete: ReferentialAction.Restrict);
                });

            migrationBuilder.CreateIndex(
                name: "IX_Media_CaptureGpsFixId",
                table: "Media",
                column: "CaptureGpsFixId");

            migrationBuilder.CreateIndex(
                name: "IX_Media_ExifGpsFixId",
                table: "Media",
                column: "ExifGpsFixId");

            migrationBuilder.CreateIndex(
                name: "IX_GpsFixes_CompanyId_RecordedAt",
                table: "GpsFixes",
                columns: new[] { "CompanyId", "RecordedAt" });

            migrationBuilder.CreateIndex(
                name: "IX_GpsFixes_DriverId_ClientFixId",
                table: "GpsFixes",
                columns: new[] { "DriverId", "ClientFixId" },
                unique: true,
                filter: "[ClientFixId] IS NOT NULL");

            migrationBuilder.CreateIndex(
                name: "IX_GpsFixes_DriverId_RecordedAt",
                table: "GpsFixes",
                columns: new[] { "DriverId", "RecordedAt" });

            migrationBuilder.CreateIndex(
                name: "IX_GpsFixes_MediaId",
                table: "GpsFixes",
                column: "MediaId");

            migrationBuilder.CreateIndex(
                name: "IX_GpsFixes_VehicleId_RecordedAt",
                table: "GpsFixes",
                columns: new[] { "VehicleId", "RecordedAt" });

            migrationBuilder.AddForeignKey(
                name: "FK_Media_GpsFixes_CaptureGpsFixId",
                table: "Media",
                column: "CaptureGpsFixId",
                principalTable: "GpsFixes",
                principalColumn: "Id",
                onDelete: ReferentialAction.Restrict);

            migrationBuilder.AddForeignKey(
                name: "FK_Media_GpsFixes_ExifGpsFixId",
                table: "Media",
                column: "ExifGpsFixId",
                principalTable: "GpsFixes",
                principalColumn: "Id",
                onDelete: ReferentialAction.Restrict);
        }

        /// <inheritdoc />
        protected override void Down(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.DropForeignKey(
                name: "FK_Media_GpsFixes_CaptureGpsFixId",
                table: "Media");

            migrationBuilder.DropForeignKey(
                name: "FK_Media_GpsFixes_ExifGpsFixId",
                table: "Media");

            migrationBuilder.DropTable(
                name: "GpsFixes");

            migrationBuilder.DropIndex(
                name: "IX_Media_CaptureGpsFixId",
                table: "Media");

            migrationBuilder.DropIndex(
                name: "IX_Media_ExifGpsFixId",
                table: "Media");

            migrationBuilder.DropColumn(
                name: "CaptureGpsFixId",
                table: "Media");

            migrationBuilder.DropColumn(
                name: "ExifGpsFixId",
                table: "Media");
        }
    }
}
