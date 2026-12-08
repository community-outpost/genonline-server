using Microsoft.EntityFrameworkCore.Migrations;

#nullable disable

namespace GenOnlineService.Migrations.Postgres
{
    /// <inheritdoc />
    public partial class MatchAnticheat : Migration
    {
        /// <inheritdoc />
        protected override void Up(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.AddColumn<bool>(
                name: "require_anticheat",
                table: "matches",
                type: "boolean",
                nullable: true);

            migrationBuilder.AddColumn<int>(
                name: "anticheat_id",
                table: "match_players",
                type: "integer",
                nullable: true);

            migrationBuilder.AddColumn<string>(
                name: "client_id",
                table: "match_players",
                type: "character varying(32)",
                maxLength: 32,
                nullable: true);

            migrationBuilder.AddColumn<long>(
                name: "exe_crc",
                table: "match_players",
                type: "bigint",
                nullable: true);
        }

        /// <inheritdoc />
        protected override void Down(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.DropColumn(
                name: "require_anticheat",
                table: "matches");

            migrationBuilder.DropColumn(
                name: "anticheat_id",
                table: "match_players");

            migrationBuilder.DropColumn(
                name: "client_id",
                table: "match_players");

            migrationBuilder.DropColumn(
                name: "exe_crc",
                table: "match_players");
        }
    }
}
