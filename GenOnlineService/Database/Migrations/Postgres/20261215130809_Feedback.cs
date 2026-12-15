using System;
using Microsoft.EntityFrameworkCore.Migrations;
using Npgsql.EntityFrameworkCore.PostgreSQL.Metadata;

#nullable disable

namespace GenOnlineService.Migrations.Postgres
{
    /// <inheritdoc />
    public partial class Feedback : Migration
    {
        /// <inheritdoc />
        protected override void Up(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.CreateTable(
                name: "feedback_reports",
                columns: table => new
                {
                    id = table.Column<long>(type: "bigint", nullable: false)
                        .Annotation("Npgsql:ValueGenerationStrategy", NpgsqlValueGenerationStrategy.IdentityByDefaultColumn),
                    reporter_id = table.Column<long>(type: "bigint", nullable: false),
                    category = table.Column<string>(type: "character varying(16)", maxLength: 16, nullable: false),
                    faction = table.Column<string>(type: "character varying(16)", maxLength: 16, nullable: false),
                    description = table.Column<string>(type: "character varying(2000)", maxLength: 2000, nullable: false),
                    client_version = table.Column<string>(type: "character varying(64)", maxLength: 64, nullable: false),
                    game = table.Column<string>(type: "character varying(16)", maxLength: 16, nullable: false),
                    exe_crc = table.Column<long>(type: "bigint", nullable: false),
                    ini_crc = table.Column<long>(type: "bigint", nullable: false),
                    match_id = table.Column<long>(type: "bigint", nullable: true),
                    map = table.Column<string>(type: "character varying(128)", maxLength: 128, nullable: true),
                    army = table.Column<string>(type: "character varying(64)", maxLength: 64, nullable: true),
                    frame = table.Column<long>(type: "bigint", nullable: true),
                    created_at = table.Column<DateTime>(type: "timestamp with time zone", nullable: false)
                },
                constraints: table =>
                {
                    table.PrimaryKey("PK_feedback_reports", x => x.id);
                });

            migrationBuilder.CreateIndex(
                name: "ix_feedback_reports_category_created_at",
                table: "feedback_reports",
                columns: new[] { "category", "created_at" });

            migrationBuilder.CreateIndex(
                name: "ix_feedback_reports_created_at",
                table: "feedback_reports",
                column: "created_at");

            migrationBuilder.CreateIndex(
                name: "ix_feedback_reports_reporter_id",
                table: "feedback_reports",
                column: "reporter_id");

            // the roles that read the whole audit log may also read the feedback players send
            migrationBuilder.Sql("INSERT INTO role_permissions (role, permission) SELECT role, 'feedback.read' FROM role_permissions WHERE permission = 'audit.read' ON CONFLICT DO NOTHING");
        }

        /// <inheritdoc />
        protected override void Down(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.Sql("DELETE FROM role_permissions WHERE permission = 'feedback.read'");

            migrationBuilder.DropTable(
                name: "feedback_reports");
        }
    }
}
