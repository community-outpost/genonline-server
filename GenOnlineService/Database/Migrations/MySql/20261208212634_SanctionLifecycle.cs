using System;
using Microsoft.EntityFrameworkCore.Metadata;
using Microsoft.EntityFrameworkCore.Migrations;

#nullable disable

namespace GenOnlineService.Migrations.MySql
{
    /// <inheritdoc />
    public partial class SanctionLifecycle : Migration
    {
        /// <inheritdoc />
        protected override void Up(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.AddColumn<DateTime>(
                name: "acknowledged_at",
                table: "sanctions",
                type: "datetime(6)",
                nullable: true);

            migrationBuilder.AddColumn<long>(
                name: "offence_id",
                table: "sanctions",
                type: "bigint",
                nullable: true);

            migrationBuilder.AddColumn<long>(
                name: "replaces_id",
                table: "sanctions",
                type: "bigint",
                nullable: true);

            migrationBuilder.CreateTable(
                name: "sanction_offences",
                columns: table => new
                {
                    id = table.Column<long>(type: "bigint", nullable: false)
                        .Annotation("MySql:ValueGenerationStrategy", MySqlValueGenerationStrategy.IdentityColumn),
                    code = table.Column<string>(type: "varchar(32)", maxLength: 32, nullable: false)
                        .Annotation("MySql:CharSet", "utf8mb4"),
                    title = table.Column<string>(type: "varchar(64)", maxLength: 64, nullable: false)
                        .Annotation("MySql:CharSet", "utf8mb4"),
                    player_text = table.Column<string>(type: "varchar(512)", maxLength: 512, nullable: false)
                        .Annotation("MySql:CharSet", "utf8mb4"),
                    ladder = table.Column<string>(type: "json", nullable: false),
                    lookback_days = table.Column<int>(type: "int", nullable: false),
                    position = table.Column<int>(type: "int", nullable: false),
                    enabled = table.Column<bool>(type: "tinyint(1)", nullable: false)
                },
                constraints: table =>
                {
                    table.PrimaryKey("PK_sanction_offences", x => x.id);
                })
                .Annotation("MySql:CharSet", "utf8mb4");

            migrationBuilder.CreateIndex(
                name: "ix_sanctions_offence",
                table: "sanctions",
                column: "offence_id");

            migrationBuilder.CreateIndex(
                name: "IX_sanctions_replaces_id",
                table: "sanctions",
                column: "replaces_id");

            migrationBuilder.CreateIndex(
                name: "ux_sanction_offences_code",
                table: "sanction_offences",
                column: "code",
                unique: true);

            migrationBuilder.AddForeignKey(
                name: "FK_sanctions_sanctions_replaces_id",
                table: "sanctions",
                column: "replaces_id",
                principalTable: "sanctions",
                principalColumn: "id",
                onDelete: ReferentialAction.SetNull);

            migrationBuilder.AddForeignKey(
                name: "fk_sanctions_offence",
                table: "sanctions",
                column: "offence_id",
                principalTable: "sanction_offences",
                principalColumn: "id",
                onDelete: ReferentialAction.Restrict);

            // the roles that may give any ban may also manage the offences and their ladders
            migrationBuilder.Sql("INSERT INTO role_permissions (role, permission) SELECT role, 'moderation.offences_manage' FROM role_permissions WHERE permission = 'moderation.ban'");
        }

        /// <inheritdoc />
        protected override void Down(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.Sql("DELETE FROM role_permissions WHERE permission = 'moderation.offences_manage'");

            migrationBuilder.DropForeignKey(
                name: "FK_sanctions_sanctions_replaces_id",
                table: "sanctions");

            migrationBuilder.DropForeignKey(
                name: "fk_sanctions_offence",
                table: "sanctions");

            migrationBuilder.DropTable(
                name: "sanction_offences");

            migrationBuilder.DropIndex(
                name: "ix_sanctions_offence",
                table: "sanctions");

            migrationBuilder.DropIndex(
                name: "IX_sanctions_replaces_id",
                table: "sanctions");

            migrationBuilder.DropColumn(
                name: "acknowledged_at",
                table: "sanctions");

            migrationBuilder.DropColumn(
                name: "offence_id",
                table: "sanctions");

            migrationBuilder.DropColumn(
                name: "replaces_id",
                table: "sanctions");
        }
    }
}
