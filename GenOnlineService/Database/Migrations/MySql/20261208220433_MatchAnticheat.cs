using Microsoft.EntityFrameworkCore.Migrations;

#nullable disable

namespace GenOnlineService.Migrations.MySql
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
                type: "tinyint(1)",
                nullable: true);

            migrationBuilder.AddColumn<int>(
                name: "anticheat_id",
                table: "match_players",
                type: "int",
                nullable: true);

            migrationBuilder.AddColumn<string>(
                name: "client_id",
                table: "match_players",
                type: "varchar(32)",
                maxLength: 32,
                nullable: true)
                .Annotation("MySql:CharSet", "utf8mb4");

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
