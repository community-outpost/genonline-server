using System;
using Microsoft.EntityFrameworkCore.Migrations;
using Npgsql.EntityFrameworkCore.PostgreSQL.Metadata;

#nullable disable

namespace GenOnlineService.Migrations.Postgres
{
    /// <inheritdoc />
    public partial class CaseMedia : Migration
    {
        /// <inheritdoc />
        protected override void Up(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.CreateTable(
                name: "case_media",
                columns: table => new
                {
                    id = table.Column<long>(type: "bigint", nullable: false)
                        .Annotation("Npgsql:ValueGenerationStrategy", NpgsqlValueGenerationStrategy.IdentityByDefaultColumn),
                    user_id = table.Column<long>(type: "bigint", nullable: false),
                    signal_kind = table.Column<string>(type: "character varying(32)", maxLength: 32, nullable: true),
                    signal_id = table.Column<long>(type: "bigint", nullable: true),
                    kind = table.Column<string>(type: "character varying(16)", maxLength: 16, nullable: false),
                    object_key = table.Column<string>(type: "character varying(256)", maxLength: 256, nullable: false),
                    content_type = table.Column<string>(type: "character varying(64)", maxLength: 64, nullable: false),
                    size_bytes = table.Column<long>(type: "bigint", nullable: false),
                    caption = table.Column<string>(type: "character varying(512)", maxLength: 512, nullable: true),
                    match_id = table.Column<long>(type: "bigint", nullable: false),
                    at_s = table.Column<double>(type: "double precision", nullable: true),
                    source = table.Column<string>(type: "character varying(16)", maxLength: 16, nullable: false),
                    case_id = table.Column<long>(type: "bigint", nullable: true),
                    external_media_id = table.Column<string>(type: "character varying(64)", maxLength: 64, nullable: true),
                    added_at = table.Column<DateTime>(type: "timestamp with time zone", nullable: false),
                    added_by_kind = table.Column<string>(type: "character varying(32)", maxLength: 32, nullable: false),
                    added_by_id = table.Column<long>(type: "bigint", nullable: true),
                    added_by_token_id = table.Column<long>(type: "bigint", nullable: true)
                },
                constraints: table =>
                {
                    table.PrimaryKey("PK_case_media", x => x.id);
                });

            migrationBuilder.CreateIndex(
                name: "ix_case_media_signal",
                table: "case_media",
                columns: new[] { "signal_kind", "signal_id" });

            migrationBuilder.CreateIndex(
                name: "ix_case_media_user",
                table: "case_media",
                column: "user_id");

            migrationBuilder.CreateIndex(
                name: "ux_case_media_source_external",
                table: "case_media",
                columns: new[] { "source", "external_media_id" },
                unique: true);
        }

        /// <inheritdoc />
        protected override void Down(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.DropTable(
                name: "case_media");
        }
    }
}
