using System;
using Microsoft.EntityFrameworkCore.Migrations;

#nullable disable

namespace Tidybox.Data.Migrations
{
    /// <inheritdoc />
    public partial class Messages : Migration
    {
        /// <inheritdoc />
        protected override void Up(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.CreateTable(
                name: "Messages",
                columns: table => new
                {
                    Id = table.Column<long>(type: "INTEGER", nullable: false)
                        .Annotation("Sqlite:Autoincrement", true),
                    AccountId = table.Column<string>(type: "TEXT", nullable: false),
                    GmailId = table.Column<string>(type: "TEXT", nullable: false),
                    ThreadId = table.Column<string>(type: "TEXT", nullable: true),
                    FromAddress = table.Column<string>(type: "TEXT", nullable: true),
                    FromDomain = table.Column<string>(type: "TEXT", nullable: true),
                    Subject = table.Column<string>(type: "TEXT", nullable: true),
                    ListId = table.Column<string>(type: "TEXT", nullable: true),
                    HasUnsubscribe = table.Column<bool>(type: "INTEGER", nullable: false),
                    InternalDateUtc = table.Column<DateTime>(type: "TEXT", nullable: true),
                    LabelIdsJson = table.Column<string>(type: "TEXT", nullable: false),
                    IsInbound = table.Column<bool>(type: "INTEGER", nullable: false),
                    IsDeleted = table.Column<bool>(type: "INTEGER", nullable: false),
                    State = table.Column<string>(type: "TEXT", nullable: false)
                },
                constraints: table =>
                {
                    table.PrimaryKey("PK_Messages", x => x.Id);
                    table.ForeignKey(
                        name: "FK_Messages_Accounts_AccountId",
                        column: x => x.AccountId,
                        principalTable: "Accounts",
                        principalColumn: "Id",
                        onDelete: ReferentialAction.Cascade);
                });

            migrationBuilder.CreateIndex(
                name: "IX_Messages_AccountId_GmailId",
                table: "Messages",
                columns: new[] { "AccountId", "GmailId" },
                unique: true);

            migrationBuilder.CreateIndex(
                name: "IX_Messages_AccountId_InternalDateUtc",
                table: "Messages",
                columns: new[] { "AccountId", "InternalDateUtc" });

            migrationBuilder.CreateIndex(
                name: "IX_Messages_FromDomain",
                table: "Messages",
                column: "FromDomain");
        }

        /// <inheritdoc />
        protected override void Down(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.DropTable(
                name: "Messages");
        }
    }
}
