using Microsoft.EntityFrameworkCore.Migrations;

#nullable disable

namespace GenOnlineService.Migrations.Postgres
{
    /// <inheritdoc />
    public partial class LiveControls : Migration
    {
        /// <inheritdoc />
        protected override void Up(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.AddColumn<short>(
                name: "room_id",
                table: "sanctions",
                type: "smallint",
                nullable: true);

            migrationBuilder.AddColumn<bool>(
                name: "locked",
                table: "chat_rooms",
                type: "boolean",
                nullable: false,
                defaultValue: false);

            migrationBuilder.AddColumn<int>(
                name: "slow_mode_s",
                table: "chat_rooms",
                type: "integer",
                nullable: false,
                defaultValue: 0);
        }

        /// <inheritdoc />
        protected override void Down(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.DropColumn(
                name: "room_id",
                table: "sanctions");

            migrationBuilder.DropColumn(
                name: "locked",
                table: "chat_rooms");

            migrationBuilder.DropColumn(
                name: "slow_mode_s",
                table: "chat_rooms");
        }
    }
}
