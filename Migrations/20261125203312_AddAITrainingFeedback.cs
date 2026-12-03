using System;
using Microsoft.EntityFrameworkCore.Migrations;

#nullable disable

namespace backend.Migrations
{
    /// <inheritdoc />
    public partial class AddAITrainingFeedback : Migration
    {
        /// <inheritdoc />
        protected override void Up(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.CreateTable(
                name: "AITrainingConsents",
                schema: "qaenhancer",
                columns: table => new
                {
                    OrganizationId = table.Column<string>(type: "character varying(100)", maxLength: 100, nullable: false),
                    Enabled = table.Column<bool>(type: "boolean", nullable: false),
                    UpdatedAt = table.Column<DateTime>(type: "timestamp with time zone", nullable: false)
                },
                constraints: table =>
                {
                    table.PrimaryKey("PK_AITrainingConsents", x => x.OrganizationId);
                });

            migrationBuilder.CreateTable(
                name: "AITrainingFeedback",
                schema: "qaenhancer",
                columns: table => new
                {
                    Id = table.Column<Guid>(type: "uuid", nullable: false),
                    OrganizationId = table.Column<string>(type: "character varying(100)", maxLength: 100, nullable: false),
                    UserId = table.Column<string>(type: "text", nullable: false),
                    AnalysisType = table.Column<string>(type: "character varying(10)", maxLength: 10, nullable: false),
                    Input = table.Column<string>(type: "character varying(20000)", maxLength: 20000, nullable: false),
                    Language = table.Column<string>(type: "character varying(100)", maxLength: 100, nullable: true),
                    FindingJson = table.Column<string>(type: "character varying(10000)", maxLength: 10000, nullable: false),
                    Verdict = table.Column<string>(type: "character varying(20)", maxLength: 20, nullable: false),
                    Correction = table.Column<string>(type: "character varying(4000)", maxLength: 4000, nullable: true),
                    Model = table.Column<string>(type: "character varying(200)", maxLength: 200, nullable: false),
                    CreatedAt = table.Column<DateTime>(type: "timestamp with time zone", nullable: false)
                },
                constraints: table =>
                {
                    table.PrimaryKey("PK_AITrainingFeedback", x => x.Id);
                });

            migrationBuilder.CreateIndex(
                name: "IX_AITrainingFeedback_OrganizationId",
                schema: "qaenhancer",
                table: "AITrainingFeedback",
                column: "OrganizationId");
        }

        /// <inheritdoc />
        protected override void Down(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.DropTable(
                name: "AITrainingConsents",
                schema: "qaenhancer");

            migrationBuilder.DropTable(
                name: "AITrainingFeedback",
                schema: "qaenhancer");
        }
    }
}
