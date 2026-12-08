using Microsoft.EntityFrameworkCore.Migrations;

#nullable disable

namespace GenOnlineService.Migrations.Postgres
{
    /// <inheritdoc />
    public partial class PlaylistEasyAnticheat : Migration
    {
        /// <inheritdoc />
        protected override void Up(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.AddColumn<bool>(
                name: "require_easy_anticheat",
                table: "playlists",
                type: "boolean",
                nullable: false,
                defaultValue: false);

            // The 1v1 quick match the service seeds is the one playlist that requires Easy Anti-Cheat
            migrationBuilder.Sql("UPDATE playlists SET require_easy_anticheat = TRUE, version = version + 1 WHERE id = 0");
        }

        /// <inheritdoc />
        protected override void Down(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.DropColumn(
                name: "require_easy_anticheat",
                table: "playlists");
        }
    }
}
