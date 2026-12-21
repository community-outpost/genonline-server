using System;
using Microsoft.EntityFrameworkCore.Migrations;

#nullable disable

namespace GenOnlineService.Migrations.Postgres
{
    /// <inheritdoc />
    public partial class StatsHistory : Migration
    {
        /// <inheritdoc />
        protected override void Up(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.CreateTable(
                name: "activity_rollups",
                columns: table => new
                {
                    game = table.Column<string>(type: "character varying(16)", maxLength: 16, nullable: false),
                    interval_seconds = table.Column<int>(type: "integer", nullable: false),
                    started_at = table.Column<DateTime>(type: "timestamp with time zone", nullable: false),
                    readings = table.Column<int>(type: "integer", nullable: false),
                    players_sum = table.Column<long>(type: "bigint", nullable: false),
                    players_peak = table.Column<int>(type: "integer", nullable: false),
                    lobbies_sum = table.Column<long>(type: "bigint", nullable: false),
                    lobbies_peak = table.Column<int>(type: "integer", nullable: false),
                    in_match_sum = table.Column<long>(type: "bigint", nullable: false),
                    in_match_peak = table.Column<int>(type: "integer", nullable: false),
                    in_queue_sum = table.Column<long>(type: "bigint", nullable: false),
                    in_queue_peak = table.Column<int>(type: "integer", nullable: false)
                },
                constraints: table =>
                {
                    table.PrimaryKey("PK_activity_rollups", x => new { x.game, x.interval_seconds, x.started_at });
                });

            migrationBuilder.CreateTable(
                name: "faction_days",
                columns: table => new
                {
                    game = table.Column<string>(type: "character varying(16)", maxLength: 16, nullable: false),
                    day = table.Column<DateOnly>(type: "date", nullable: false),
                    side = table.Column<int>(type: "integer", nullable: false),
                    matches = table.Column<int>(type: "integer", nullable: false),
                    wins = table.Column<int>(type: "integer", nullable: false)
                },
                constraints: table =>
                {
                    table.PrimaryKey("PK_faction_days", x => new { x.game, x.day, x.side });
                });
        }

        /// <inheritdoc />
        protected override void Down(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.DropTable(
                name: "activity_rollups");

            migrationBuilder.DropTable(
                name: "faction_days");
        }
    }
}
