using System;
using Microsoft.EntityFrameworkCore.Migrations;

#nullable disable

namespace Tidybox.Data.Migrations
{
    /// <inheritdoc />
    public partial class PreviewsAndUndo : Migration
    {
        /// <inheritdoc />
        protected override void Up(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.AddColumn<bool>(
                name: "CleanupPending",
                table: "Classifications",
                type: "INTEGER",
                nullable: false,
                defaultValue: false);

            migrationBuilder.AddColumn<string>(
                name: "BeforeJson",
                table: "ActionLogs",
                type: "TEXT",
                nullable: true);

            migrationBuilder.AddColumn<string>(
                name: "LabelPath",
                table: "ActionLogs",
                type: "TEXT",
                nullable: true);

            migrationBuilder.CreateTable(
                name: "AppFlags",
                columns: table => new
                {
                    Key = table.Column<string>(type: "TEXT", nullable: false)
                },
                constraints: table =>
                {
                    table.PrimaryKey("PK_AppFlags", x => x.Key);
                });

            migrationBuilder.CreateTable(
                name: "Previews",
                columns: table => new
                {
                    Id = table.Column<Guid>(type: "TEXT", nullable: false),
                    RuleId = table.Column<int>(type: "INTEGER", nullable: false),
                    MessageIdsJson = table.Column<string>(type: "TEXT", nullable: false),
                    CreatedAtUtc = table.Column<DateTime>(type: "TEXT", nullable: false),
                    ExpiresAtUtc = table.Column<DateTime>(type: "TEXT", nullable: false)
                },
                constraints: table =>
                {
                    table.PrimaryKey("PK_Previews", x => x.Id);
                    table.ForeignKey(
                        name: "FK_Previews_Rules_RuleId",
                        column: x => x.RuleId,
                        principalTable: "Rules",
                        principalColumn: "Id",
                        onDelete: ReferentialAction.Cascade);
                });

            migrationBuilder.CreateIndex(
                name: "IX_Previews_RuleId",
                table: "Previews",
                column: "RuleId");
        }

        /// <inheritdoc />
        protected override void Down(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.DropTable(
                name: "AppFlags");

            migrationBuilder.DropTable(
                name: "Previews");

            migrationBuilder.DropColumn(
                name: "CleanupPending",
                table: "Classifications");

            migrationBuilder.DropColumn(
                name: "BeforeJson",
                table: "ActionLogs");

            migrationBuilder.DropColumn(
                name: "LabelPath",
                table: "ActionLogs");
        }
    }
}
