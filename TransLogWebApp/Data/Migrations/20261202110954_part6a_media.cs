using System;
using Microsoft.EntityFrameworkCore.Migrations;

#nullable disable

namespace TransLogWebApp.Data.Migrations
{
    /// <inheritdoc />
    public partial class part6a_media : Migration
    {
        /// <inheritdoc />
        protected override void Up(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.CreateTable(
                name: "Media",
                columns: table => new
                {
                    Id = table.Column<long>(type: "bigint", nullable: false)
                        .Annotation("SqlServer:Identity", "1, 1"),
                    CompanyId = table.Column<int>(type: "int", nullable: false),
                    DriverId = table.Column<int>(type: "int", nullable: false),
                    VehicleId = table.Column<int>(type: "int", nullable: true),
                    ClientId = table.Column<Guid>(type: "uniqueidentifier", nullable: false),
                    Kind = table.Column<int>(type: "int", nullable: false),
                    Source = table.Column<int>(type: "int", nullable: false),
                    FilePath = table.Column<string>(type: "nvarchar(200)", maxLength: 200, nullable: false),
                    ThumbPath = table.Column<string>(type: "nvarchar(200)", maxLength: 200, nullable: true),
                    ContentType = table.Column<string>(type: "nvarchar(50)", maxLength: 50, nullable: false),
                    Bytes = table.Column<long>(type: "bigint", nullable: false),
                    Width = table.Column<int>(type: "int", nullable: true),
                    Height = table.Column<int>(type: "int", nullable: true),
                    CapturedAt = table.Column<DateTime>(type: "datetime2", nullable: false),
                    CapturedLat = table.Column<double>(type: "float", nullable: true),
                    CapturedLng = table.Column<double>(type: "float", nullable: true),
                    GpsAccuracy = table.Column<double>(type: "float", nullable: true),
                    GpsAltitude = table.Column<double>(type: "float", nullable: true),
                    GpsAltitudeAccuracy = table.Column<double>(type: "float", nullable: true),
                    GpsHeading = table.Column<double>(type: "float", nullable: true),
                    GpsSpeed = table.Column<double>(type: "float", nullable: true),
                    GpsAt = table.Column<DateTime>(type: "datetime2", nullable: true),
                    ExifTime = table.Column<DateTime>(type: "datetime2", nullable: true),
                    ExifLat = table.Column<double>(type: "float", nullable: true),
                    ExifLng = table.Column<double>(type: "float", nullable: true),
                    UploadedAt = table.Column<DateTime>(type: "datetime2", nullable: false),
                    ContextText = table.Column<string>(type: "nvarchar(2000)", maxLength: 2000, nullable: true),
                    Status = table.Column<int>(type: "int", nullable: false),
                    AppVersion = table.Column<string>(type: "nvarchar(40)", maxLength: 40, nullable: true),
                    UploadKeyId = table.Column<int>(type: "int", nullable: true)
                },
                constraints: table =>
                {
                    table.PrimaryKey("PK_Media", x => x.Id);
                    table.ForeignKey(
                        name: "FK_Media_AspNetUsers_DriverId",
                        column: x => x.DriverId,
                        principalTable: "AspNetUsers",
                        principalColumn: "Id",
                        onDelete: ReferentialAction.Restrict);
                    table.ForeignKey(
                        name: "FK_Media_Vehicles_VehicleId",
                        column: x => x.VehicleId,
                        principalTable: "Vehicles",
                        principalColumn: "Id",
                        onDelete: ReferentialAction.Restrict);
                });

            migrationBuilder.CreateTable(
                name: "UploadKeys",
                columns: table => new
                {
                    Id = table.Column<int>(type: "int", nullable: false)
                        .Annotation("SqlServer:Identity", "1, 1"),
                    UserId = table.Column<int>(type: "int", nullable: false),
                    CompanyId = table.Column<int>(type: "int", nullable: false),
                    KeyHash = table.Column<string>(type: "nvarchar(64)", maxLength: 64, nullable: false),
                    CreatedAt = table.Column<DateTime>(type: "datetime2", nullable: false),
                    ExpiresAt = table.Column<DateTime>(type: "datetime2", nullable: false),
                    LastUsedAt = table.Column<DateTime>(type: "datetime2", nullable: true),
                    DeviceInfo = table.Column<string>(type: "nvarchar(300)", maxLength: 300, nullable: true)
                },
                constraints: table =>
                {
                    table.PrimaryKey("PK_UploadKeys", x => x.Id);
                    table.ForeignKey(
                        name: "FK_UploadKeys_AspNetUsers_UserId",
                        column: x => x.UserId,
                        principalTable: "AspNetUsers",
                        principalColumn: "Id",
                        onDelete: ReferentialAction.Cascade);
                });

            migrationBuilder.CreateIndex(
                name: "IX_Media_CompanyId_CapturedAt",
                table: "Media",
                columns: new[] { "CompanyId", "CapturedAt" });

            migrationBuilder.CreateIndex(
                name: "IX_Media_DriverId_ClientId",
                table: "Media",
                columns: new[] { "DriverId", "ClientId" },
                unique: true);

            migrationBuilder.CreateIndex(
                name: "IX_Media_VehicleId_CapturedAt",
                table: "Media",
                columns: new[] { "VehicleId", "CapturedAt" });

            migrationBuilder.CreateIndex(
                name: "IX_UploadKeys_KeyHash",
                table: "UploadKeys",
                column: "KeyHash",
                unique: true);

            migrationBuilder.CreateIndex(
                name: "IX_UploadKeys_UserId",
                table: "UploadKeys",
                column: "UserId");
        }

        /// <inheritdoc />
        protected override void Down(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.DropTable(
                name: "Media");

            migrationBuilder.DropTable(
                name: "UploadKeys");
        }
    }
}
