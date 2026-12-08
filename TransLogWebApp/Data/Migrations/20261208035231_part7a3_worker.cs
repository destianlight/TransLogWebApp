using System;
using Microsoft.EntityFrameworkCore.Migrations;

#nullable disable

namespace TransLogWebApp.Data.Migrations
{
    /// <inheritdoc />
    public partial class part7a3_worker : Migration
    {
        /// <inheritdoc />
        protected override void Up(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.CreateTable(
                name: "MediaAnalyses",
                columns: table => new
                {
                    Id = table.Column<long>(type: "bigint", nullable: false)
                        .Annotation("SqlServer:Identity", "1, 1"),
                    MediaId = table.Column<long>(type: "bigint", nullable: false),
                    CompanyId = table.Column<int>(type: "int", nullable: false),
                    IsCurrent = table.Column<bool>(type: "bit", nullable: false),
                    Kind = table.Column<string>(type: "nvarchar(20)", maxLength: 20, nullable: false),
                    DocType = table.Column<string>(type: "nvarchar(40)", maxLength: 40, nullable: true),
                    RouterConfidence = table.Column<double>(type: "float", nullable: true),
                    Confidence = table.Column<double>(type: "float", nullable: true),
                    Summary = table.Column<string>(type: "nvarchar(500)", maxLength: 500, nullable: true),
                    Description = table.Column<string>(type: "nvarchar(2000)", maxLength: 2000, nullable: true),
                    TopEventHint = table.Column<string>(type: "nvarchar(30)", maxLength: 30, nullable: true),
                    TopEventHintSource = table.Column<string>(type: "nvarchar(30)", maxLength: 30, nullable: true),
                    EventTime = table.Column<DateTime>(type: "datetime2", nullable: true),
                    EventPlace = table.Column<string>(type: "nvarchar(300)", maxLength: 300, nullable: true),
                    NeedsReview = table.Column<bool>(type: "bit", nullable: false),
                    ReviewReasons = table.Column<string>(type: "nvarchar(2000)", maxLength: 2000, nullable: true),
                    ResultJson = table.Column<string>(type: "nvarchar(max)", nullable: false),
                    AiProviderId = table.Column<int>(type: "int", nullable: true),
                    Model = table.Column<string>(type: "nvarchar(100)", maxLength: 100, nullable: true),
                    Prompts = table.Column<string>(type: "nvarchar(200)", maxLength: 200, nullable: true),
                    Calls = table.Column<int>(type: "int", nullable: false),
                    InputTokens = table.Column<int>(type: "int", nullable: false),
                    CachedTokens = table.Column<int>(type: "int", nullable: false),
                    OutputTokens = table.Column<int>(type: "int", nullable: false),
                    CostUsd = table.Column<decimal>(type: "decimal(18,8)", precision: 18, scale: 8, nullable: true),
                    CostZar = table.Column<decimal>(type: "decimal(18,8)", precision: 18, scale: 8, nullable: true),
                    DurationMs = table.Column<int>(type: "int", nullable: false),
                    CreatedAt = table.Column<DateTime>(type: "datetime2", nullable: false)
                },
                constraints: table =>
                {
                    table.PrimaryKey("PK_MediaAnalyses", x => x.Id);
                    table.ForeignKey(
                        name: "FK_MediaAnalyses_Media_MediaId",
                        column: x => x.MediaId,
                        principalTable: "Media",
                        principalColumn: "Id",
                        onDelete: ReferentialAction.Cascade);
                });

            migrationBuilder.CreateTable(
                name: "MediaJobs",
                columns: table => new
                {
                    Id = table.Column<long>(type: "bigint", nullable: false)
                        .Annotation("SqlServer:Identity", "1, 1"),
                    MediaId = table.Column<long>(type: "bigint", nullable: false),
                    JobType = table.Column<int>(type: "int", nullable: false),
                    State = table.Column<int>(type: "int", nullable: false),
                    CompanyId = table.Column<int>(type: "int", nullable: false),
                    CapturedAt = table.Column<DateTime>(type: "datetime2", nullable: false),
                    Tries = table.Column<int>(type: "int", nullable: false),
                    NextTryAt = table.Column<DateTime>(type: "datetime2", nullable: true),
                    LastError = table.Column<string>(type: "nvarchar(1000)", maxLength: 1000, nullable: true),
                    CreatedAt = table.Column<DateTime>(type: "datetime2", nullable: false),
                    StartedAt = table.Column<DateTime>(type: "datetime2", nullable: true),
                    FinishedAt = table.Column<DateTime>(type: "datetime2", nullable: true)
                },
                constraints: table =>
                {
                    table.PrimaryKey("PK_MediaJobs", x => x.Id);
                    table.ForeignKey(
                        name: "FK_MediaJobs_Media_MediaId",
                        column: x => x.MediaId,
                        principalTable: "Media",
                        principalColumn: "Id",
                        onDelete: ReferentialAction.Cascade);
                });

            migrationBuilder.CreateTable(
                name: "CheckAnswers",
                columns: table => new
                {
                    Id = table.Column<long>(type: "bigint", nullable: false)
                        .Annotation("SqlServer:Identity", "1, 1"),
                    MediaAnalysisId = table.Column<long>(type: "bigint", nullable: false),
                    MediaId = table.Column<long>(type: "bigint", nullable: false),
                    CompanyId = table.Column<int>(type: "int", nullable: false),
                    CompanyCheckId = table.Column<int>(type: "int", nullable: false),
                    Question = table.Column<string>(type: "nvarchar(200)", maxLength: 200, nullable: false),
                    Answer = table.Column<int>(type: "int", nullable: false)
                },
                constraints: table =>
                {
                    table.PrimaryKey("PK_CheckAnswers", x => x.Id);
                    table.ForeignKey(
                        name: "FK_CheckAnswers_CompanyChecks_CompanyCheckId",
                        column: x => x.CompanyCheckId,
                        principalTable: "CompanyChecks",
                        principalColumn: "Id",
                        onDelete: ReferentialAction.Restrict);
                    table.ForeignKey(
                        name: "FK_CheckAnswers_MediaAnalyses_MediaAnalysisId",
                        column: x => x.MediaAnalysisId,
                        principalTable: "MediaAnalyses",
                        principalColumn: "Id",
                        onDelete: ReferentialAction.Cascade);
                });

            migrationBuilder.CreateTable(
                name: "Documents",
                columns: table => new
                {
                    Id = table.Column<long>(type: "bigint", nullable: false)
                        .Annotation("SqlServer:Identity", "1, 1"),
                    MediaAnalysisId = table.Column<long>(type: "bigint", nullable: false),
                    MediaId = table.Column<long>(type: "bigint", nullable: false),
                    CompanyId = table.Column<int>(type: "int", nullable: false),
                    DocIndex = table.Column<int>(type: "int", nullable: false),
                    DocType = table.Column<string>(type: "nvarchar(40)", maxLength: 40, nullable: false),
                    DocumentTypeId = table.Column<int>(type: "int", nullable: true),
                    DefinitionVersion = table.Column<int>(type: "int", nullable: false),
                    VehicleId = table.Column<int>(type: "int", nullable: true),
                    DriverId = table.Column<int>(type: "int", nullable: false),
                    DocDate = table.Column<DateTime>(type: "datetime2", nullable: true),
                    Status = table.Column<int>(type: "int", nullable: false),
                    NeedsReview = table.Column<bool>(type: "bit", nullable: false),
                    ReviewReasons = table.Column<string>(type: "nvarchar(1000)", maxLength: 1000, nullable: true),
                    Confidence = table.Column<double>(type: "float", nullable: true),
                    Money1 = table.Column<decimal>(type: "decimal(18,2)", precision: 18, scale: 2, nullable: true),
                    Money2 = table.Column<decimal>(type: "decimal(18,2)", precision: 18, scale: 2, nullable: true),
                    Money3 = table.Column<decimal>(type: "decimal(18,2)", precision: 18, scale: 2, nullable: true),
                    Money4 = table.Column<decimal>(type: "decimal(18,2)", precision: 18, scale: 2, nullable: true),
                    Money5 = table.Column<decimal>(type: "decimal(18,2)", precision: 18, scale: 2, nullable: true),
                    Money6 = table.Column<decimal>(type: "decimal(18,2)", precision: 18, scale: 2, nullable: true),
                    Num1 = table.Column<decimal>(type: "decimal(18,3)", precision: 18, scale: 3, nullable: true),
                    Num2 = table.Column<decimal>(type: "decimal(18,3)", precision: 18, scale: 3, nullable: true),
                    Num3 = table.Column<decimal>(type: "decimal(18,3)", precision: 18, scale: 3, nullable: true),
                    Num4 = table.Column<decimal>(type: "decimal(18,3)", precision: 18, scale: 3, nullable: true),
                    Num5 = table.Column<decimal>(type: "decimal(18,3)", precision: 18, scale: 3, nullable: true),
                    Num6 = table.Column<decimal>(type: "decimal(18,3)", precision: 18, scale: 3, nullable: true),
                    Num7 = table.Column<decimal>(type: "decimal(18,3)", precision: 18, scale: 3, nullable: true),
                    Num8 = table.Column<decimal>(type: "decimal(18,3)", precision: 18, scale: 3, nullable: true),
                    Text1 = table.Column<string>(type: "nvarchar(200)", maxLength: 200, nullable: true),
                    Text2 = table.Column<string>(type: "nvarchar(200)", maxLength: 200, nullable: true),
                    Text3 = table.Column<string>(type: "nvarchar(200)", maxLength: 200, nullable: true),
                    Text4 = table.Column<string>(type: "nvarchar(200)", maxLength: 200, nullable: true),
                    Text5 = table.Column<string>(type: "nvarchar(200)", maxLength: 200, nullable: true),
                    Text6 = table.Column<string>(type: "nvarchar(200)", maxLength: 200, nullable: true),
                    Text7 = table.Column<string>(type: "nvarchar(200)", maxLength: 200, nullable: true),
                    Text8 = table.Column<string>(type: "nvarchar(200)", maxLength: 200, nullable: true),
                    Text9 = table.Column<string>(type: "nvarchar(200)", maxLength: 200, nullable: true),
                    Text10 = table.Column<string>(type: "nvarchar(200)", maxLength: 200, nullable: true),
                    Text11 = table.Column<string>(type: "nvarchar(200)", maxLength: 200, nullable: true),
                    Text12 = table.Column<string>(type: "nvarchar(200)", maxLength: 200, nullable: true),
                    Note1 = table.Column<string>(type: "nvarchar(1000)", maxLength: 1000, nullable: true),
                    Note2 = table.Column<string>(type: "nvarchar(1000)", maxLength: 1000, nullable: true),
                    Note3 = table.Column<string>(type: "nvarchar(1000)", maxLength: 1000, nullable: true),
                    Date1 = table.Column<DateTime>(type: "datetime2", nullable: true),
                    Date2 = table.Column<DateTime>(type: "datetime2", nullable: true),
                    Date3 = table.Column<DateTime>(type: "datetime2", nullable: true),
                    Date4 = table.Column<DateTime>(type: "datetime2", nullable: true),
                    Bool1 = table.Column<bool>(type: "bit", nullable: true),
                    Bool2 = table.Column<bool>(type: "bit", nullable: true),
                    Bool3 = table.Column<bool>(type: "bit", nullable: true),
                    Bool4 = table.Column<bool>(type: "bit", nullable: true),
                    ExtraJson = table.Column<string>(type: "nvarchar(max)", nullable: true),
                    CreatedAt = table.Column<DateTime>(type: "datetime2", nullable: false)
                },
                constraints: table =>
                {
                    table.PrimaryKey("PK_Documents", x => x.Id);
                    table.ForeignKey(
                        name: "FK_Documents_MediaAnalyses_MediaAnalysisId",
                        column: x => x.MediaAnalysisId,
                        principalTable: "MediaAnalyses",
                        principalColumn: "Id",
                        onDelete: ReferentialAction.Cascade);
                });

            migrationBuilder.CreateTable(
                name: "Readings",
                columns: table => new
                {
                    Id = table.Column<long>(type: "bigint", nullable: false)
                        .Annotation("SqlServer:Identity", "1, 1"),
                    MediaAnalysisId = table.Column<long>(type: "bigint", nullable: false),
                    MediaId = table.Column<long>(type: "bigint", nullable: false),
                    CompanyId = table.Column<int>(type: "int", nullable: false),
                    Seq = table.Column<int>(type: "int", nullable: false),
                    VehicleId = table.Column<int>(type: "int", nullable: true),
                    DriverId = table.Column<int>(type: "int", nullable: false),
                    ReadAt = table.Column<DateTime>(type: "datetime2", nullable: false),
                    ReadingType = table.Column<string>(type: "nvarchar(30)", maxLength: 30, nullable: false),
                    Value = table.Column<decimal>(type: "decimal(18,3)", precision: 18, scale: 3, nullable: true),
                    Unit = table.Column<string>(type: "nvarchar(10)", maxLength: 10, nullable: true),
                    RawText = table.Column<string>(type: "nvarchar(60)", maxLength: 60, nullable: true),
                    Confidence = table.Column<double>(type: "float", nullable: true),
                    Note = table.Column<string>(type: "nvarchar(500)", maxLength: 500, nullable: true),
                    Status = table.Column<int>(type: "int", nullable: false)
                },
                constraints: table =>
                {
                    table.PrimaryKey("PK_Readings", x => x.Id);
                    table.ForeignKey(
                        name: "FK_Readings_MediaAnalyses_MediaAnalysisId",
                        column: x => x.MediaAnalysisId,
                        principalTable: "MediaAnalyses",
                        principalColumn: "Id",
                        onDelete: ReferentialAction.Cascade);
                });

            migrationBuilder.CreateTable(
                name: "DocumentLines",
                columns: table => new
                {
                    Id = table.Column<long>(type: "bigint", nullable: false)
                        .Annotation("SqlServer:Identity", "1, 1"),
                    DocumentId = table.Column<long>(type: "bigint", nullable: false),
                    LineNo = table.Column<int>(type: "int", nullable: false),
                    Description = table.Column<string>(type: "nvarchar(300)", maxLength: 300, nullable: true),
                    Code = table.Column<string>(type: "nvarchar(60)", maxLength: 60, nullable: true),
                    Qty = table.Column<decimal>(type: "decimal(18,3)", precision: 18, scale: 3, nullable: true),
                    Unit = table.Column<string>(type: "nvarchar(20)", maxLength: 20, nullable: true),
                    UnitPrice = table.Column<decimal>(type: "decimal(18,4)", precision: 18, scale: 4, nullable: true),
                    Discount = table.Column<decimal>(type: "decimal(18,2)", precision: 18, scale: 2, nullable: true),
                    Vat = table.Column<decimal>(type: "decimal(18,2)", precision: 18, scale: 2, nullable: true),
                    LineTotal = table.Column<decimal>(type: "decimal(18,2)", precision: 18, scale: 2, nullable: true),
                    Category = table.Column<string>(type: "nvarchar(60)", maxLength: 60, nullable: true),
                    Note = table.Column<string>(type: "nvarchar(1000)", maxLength: 1000, nullable: true),
                    ExtraJson = table.Column<string>(type: "nvarchar(max)", nullable: true)
                },
                constraints: table =>
                {
                    table.PrimaryKey("PK_DocumentLines", x => x.Id);
                    table.ForeignKey(
                        name: "FK_DocumentLines_Documents_DocumentId",
                        column: x => x.DocumentId,
                        principalTable: "Documents",
                        principalColumn: "Id",
                        onDelete: ReferentialAction.Cascade);
                });

            migrationBuilder.CreateIndex(
                name: "IX_CheckAnswers_CompanyCheckId",
                table: "CheckAnswers",
                column: "CompanyCheckId");

            migrationBuilder.CreateIndex(
                name: "IX_CheckAnswers_MediaAnalysisId",
                table: "CheckAnswers",
                column: "MediaAnalysisId");

            migrationBuilder.CreateIndex(
                name: "IX_CheckAnswers_MediaId",
                table: "CheckAnswers",
                column: "MediaId");

            migrationBuilder.CreateIndex(
                name: "IX_DocumentLines_DocumentId_LineNo",
                table: "DocumentLines",
                columns: new[] { "DocumentId", "LineNo" });

            migrationBuilder.CreateIndex(
                name: "IX_Documents_CompanyId_DocType_DocDate",
                table: "Documents",
                columns: new[] { "CompanyId", "DocType", "DocDate" });

            migrationBuilder.CreateIndex(
                name: "IX_Documents_MediaAnalysisId",
                table: "Documents",
                column: "MediaAnalysisId");

            migrationBuilder.CreateIndex(
                name: "IX_Documents_MediaId",
                table: "Documents",
                column: "MediaId");

            migrationBuilder.CreateIndex(
                name: "IX_Documents_VehicleId",
                table: "Documents",
                column: "VehicleId");

            migrationBuilder.CreateIndex(
                name: "IX_MediaAnalyses_CompanyId_CreatedAt",
                table: "MediaAnalyses",
                columns: new[] { "CompanyId", "CreatedAt" });

            migrationBuilder.CreateIndex(
                name: "IX_MediaAnalyses_CreatedAt",
                table: "MediaAnalyses",
                column: "CreatedAt");

            migrationBuilder.CreateIndex(
                name: "IX_MediaAnalyses_Current",
                table: "MediaAnalyses",
                column: "MediaId",
                unique: true,
                filter: "[IsCurrent] = 1");

            migrationBuilder.CreateIndex(
                name: "IX_MediaJobs_CompanyId_State",
                table: "MediaJobs",
                columns: new[] { "CompanyId", "State" });

            migrationBuilder.CreateIndex(
                name: "IX_MediaJobs_MediaId_JobType",
                table: "MediaJobs",
                columns: new[] { "MediaId", "JobType" },
                unique: true);

            migrationBuilder.CreateIndex(
                name: "IX_MediaJobs_State_CapturedAt",
                table: "MediaJobs",
                columns: new[] { "State", "CapturedAt" });

            migrationBuilder.CreateIndex(
                name: "IX_Readings_MediaAnalysisId",
                table: "Readings",
                column: "MediaAnalysisId");

            migrationBuilder.CreateIndex(
                name: "IX_Readings_MediaId",
                table: "Readings",
                column: "MediaId");

            migrationBuilder.CreateIndex(
                name: "IX_Readings_VehicleId_ReadingType_ReadAt",
                table: "Readings",
                columns: new[] { "VehicleId", "ReadingType", "ReadAt" });
        }

        /// <inheritdoc />
        protected override void Down(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.DropTable(
                name: "CheckAnswers");

            migrationBuilder.DropTable(
                name: "DocumentLines");

            migrationBuilder.DropTable(
                name: "MediaJobs");

            migrationBuilder.DropTable(
                name: "Readings");

            migrationBuilder.DropTable(
                name: "Documents");

            migrationBuilder.DropTable(
                name: "MediaAnalyses");
        }
    }
}
