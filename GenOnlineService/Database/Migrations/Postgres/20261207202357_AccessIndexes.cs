using Microsoft.EntityFrameworkCore.Migrations;

#nullable disable

namespace GenOnlineService.Migrations.Postgres
{
    /// <inheritdoc />
    public partial class AccessIndexes : Migration
    {
        /// <inheritdoc />
        protected override void Up(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.CreateIndex(
                name: "ix_users_inactive",
                table: "users",
                column: "state",
                filter: "state <> 'active'");

            migrationBuilder.CreateIndex(
                name: "ix_users_name_required",
                table: "users",
                column: "name_required_at",
                filter: "name_required_at IS NOT NULL");

            migrationBuilder.CreateIndex(
                name: "ix_blocks_blocked_user_id",
                table: "blocks",
                columns: new[] { "blocked_user_id", "user_id" });
        }

        /// <inheritdoc />
        protected override void Down(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.DropIndex(
                name: "ix_users_inactive",
                table: "users");

            migrationBuilder.DropIndex(
                name: "ix_users_name_required",
                table: "users");

            migrationBuilder.DropIndex(
                name: "ix_blocks_blocked_user_id",
                table: "blocks");
        }
    }
}
